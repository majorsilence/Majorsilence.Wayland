using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed class ScalingTests : IDisposable
    {
        private readonly CompositorHost _host = new (320, 240, 1.25);

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private static void Until (WindowSystem system, Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                system.Loop.RunOnce (10);
            }
        }

        [Fact]
        public unsafe void AnApplicationDrawsExactlyThePixelsItCovers ()
        {
            var system = _host.ConnectWindows ();
            var window = system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (100, 80);
            var drawn = Size.Empty;
            window.Render += frame => {
                drawn = new Size (frame.Width, frame.Height);
                // Stripes one pixel wide: any blur or stretching turns them grey.
                for (var y = 0; y < frame.Height; y++) {
                    var row = new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width);
                    for (var x = 0; x < row.Length; x++)
                        row[x] = x % 2 == 0 ? (uint) SKColors.Black : (uint) SKColors.White;
                }
            };
            window.Show ();

            Until (system, () => drawn == new Size (125, 100) && _host.Pixel (1, 0) == SKColors.White);

            for (var x = 0; x < 125; x++)
                Assert.Equal (x % 2 == 0 ? SKColors.Black : SKColors.White, _host.Pixel (x, 99));
            Assert.NotEqual (SKColors.Black, _host.Pixel (126, 0));
        }

        [Fact]
        public void TheOutputKeepsItsPixelsAndShrinksInLogicalUnits ()
        {
            var (width, pixels) = _host.Invoke (() => (_host.Compositor.PrimaryOutput.Width, _host.Compositor.Picture.Width));

            Assert.Equal ((320, 400), (width, pixels));
        }
    }
}
