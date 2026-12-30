using System.Collections.Concurrent;
using System.Diagnostics;
using Tmds.DBus.Protocol;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class LockActionsTests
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

        private const string Seat = "/org/freedesktop/DisplayManager/Seat7";

        // The login screen's program, with one seat.
        private sealed class DisplayManager (ConcurrentQueue<string> calls) : IPathMethodHandler
        {
            public string Path => Seat;

            public bool HandlesChildPaths => false;

            public ValueTask HandleMethodAsync (MethodContext context)
            {
                var member = context.Request.MemberAsString!;
                using var reply = context.CreateReplyWriter (member == "Get" ? "v" : null);
                if (member == "Get")
                    reply.WriteVariantBool (true);
                else
                    calls.Enqueue (member);
                context.Reply (reply.CreateMessage ());
                return default;
            }
        }

        // logind while someone else is logged in, too.
        private sealed class Logind (ConcurrentQueue<string> calls) : IPathMethodHandler
        {
            public volatile string Answer = "challenge";

            public string Path => "/org/freedesktop/login1";

            public bool HandlesChildPaths => false;

            public ValueTask HandleMethodAsync (MethodContext context)
            {
                if (context.Request.MemberAsString == "CanPowerOff") {
                    using var reply = context.CreateReplyWriter ("s");
                    reply.WriteString (Answer);
                    context.Reply (reply.CreateMessage ());
                    return default;
                }

                calls.Enqueue ($"{context.Request.MemberAsString} {context.Request.GetBodyReader ().ReadBool ()}");
                if (Answer == "yes") {
                    using var done = context.CreateReplyWriter (null);
                    context.Reply (done.CreateMessage ());
                } else {
                    context.ReplyError ("org.freedesktop.DBus.Error.InteractiveAuthorizationRequired", "Interactive authentication required.");
                }

                return default;
            }
        }

        [Fact]
        public async Task TheLockScreenOffersWhatTheLoginScreenAndLogindWillDo ()
        {
            var cancel = TestContext.Current.CancellationToken;
            var configuration = System.IO.Path.GetTempFileName ();
            await File.WriteAllTextAsync (configuration, Configuration, cancel);
            using var bus = Process.Start (new ProcessStartInfo ("dbus-daemon", ["--config-file=" + configuration, "--nofork", "--print-address=1"]) {
                RedirectStandardOutput = true
            })!;
            try {
                var address = (await bus.StandardOutput.ReadLineAsync (cancel))!;
                Assert.Equal (new LockActions (), await LockActions.FindAsync (address, Seat));

                var calls = new ConcurrentQueue<string> ();
                var logind = new Logind (calls);
                using var connection = new DBusConnection (address);
                // Set up off the test runner's thread, which it would otherwise be answered on.
                await Task.Run (async () => {
                    await connection.ConnectAsync ();
                    connection.AddMethodHandler (new DisplayManager (calls));
                    connection.AddMethodHandler (logind);
                    await connection.RequestNameAsync ("org.freedesktop.DisplayManager");
                    await connection.RequestNameAsync ("org.freedesktop.login1");
                }, cancel);

                var actions = await LockActions.FindAsync (address, Seat);
                Assert.Null (await actions.SwitchUser! ());
                Assert.Contains ("others may be logged in", await actions.ShutDown! (), StringComparison.Ordinal);
                logind.Answer = "yes";
                Assert.Null (await actions.ShutDown ());
                // Never asking for a password: that would be behind the lock.
                Assert.Equal (["SwitchToGreeter", "PowerOff False", "PowerOff False"], calls);

                logind.Answer = "no";
                Assert.Null ((await LockActions.FindAsync (address, Seat)).ShutDown);
            } finally {
                bus.Kill ();
                File.Delete (configuration);
            }
        }
    }
}
