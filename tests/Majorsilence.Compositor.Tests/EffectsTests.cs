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

        private int Width => _host.Invoke (() => _host.Compositor.WorkArea.Width);

        public void Dispose () => _host.Dispose ();

        private void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                _system.Loop.RunOnce (10);
            }
        }

        private unsafe Majorsilence.Wayland.Windowing.Toplevel Show (SKColor color)
        {
            var window = _system.CreateToplevel ();
            window.Size = new Size (200, 100);
            window.Render += frame => {
                for (var y = 0; y < frame.Height; y++)
                    new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) color);
            };
            window.Show ();
            Until (() => window.HasFocus);
            return window;
        }

        [Fact]
        public void TheWindowWithTheKeyboardIsOutlinedAndDoesNotArriveAgain ()
        {
            _host.Do (compositor => compositor.Effects = true);
            var mark = new SKColor (0x6f, 0xd3, 0xc1);
            var left = Show (SKColors.Red);
            var right = Show (SKColors.Blue);
            _host.Do (compositor => {
                // Snapping raises a window, so which is which is found first.
                var (red, blue) = (compositor.Toplevels[0], compositor.Toplevels[1]);
                compositor.Snap (red, SnapZone.Left);
                compositor.Snap (blue, SnapZone.Right);
                compositor.CloseAssist ();
            });

            // Side by side, the one in use has a line round it and the other has none.
            Until (() => _host.Pixel (Width / 2, 150) == mark);
            Assert.NotEqual (mark, _host.Pixel (0, 150));

            // Looked at at once: the focus moves without the window fading in again.
            long arrived = 0, after = 0;
            _host.Do (compositor => {
                arrived = compositor.Toplevels[0].Appeared;
                compositor.Activate (compositor.Toplevels[0]);
                after = compositor.Toplevels[^1].Appeared;
            });
            Assert.Equal (arrived, after);
            Until (() => left.HasFocus && !right.HasFocus);
            Until (() => _host.Pixel (0, 150) == mark);
            Assert.NotEqual (mark, _host.Pixel (Width / 2, 150));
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
