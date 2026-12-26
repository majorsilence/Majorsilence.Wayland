using System.Collections.Concurrent;
using System.Diagnostics;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Tmds.DBus.Protocol;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class NotificationTests : IDisposable
    {
        private const uint Left = 0x110;
        private const string Path = "/org/freedesktop/Notifications";

        // A bus of the test's own, which can start no services: nothing reaches the real desktop.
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

        private readonly Process _bus;
        private readonly string _configuration = System.IO.Path.GetTempFileName ();
        private readonly string _address;
        private readonly DBusConnection _sender;
        private readonly NotificationService _service;
        private readonly ConcurrentQueue<string> _signals = new ();

        public NotificationTests ()
        {
            File.WriteAllText (_configuration, Configuration);
            _bus = Process.Start (new ProcessStartInfo ("dbus-daemon", ["--config-file=" + _configuration, "--nofork", "--print-address=1"]) {
                RedirectStandardOutput = true
            })!;
            _address = _bus.StandardOutput.ReadLine ()!;
            _service = NotificationService.TryStart (_address)!;
            _sender = new DBusConnection (_address);
            _sender.ConnectAsync ().AsTask ().GetAwaiter ().GetResult ();
            Watch ("NotificationClosed", (Message m, object? _) => {
                var reader = m.GetBodyReader ();
                return $"closed {reader.ReadUInt32 ()} {reader.ReadUInt32 ()}";
            });
            Watch ("ActionInvoked", (Message m, object? _) => {
                var reader = m.GetBodyReader ();
                return $"invoked {reader.ReadUInt32 ()} {reader.ReadString ()}";
            });
        }

        public void Dispose ()
        {
            _sender.Dispose ();
            _service.Dispose ();
            _bus.Kill ();
            _bus.WaitForExit ();
            _bus.Dispose ();
            File.Delete (_configuration);
        }

        private void Watch (string signal, MessageValueReader<string> read)
            => _sender.WatchSignalAsync (null, Path, "org.freedesktop.Notifications", signal, read,
                (Notification<string> heard) => {
                    if (heard.HasValue)
                        _signals.Enqueue (heard.Value);
                },
                ObserverFlags.EmitAll, emitOnCapturedContext: false).AsTask ().GetAwaiter ().GetResult ();

        private Task<uint> Notify (string summary, string body, string[] actions, int timeout = -1, uint replaces = 0)
        {
            using var writer = _sender.GetMessageWriter ();
            writer.WriteMethodCallHeader (NotificationService.BusName, Path, "org.freedesktop.Notifications", "Notify", "susssasa{sv}i");
            writer.WriteString ("Test");
            writer.WriteUInt32 (replaces);
            writer.WriteString (string.Empty);
            writer.WriteString (summary);
            writer.WriteString (body);
            writer.WriteArray (actions);
            writer.WriteDictionaryEnd (writer.WriteDictionaryStart ());
            writer.WriteInt32 (timeout);
            return _sender.CallMethodAsync (writer.CreateMessage (), (Message m, object? _) => m.GetBodyReader ().ReadUInt32 (), null);
        }

        // Only asked for once the popups show it has been answered, or about to be.
        private static uint Id (Task<uint> sent) => sent.WaitAsync (TimeSpan.FromSeconds (5)).GetAwaiter ().GetResult ();

        [Fact]
        public void ASecondDesktopOnTheSameBusLeavesThemToTheFirst ()
            => Assert.Null (NotificationService.TryStart (_address));

        [Fact]
        public async Task ANotificationArrivesAsPlainTextAndCanBeReplaced ()
        {
            var heard = new ConcurrentQueue<Notification> ();
            _service.Posted += heard.Enqueue;

            var id = await Notify ("Done", "<b>Fish</b> &amp; chips", ["default", "Open", "later", "Later"]);
            var again = await Notify ("Done again", new string ('x', 2000), [], timeout: 0, replaces: id);

            Assert.Equal (id, again);
            var first = heard.First ();
            Assert.Equal (("Done", "Fish & chips"), (first.Summary, first.Body));
            Assert.Equal ([("default", "Open"), ("later", "Later")], first.Actions);
            Assert.NotNull (first.Expires);
            Assert.Null (heard.Last ().Expires);
            Assert.True (heard.Last ().Body.Length <= 501);
        }

        [Fact]
        public void NotificationsAreShownInTheCornerUntilDismissedChosenOrOld ()
        {
            using var host = new CompositorHost (800, 600);
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();
            using var popups = new NotificationPopups (_service.Closed, _service.Invoked);
            _service.Posted += n => Platform.Backend.Post (() => popups.Post (n));

            void Until (Func<bool> condition)
            {
                var clock = Stopwatch.StartNew ();
                while (!condition ()) {
                    Assert.True (clock.Elapsed < TimeSpan.FromSeconds (10), "Timed out.");
                    backend.DoEvents ();
                    Thread.Sleep (5);
                }
            }

            // The corner is 8 from the top and right of an 800 wide output.
            void Click (Majorsilence.Forms.Control control, int x, int y)
            {
                var at = control.PointToScreen (new System.Drawing.Point (x, y));
                var from = popups.Window!.PointToScreen (System.Drawing.Point.Empty);
                var left = 800 - 8 - popups.Window.Width;
                host.Do (compositor => {
                    compositor.Seat.PointerMoved (left + at.X - from.X, 8 + at.Y - from.Y);
                    compositor.Seat.PointerButton (Left, true);
                    compositor.Seat.PointerButton (Left, false);
                });
            }

            var plain = host.Pixel (600, 40);
            var first = Notify ("First", "One", ["later", "Later"], timeout: 0);
            var second = Notify ("Second", "Two", [], timeout: 0);
            Until (() => popups.Cards.Count == 2 && host.Pixel (600, 40) != plain);

            // Its close button.
            var dismiss = popups.Dismissers[Id (second)];
            Click (dismiss, dismiss.Width / 2, dismiss.Height / 2);
            Until (() => _signals.Contains ($"closed {Id (second)} 2"));
            Until (() => popups.Cards.Count == 1);

            var later = popups.Cards[Id (first)].Controls.OfType<Majorsilence.Forms.Button> ().Single (b => b.Text == "Later");
            // Until the shorter window has taken the taller one's place.
            Until (() => host.Pixel (600, 150) == plain && host.Pixel (600, 40) != plain);
            Click (later, later.Width / 2, later.Height / 2);
            Until (() => _signals.Contains ($"invoked {Id (first)} later") && _signals.Contains ($"closed {Id (first)} 2"));
            Until (() => popups.Window is null && host.Pixel (600, 40) == plain);

            var brief = Notify ("Brief", string.Empty, [], timeout: 300);
            Until (() => _signals.Contains ($"closed {Id (brief)} 1"));
            Assert.Empty (host.Failures);
        }
    }
}
