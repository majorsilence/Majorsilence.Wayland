using System.Collections.Concurrent;
using System.Diagnostics;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Tmds.DBus.Protocol;
using Received = Tmds.DBus.Protocol.Message;
using Xunit;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell.Tests
{
    public sealed class AccessibilityTests
    {
        private const string Root = "/org/a11y/atspi/accessible/root", Accessible = "org.a11y.atspi.Accessible";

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

        // Stands in for both the service that says accessibility is on and the registry of what is accessible.
        private sealed class Desk (string address) : IPathMethodHandler
        {
            public TaskCompletionSource<string> Embedded { get; } = new (TaskCreationOptions.RunContinuationsAsynchronously);

            public string Path => "/org/a11y";

            public bool HandlesChildPaths => true;

            public ValueTask HandleMethodAsync (MethodContext context)
            {
                switch (context.Request.MemberAsString) {
                    case "Get": {
                        using var reply = context.CreateReplyWriter ("v");
                        reply.WriteVariantBool (true);
                        context.Reply (reply.CreateMessage ());
                        break;
                    }
                    case "GetAddress": {
                        using var reply = context.CreateReplyWriter ("s");
                        reply.WriteString (address);
                        context.Reply (reply.CreateMessage ());
                        break;
                    }
                    case "Embed": {
                        using var reply = context.CreateReplyWriter ("(so)");
                        reply.WriteStructureStart ();
                        reply.WriteString ("org.a11y.atspi.Registry");
                        reply.WriteObjectPath (Root);
                        context.Reply (reply.CreateMessage ());
                        Embedded.TrySetResult (context.Request.SenderAsString!);
                        break;
                    }
                }

                return default;
            }
        }

        private delegate void Body (ref MessageWriter writer);

        [Fact]
        public void TheWindowsAreDescribedToAReaderAndPasswordsAreNot ()
        {
            var cancel = TestContext.Current.CancellationToken;
            var configuration = System.IO.Path.GetTempFileName ();
            File.WriteAllText (configuration, Configuration);
            using var bus = Process.Start (new ProcessStartInfo ("dbus-daemon", ["--config-file=" + configuration, "--nofork", "--print-address=1"]) {
                RedirectStandardOutput = true, RedirectStandardError = true
            })!;
            var said = new ConcurrentQueue<string> ();
            bus.ErrorDataReceived += (_, e) => {
                if (e.Data is { } line)
                    said.Enqueue (line);
            };
            bus.BeginErrorReadLine ();
            try {
                var address = bus.StandardOutput.ReadLine ()!;
                using var host = new CompositorHost (800, 600);
                using var backend = new WaylandPlatformBackend (host.ConnectWindows);
                Platform.Backend = backend;
                backend.Initialize ();

                // The test's thread runs the windows; anything waiting on the bus must let it.
                T Run<T> (Task<T> task)
                {
                    var clock = Stopwatch.StartNew ();
                    while (!task.IsCompleted) {
                        Assert.True (clock.Elapsed < TimeSpan.FromSeconds (10), "Timed out.");
                        backend.DoEvents ();
                        Thread.Sleep (5);
                    }

                    try {
                        return task.GetAwaiter ().GetResult ();
                    } catch (DBusConnectionClosedException ex) {
                        // Why the bus let go is known only to it.
                        var gone = bus.WaitForExit (1000) ? $"exited {bus.ExitCode}" : "is still running";
                        throw new InvalidOperationException ($"The bus {gone}, having said: {string.Join (" | ", said)}", ex);
                    }
                }

                var reader = new DBusConnection (address);
                var desk = new Desk (address);
                var heard = new ConcurrentQueue<(string Path, string Member, string Minor, int Detail)> ();
                Run (Task.Run (async () => {
                    await reader.ConnectAsync ();
                    reader.AddMethodHandler (desk);
                    await reader.RequestNameAsync ("org.a11y.Bus");
                    await reader.RequestNameAsync ("org.a11y.atspi.Registry");
                    foreach (var (kind, member) in new[] { ("Object", "StateChanged"), ("Window", "Activate"), ("Object", "Announcement") })
                        await reader.AddMatchAsync (
                            new MatchRule { Type = MessageType.Signal, Interface = "org.a11y.atspi.Event." + kind, Member = member },
                            static (Received m, object? _) => {
                                var body = m.GetBodyReader ();
                                return (m.PathAsString!, m.MemberAsString!, body.ReadString (), body.ReadInt32 ());
                            },
                            n => {
                                if (n.HasValue)
                                    heard.Enqueue (n.Value);
                            }, emitOnCapturedContext: false, ObserverFlags.None);
                    return true;
                }, cancel));

                using var bridge = AccessibilityBridge.Start (address, "Test desktop")!;
                var name = Run (desk.Embedded.Task);

                using var form = new Form { Text = "Sign in", Size = new Size (300, 200) };
                var clicks = 0;
                var go = new Button { Text = "&Go" };
                go.SetBounds (10, 10, 80, 30);
                go.Click += (_, _) => clicks++;
                var secret = new TextBox { PasswordChar = '*', Text = "hunter2" };
                secret.SetBounds (10, 60, 200, 30);
                var list = new ListBox ();
                list.SetBounds (10, 100, 200, 80);
                list.Items.Add ("Apples");
                list.Items.Add ("Pears");
                list.SelectedIndex = 0;
                form.Controls.Add (list);
                form.Controls.Add (go);
                form.Controls.Add (secret);
                form.Show ();

                T Ask<T> (string path, string on, string member, string? signature, Body? body, Func<Reader, T> read)
                {
                    MessageBuffer Call ()
                    {
                        var writer = reader.GetMessageWriter ();
                        writer.WriteMethodCallHeader (name, path, on, member, signature);
                        body?.Invoke (ref writer);
                        var message = writer.CreateMessage ();
                        writer.Dispose ();
                        return message;
                    }

                    return Run (reader.CallMethodAsync (Call (), (Received m, object? _) => read (m.GetBodyReader ()), null));
                }

                List<string> Children (string path) => Ask (path, Accessible, "GetChildren", null, null, r => {
                    var found = new List<string> ();
                    var all = r.ReadArrayStart (DBusType.Struct);
                    while (r.HasNext (all)) {
                        r.AlignStruct ();
                        r.ReadString ();
                        found.Add (r.ReadObjectPathAsString ());
                    }

                    return found;
                });
                string Property (string path, string property) => Ask (path, "org.freedesktop.DBus.Properties", "Get", "ss",
                    (ref MessageWriter w) => {
                        w.WriteString (Accessible);
                        w.WriteString (property);
                    }, r => r.ReadVariantValue ().GetString ());
                string RoleName (string path) => Ask (path, Accessible, "GetRoleName", null, null, r => r.ReadString ());

                // Other tests in this process may have left windows of their own.
                var window = Children (Root).Single (p => Property (p, "Name") == "Sign in");
                Assert.Equal ("frame", RoleName (window));
                var inside = Children (window);
                var button = inside.Single (p => RoleName (p) == "push button");
                var box = inside.Single (p => RoleName (p) == "password text");
                Assert.Equal ("Go", Property (button, "Name"));
                Assert.Equal ("Password", Property (box, "Name"));

                // Nothing anywhere in the window says what was typed.
                Assert.DoesNotContain (inside.Select (p => Property (p, "Name")), n => n.Contains ("hunter2", StringComparison.Ordinal));

                // The reader hears which window is in use and where the focus goes.
                Run (Task.Run (async () => {
                    while (!heard.Any (h => h.Member == "Activate" && h.Path == window))
                        await Task.Delay (20, cancel);
                    return true;
                }, cancel));
                secret.Focus ();
                Run (Task.Run (async () => {
                    while (!heard.Any (h => h is { Minor: "focused", Detail: 1 } && h.Path == box))
                        await Task.Delay (20, cancel);
                    return true;
                }, cancel));

                // A choice moved without the focus going to the list is announced.
                list.SelectedIndex = 1;
                Run (Task.Run (async () => {
                    while (!heard.Any (h => h.Member == "Announcement" && h.Path == window))
                        await Task.Delay (20, cancel);
                    return true;
                }, cancel));

                Assert.True (Ask (button, "org.a11y.atspi.Action", "DoAction", "i", (ref MessageWriter w) => w.WriteInt32 (0), r => r.ReadBool ()));
                Run (Task.Run (async () => {
                    while (Volatile.Read (ref clicks) == 0)
                        await Task.Delay (20, cancel);
                    return true;
                }, cancel));
                reader.Dispose ();
            } finally {
                bus.Kill ();
                bus.WaitForExit ();
                File.Delete (configuration);
            }
        }
    }
}
