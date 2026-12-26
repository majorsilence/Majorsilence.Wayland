using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    public sealed class MinimizeTests : IDisposable
    {
        private const uint Tab = 15, H = 35;

        private readonly CompositorHost _host = new ();
        private readonly WindowSystem _system;

        public MinimizeTests () => _system = _host.ConnectWindows ();

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                _system.Loop.RunOnce (10);
            }
        }

        // 100 by 80; the first is put at the top left, and each after it 32 further down and right.
        private unsafe Toplevel Show (SKColor color)
        {
            var window = _system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (100, 80);
            window.Render += frame => {
                for (var y = 0; y < frame.Height; y++)
                    new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) color);
            };
            window.Show ();
            Until (() => window.HasFocus);
            return window;
        }

        private void Shortcut (uint key) => _host.Do (compositor => {
            compositor.Seat.Modifiers (KeyBindings.Super, 0, 0, 0);
            compositor.Seat.Key (key, true);
            compositor.Seat.Key (key, false);
            compositor.Seat.Modifiers (0, 0, 0, 0);
        });

        [Fact]
        public void AWindowThatAsksToBeMinimizedIsPutAwayAndAnotherTakesTheKeyboard ()
        {
            var red = Show (SKColors.Red);
            var blue = Show (SKColors.Blue);
            Until (() => _host.Pixel (50, 50) == SKColors.Blue);

            blue.Minimize ();

            Until (() => red.HasFocus && _host.Pixel (50, 50) == SKColors.Red);
            Assert.False (blue.HasFocus);
            Assert.Equal (2, _host.Invoke (() => _host.Compositor.Toplevels.Count));

            _host.Do (compositor => compositor.Activate (compositor.Toplevels[0]));
            Until (() => blue.HasFocus && _host.Pixel (50, 50) == SKColors.Blue);
        }

        [Fact]
        public void SwitchingWindowsBringsBackOneThatWasPutAway ()
        {
            var only = Show (SKColors.Red);
            Shortcut (H);
            Until (() => !only.HasFocus && _host.Pixel (50, 50) != SKColors.Red);

            Shortcut (Tab);

            Until (() => only.HasFocus && _host.Pixel (50, 50) == SKColors.Red);
        }
    }
}
