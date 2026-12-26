using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed class ScreenshotTests : IDisposable
    {
        private const uint Print = 99;

        private readonly CompositorHost _host = new ();
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory ("wl-shots");

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            _directory.Delete (recursive: true);
            Assert.Empty (failures);
        }

        [Fact]
        public unsafe void PrintScreenPicturesTheScreenAndWithAltTheWindowButNeverTheLockScreen ()
        {
            var system = _host.ConnectWindows ();
            var window = system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (100, 80);
            window.Render += frame => {
                for (var y = 0; y < frame.Height; y++)
                    new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) SKColors.Red);
            };
            window.Show ();
            Until (() => _host.Pixel (50, 50) == SKColors.Red);

            var taken = new List<(int Width, int Height, SKColor Corner)> ();
            _host.Do (compositor => compositor.Bindings.Screenshot = only => {
                using var picture = compositor.Snapshot (only)!;
                taken.Add ((picture.Width, picture.Height, picture.GetPixel (0, 0)));
            });

            _host.Do (compositor => Tap (compositor, 0));
            _host.Do (compositor => Tap (compositor, KeyBindings.Alt));
            Assert.Equal ([(400, 300, SKColors.Red), (100, 80, SKColors.Red)], taken);

            var session = system.LockSession ();
            Until (() => _host.Invoke (() => _host.Compositor.IsLocked));
            _host.Do (compositor => Tap (compositor, 0));
            Assert.Equal (2, taken.Count);
            GC.KeepAlive (session);

            static void Tap (Compositor compositor, uint modifiers)
            {
                compositor.Seat.Modifiers (modifiers, 0, 0, 0);
                compositor.Seat.Key (Print, true);
                compositor.Seat.Key (Print, false);
                compositor.Seat.Modifiers (0, 0, 0, 0);
            }

            void Until (Func<bool> condition)
            {
                var clock = Stopwatch.StartNew ();
                while (!condition ()) {
                    Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                    system.Loop.RunOnce (10);
                }
            }
        }

        [Fact]
        public async Task PicturesGoWhereThePersonKeepsThemWithoutOverwritingEachOther ()
        {
            Assert.Equal ("/home/a/Bilder/Screenshots", Screenshots.Folder ("/home/a", ["# x", "XDG_PICTURES_DIR=\"$HOME/Bilder\""]));
            Assert.Equal ("/home/a/Pictures/Screenshots", Screenshots.Folder ("/home/a", ["XDG_PICTURES_DIR=\"$HOME/\""]));

            var folder = Path.Combine (_directory.FullName, "Screenshots");
            var now = new DateTime (2026, 1, 2, 3, 4, 5);
            var first = await Screenshots.Save (new SKBitmap (4, 4), folder, now);
            var second = await Screenshots.Save (new SKBitmap (4, 4), folder, now);

            Assert.Equal (Path.Combine (folder, "Screenshot from 2026-01-02 03-04-05.png"), first);
            Assert.Equal (Path.Combine (folder, "Screenshot from 2026-01-02 03-04-05 (2).png"), second);
            using var read = SKBitmap.Decode (second);
            Assert.Equal (4, read.Width);
        }
    }
}
