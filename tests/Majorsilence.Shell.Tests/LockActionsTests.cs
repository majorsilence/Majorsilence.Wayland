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

            public bool HandlesChildPaths => true;

            /// <summary>The login screens there are, by when they came; the session asked from came at 100.</summary>
            public ConcurrentDictionary<string, ulong> Greeters { get; } = new ();

            private void Sessions (MethodContext context)
            {
                // Not to be copied, or disposed as two.
                var writer = context.CreateReplyWriter ("a(susso)");
                var sessions = writer.WriteArrayStart (DBusType.Struct);
                foreach (var id in Greeters.Keys.Prepend ("mine")) {
                    writer.WriteStructureStart ();
                    writer.WriteString (id);
                    writer.WriteUInt32 (1000);
                    writer.WriteString ("someone");
                    writer.WriteString ("seat0");
                    writer.WriteObjectPath ($"{Path}/session/{id}");
                }

                writer.WriteArrayEnd (sessions);
                context.Reply (writer.CreateMessage ());
            }

            private void Session (MethodContext context, string id)
            {
                if (id != "mine" && !Greeters.ContainsKey (id)) {
                    context.ReplyError ("org.freedesktop.DBus.Error.UnknownObject", "Gone.");
                    return;
                }

                var writer = context.CreateReplyWriter ("a{sv}");
                var values = writer.WriteDictionaryStart ();
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("Class");
                writer.WriteVariantString (id == "mine" ? "user" : "greeter");
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("Seat");
                writer.WriteSignature ("(so)");
                writer.WriteStructureStart ();
                writer.WriteString ("seat0");
                writer.WriteObjectPath ($"{Path}/seat/seat0");
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("Timestamp");
                writer.WriteVariantUInt64 (id == "mine" ? 100 : Greeters[id]);
                writer.WriteDictionaryEnd (values);
                context.Reply (writer.CreateMessage ());
            }

            public ValueTask HandleMethodAsync (MethodContext context)
            {
                if (context.Request.MemberAsString == "ListSessions") {
                    Sessions (context);
                    return default;
                }

                if (context.Request.MemberAsString == "GetAll") {
                    Session (context, context.Request.PathAsString!.Split ('/')[^1]);
                    return default;
                }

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

                // Just logged in: the login screen that was used is still going, and is waited for.
                calls.Clear ();
                logind.Greeters["old"] = 50;
                var switching = (await LockActions.FindAsync (address, Seat, "mine")).SwitchUser! ();
                await Task.Delay (600, cancel);
                Assert.Empty (calls);
                logind.Greeters.Clear ();
                Assert.Null (await switching.WaitAsync (TimeSpan.FromSeconds (5), cancel));
                Assert.Equal (["SwitchToGreeter"], calls);
                // One that has come since is there to be gone to.
                logind.Greeters["new"] = 150;
                Assert.Null (await (await LockActions.FindAsync (address, Seat, "mine")).SwitchUser! ().WaitAsync (TimeSpan.FromSeconds (5), cancel));
                Assert.Equal (["SwitchToGreeter", "SwitchToGreeter"], calls);

                logind.Answer = "no";
                Assert.Null ((await LockActions.FindAsync (address, Seat)).ShutDown);
            } finally {
                bus.Kill ();
                File.Delete (configuration);
            }
        }
    }
}
