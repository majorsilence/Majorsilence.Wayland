using System.Diagnostics;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Xunit;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell.Tests
{
    public sealed class PanelTrayTests
    {
        private const uint Left = 0x110, Right = 0x111;

        private sealed class FakeTray : ITray
        {
            public IReadOnlyList<TrayItem> Items { get; set; } = [new ("a", "Shots", null, false, "/Menu")];
            public event Action? Changed;
            public List<string> Heard { get; } = new ();

            public void Change () => Changed?.Invoke ();

            public Task<bool> ActivateAsync (TrayItem item, bool secondary)
            {
                Heard.Add ($"activate {item.Key}");
                return Task.FromResult (true);
            }

            public void ContextMenu (TrayItem item) => Heard.Add ("context");

            public Task QuitAsync (TrayItem item, bool force)
            {
                Heard.Add (force ? "force quit" : "quit");
                return Task.CompletedTask;
            }

            public Task<IReadOnlyList<TrayEntry>> MenuAsync (TrayItem item, int parent)
                => Task.FromResult<IReadOnlyList<TrayEntry>> ([new (7, "Take Screenshot"), new (8, "", Separator: true), new (9, "Quit")]);

            public void Choose (TrayItem item, int id) => Heard.Add ($"choose {id}");
        }

        [Fact]
        public void TrayIconsAnswerToClicksAndTheClockOpensTheCalendar ()
        {
            using var host = new CompositorHost (800, 600);
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();

            var tray = new FakeTray ();
            var calendars = 0;
            using var desktop = new Desktop (Color.Black, null, () => [], _ => { }, tray: tray, calendar: () => calendars++,
                // The icon is well in from the corner, as it is with these beside it.
                battery: () => "Battery 80%", session: new SessionActions (LogOut: () => { }));
            desktop.Show ();

            void Until (Func<bool> condition)
            {
                var clock = Stopwatch.StartNew ();
                while (!condition ()) {
                    Assert.True (clock.Elapsed < TimeSpan.FromSeconds (10), "Timed out.");
                    backend.DoEvents ();
                    Thread.Sleep (5);
                }
            }

            void Click (double x, double y, uint button = Left) => host.Do (compositor => {
                compositor.Seat.PointerMoved (x, y);
                compositor.Seat.PointerButton (button, true);
                compositor.Seat.PointerButton (button, false);
            });

            var panel = new SkiaSharp.SKColor (0x14, 0x19, 0x22);
            Until (() => host.Pixel (700, 4) == panel);
            var icon = Assert.Single (desktop.Tray!.Buttons);
            var (x, y) = (desktop.Tray.Left + icon.Width / 2, Desktop.PanelHeight / 2);

            Click (400, y);
            Until (() => calendars == 1);

            Click (x, y);
            Until (() => tray.Heard.Count == 1);
            Assert.Equal ("activate a", tray.Heard[0]);

            Click (x, y, Right);
            Until (() => desktop.TrayMenu is not null
                && host.Invoke (() => host.Compositor.Layers.Last () is { IsMapped: true } top && top.Box.Height == desktop.TrayMenu.Height));
            Assert.Equal (["Take Screenshot", "Quit", "Close", "Force close"], desktop.TrayMenu!.Items.Select (b => b.Text));
            if (Environment.GetEnvironmentVariable ("TRAY_PICTURE") is { } path) {
                for (var i = 0; i < 60; i++) {
                    backend.DoEvents ();
                    Thread.Sleep (10);
                }

                host.Do (compositor => {
                    using var file = File.Create (path);
                    compositor.Picture.Encode (file, SkiaSharp.SKEncodedImageFormat.Png, 100);
                });
            }

            // Just under the panel, its right edge level with the icon's.
            var box = host.Invoke (() => host.Compositor.Layers.Last ().Box);
            Assert.Equal ((desktop.Tray.Left + icon.Width, Desktop.PanelHeight + 6), (box.Right, box.Top));

            var line = desktop.TrayMenu.Items[0];
            var at = line.PointToScreen (new System.Drawing.Point (line.Width / 2, line.Height / 2));
            var from = desktop.TrayMenu.PointToScreen (System.Drawing.Point.Empty);
            // The menu hangs from the panel, its right edge under the icon's.
            Click (box.Left + at.X - from.X, box.Top + at.Y - from.Y);
            Until (() => desktop.TrayMenu is null);
            Assert.Equal ("choose 7", tray.Heard[^1]);

            // Ours ask the desktop to end the program; forcing asks first.
            Click (x, y, Right);
            Until (() => desktop.TrayMenu is not null);
            var force = desktop.TrayMenu!.Items[3];
            force.PerformClick ();
            Assert.Equal ("Unsaved work is lost. Close?", force.Text);
            force.PerformClick ();
            Until (() => tray.Heard[^1] == "force quit" && desktop.TrayMenu is null);

            // The icon goes when its program does.
            tray.Items = [];
            tray.Change ();
            Until (() => desktop.Tray.Buttons.Count == 0);
            Assert.Empty (host.Failures);
        }
    }
}
