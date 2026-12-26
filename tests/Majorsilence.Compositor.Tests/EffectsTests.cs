using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed class EffectsTests : IDisposable
    {
        private readonly CompositorHost _host = new ();
        private readonly WindowSystem _system;

        public EffectsTests () => _system = _host.ConnectWindows ();

        public void Dispose () => _host.Dispose ();

        private void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                _system.Loop.RunOnce (10);
            }
        }

        [Fact]
        public unsafe void AFloatingWindowHasRoundedCornersAndAShadow ()
        {
            _host.Do (compositor => compositor.Effects = true);
            var background = new SKColor (0x33, 0x41, 0x55);
            var window = _system.CreateToplevel ();
            window.Size = new Size (200, 100);
            window.Render += frame => {
                for (var y = 0; y < frame.Height; y++)
                    new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) SKColors.Red);
            };
            window.Show ();

            // Once it has arrived, the middle is exactly what was sent.
            Until (() => _host.Pixel (100, 80) == SKColors.Red);
            // The very corner is not the window's, and below it the background is darkened.
            Until (() => _host.Pixel (0, 127) != SKColors.Red);
            Until (() => _host.Pixel (100, 133) is var shade && shade != background && shade.Blue < background.Blue);

            window.Maximize ();
            Until (() => _host.Pixel (0, 299) == SKColors.Red);
        }
    }
}
