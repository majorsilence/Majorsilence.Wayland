using System.Diagnostics;
using Tmds.DBus.Protocol;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class BluetoothPairingTests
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

        private const string Headset = "/org/bluez/hci0/dev_1";

        // BlueZ with one adapter and a headset in reach, which wants a number confirmed.
        private sealed class Bluez (DBusConnection connection) : IPathMethodHandler
        {
            private string _agent = string.Empty, _caller = string.Empty;

            public List<string> Heard { get; } = new ();

            public string Path => "/";

            public bool HandlesChildPaths => true;

            public ValueTask HandleMethodAsync (MethodContext context)
            {
                var (member, path) = (context.Request.MemberAsString, context.Request.PathAsString);
                lock (Heard)
                    Heard.Add (member!);
                switch (member) {
                    case "RegisterAgent":
                        _caller = context.Request.SenderAsString!;
                        _agent = context.Request.GetBodyReader ().ReadObjectPathAsString ();
                        break;
                    case "GetManagedObjects":
                        Objects (context);
                        return default;
                    case "Pair":
                        context.DisposesAsynchronously = true;
                        _ = PairAsync (context);
                        return default;
                }

                using var done = context.CreateReplyWriter (null);
                context.Reply (done.CreateMessage ());
                return default;
            }

            private async Task PairAsync (MethodContext context)
            {
                MessageBuffer Confirm ()
                {
                    using var writer = connection.GetMessageWriter ();
                    writer.WriteMethodCallHeader (_caller, _agent, "org.bluez.Agent1", "RequestConfirmation", "ou");
                    writer.WriteObjectPath (Headset);
                    writer.WriteUInt32 (4213);
                    return writer.CreateMessage ();
                }

                using (context) {
                    try {
                        await connection.CallMethodAsync (Confirm ());
                        using var done = context.CreateReplyWriter (null);
                        context.Reply (done.CreateMessage ());
                    } catch (DBusExceptionBase) {
                        context.ReplyError ("org.bluez.Error.AuthenticationRejected", "Refused.");
                    }
                }
            }

            private static void Objects (MethodContext context)
            {
                // Not to be copied, or disposed as two.
                var writer = context.CreateReplyWriter ("a{oa{sa{sv}}}");
                var objects = writer.WriteDictionaryStart ();
                foreach (var (path, what, name) in new[] { ("/org/bluez/hci0", "org.bluez.Adapter1", "laptop"), (Headset, "org.bluez.Device1", "Headset") }) {
                    writer.WriteDictionaryEntryStart ();
                    writer.WriteObjectPath (path);
                    var interfaces = writer.WriteDictionaryStart ();
                    writer.WriteDictionaryEntryStart ();
                    writer.WriteString (what);
                    var values = writer.WriteDictionaryStart ();
                    writer.WriteDictionaryEntryStart ();
                    writer.WriteString ("Name");
                    writer.WriteVariantString (name);
                    writer.WriteDictionaryEnd (values);
                    writer.WriteDictionaryEnd (interfaces);
                }

                writer.WriteDictionaryEnd (objects);
                context.Reply (writer.CreateMessage ());
            }
        }

        [Fact]
        public async Task ADeviceIsFoundAndPairedOnceItsNumberIsAgreed ()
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
                await connection.ConnectAsync ();
                var bluez = new Bluez (connection);
                connection.AddMethodHandler (bluez);
                await connection.RequestNameAsync ("org.bluez", RequestNameOptions.None);

                using var pairing = await Task.Run (() => BluetoothPairing.TryStart (address), cancel);
                Assert.NotNull (pairing);
                async Task Until (Func<bool> condition)
                {
                    var clock = Stopwatch.StartNew ();
                    while (!condition ()) {
                        Assert.True (clock.Elapsed < TimeSpan.FromSeconds (10), "Timed out.");
                        await Task.Delay (10, cancel);
                    }
                }

                bool Said (string what)
                {
                    lock (bluez.Heard)
                        return bluez.Heard.Contains (what);
                }

                pairing.Search (true);
                await Until (() => pairing.Found.Count > 0);
                Assert.Equal ([new FoundDevice (Headset, "Headset")], pairing.Found);

                // Said not to match, it is not paired.
                pairing.Pair (Headset);
                await Until (() => pairing.Prompt is { Asks: PairingAsks.YesNo });
                Assert.Equal ("Does the device show 004213?", pairing.Prompt!.Text);
                pairing.Answer (false);
                await Until (() => pairing.Status == "Could not pair with Headset.");
                Assert.False (Said ("Set"));

                await Until (() => {
                    pairing.Pair (Headset);
                    return pairing.Prompt is not null;
                });
                pairing.Answer (true);
                await Until (() => Said ("Connect"));
                Assert.Equal ("Paired with Headset.", pairing.Status);

                pairing.Search (false);
                await Until (() => Said ("StopDiscovery"));
            } finally {
                bus.Kill ();
                File.Delete (configuration);
            }
        }
    }
}
