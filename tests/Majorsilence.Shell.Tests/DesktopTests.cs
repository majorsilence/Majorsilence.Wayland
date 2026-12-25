using System.Diagnostics;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using SkiaSharp;
using Xunit;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell.Tests
{
    // The shell on the real compositor. One test: the Forms backend is the whole process's.
    public sealed class DesktopTests
    {
        private const uint Left = 0x110;
        private const uint Escape = 1, E = 18, T = 20, Enter = 28, Down = 108;

        [Fact]
        public void ThePanelOpensALauncherThatStartsWhatIsTyped ()
        {
            using var host = new CompositorHost (800, 600);
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();

            DesktopEntry[] applications = [new ("Editor", ["editor"], false), new ("Terminal", ["term"], false), new ("Text Viewer", ["view"], false)];
            var started = new List<string> ();
            using var desktop = new Desktop (Color.FromArgb (0x22, 0x66, 0x44), null, () => applications, e => started.Add (e.Name));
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

            void Click (double x, double y) => host.Do (compositor => {
                compositor.Seat.PointerMoved (x, y);
                compositor.Seat.PointerButton (Left, true);
                compositor.Seat.PointerButton (Left, false);
            });

            void Type (params uint[] keys) => host.Do (compositor => {
                foreach (var key in keys) {
                    compositor.Seat.Key (key, true);
                    compositor.Seat.Key (key, false);
                }
            });

            var wallpaper = new SKColor (0x22, 0x66, 0x44);
            var panel = new SKColor (0x1f, 0x29, 0x37);
            Until (() => host.Pixel (400, 599) == wallpaper && host.Pixel (400, 4) == panel);
            Assert.Equal (new System.Drawing.Size (800, 600), desktop.Wallpaper.Size);
            Assert.Equal (new System.Drawing.Size (800, Desktop.PanelHeight), desktop.Panel.Size);
            Assert.Equal (wallpaper, host.Pixel (400, Desktop.PanelHeight));

            // Open, and close again from the keyboard.
            Click (60, 16);
            Until (() => desktop.Launcher is not null && host.Pixel (400, 300) != wallpaper);
            Until (() => desktop.Launcher!.Search.Focused);
            Type (Escape);
            Until (() => desktop.Launcher is null && host.Pixel (400, 300) == wallpaper);

            // Typing narrows the list; the arrows choose within it.
            Click (60, 16);
            Until (() => desktop.Launcher is not null && desktop.Launcher.Search.Focused && host.Pixel (400, 300) != wallpaper);
            Type (T, E);
            Until (() => desktop.Launcher!.Search.Text == "te");
            Assert.Equal (new[] { "Terminal", "Text Viewer" }, desktop.Launcher!.List.Items.Cast<object> ().Select (i => i.ToString ()));
            Type (Down, Enter);
            Until (() => desktop.Launcher is null);

            Assert.Equal (new[] { "Text Viewer" }, started);
            Assert.Empty (host.Failures);
        }
    }
}
