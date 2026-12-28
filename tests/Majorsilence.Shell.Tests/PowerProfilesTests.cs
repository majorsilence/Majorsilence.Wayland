using System.Diagnostics;
using Tmds.DBus.Protocol;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class PowerProfilesTests
    {
        private const string Configuration = """
            <busconfig>
              <type>session</type>
              <listen>unix:tmpdir=/tmp</listen>
              <auth>EXTERNAL</auth>
              <policy context="default">
                <allow send_destination="*" eavesdrop="true"/>
                <allow eavesdrop="true"/>
                <allow own="*"/>
              </policy>
            </busconfig>
            """;

        // power-profiles-daemon on a machine with two modes.
        private sealed class Daemon : IPathMethodHandler
        {
            public volatile string Active = "balanced";

            public string Path => "/net/hadess/PowerProfiles";

            public bool HandlesChildPaths => false;

            public ValueTask HandleMethodAsync (MethodContext context)
            {
                if (context.Request.MemberAsString == "Set") {
                    var body = context.Request.GetBodyReader ();
                    body.ReadString ();
                    body.ReadString ();
                    Active = body.ReadVariantValue ().GetString ();
                    using var done = context.CreateReplyWriter (null);
                    context.Reply (done.CreateMessage ());
                    return default;
                }

                // Not to be copied, or disposed as two.
                var writer = context.CreateReplyWriter ("a{sv}");
                var values = writer.WriteDictionaryStart ();
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("ActiveProfile");
                writer.WriteVariantString (Active);
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("Profiles");
                writer.WriteSignature ("aa{sv}");
                var profiles = writer.WriteArrayStart (DBusType.Array);
                foreach (var name in (string[]) ["power-saver", "balanced"]) {
                    var profile = writer.WriteDictionaryStart ();
                    writer.WriteDictionaryEntryStart ();
                    writer.WriteString ("Profile");
                    writer.WriteVariantString (name);
                    writer.WriteDictionaryEnd (profile);
                }

                writer.WriteArrayEnd (profiles);
                writer.WriteDictionaryEnd (values);
                context.Reply (writer.CreateMessage ());
                return default;
            }
        }

        [Fact]
        public async Task ThePowerModesAreReadAndOneIsChosen ()
        {
            var cancel = TestContext.Current.CancellationToken;
            var configuration = System.IO.Path.GetTempFileName ();
            await File.WriteAllTextAsync (configuration, Configuration, cancel);
            using var bus = Process.Start (new ProcessStartInfo ("dbus-daemon", ["--config-file=" + configuration, "--nofork", "--print-address=1"]) {
                RedirectStandardOutput = true
            })!;
            try {
                var address = (await bus.StandardOutput.ReadLineAsync (cancel))!;
                using var connection = new DBusConnection (address);
                var daemon = new Daemon ();
                // Set up off the test runner's thread, which it would otherwise be answered on.
                await Task.Run (async () => {
                    await connection.ConnectAsync ();
                    connection.AddMethodHandler (daemon);
                    await connection.RequestNameAsync ("net.hadess.PowerProfiles");
                }, cancel);

                using var profiles = await Task.Run (() => PowerProfiles.TryStart (address), cancel);
                Assert.NotNull (profiles);
                Assert.Equal (["power-saver", "balanced"], profiles.Available);
                Assert.Equal ("balanced", profiles.Active);

                profiles.Use ("power-saver");
                var clock = Stopwatch.StartNew ();
                while (daemon.Active != "power-saver") {
                    Assert.True (clock.Elapsed < TimeSpan.FromSeconds (10), "Timed out.");
                    await Task.Delay (10, cancel);
                }
            } finally {
                bus.Kill ();
                File.Delete (configuration);
            }
        }
    }
}
