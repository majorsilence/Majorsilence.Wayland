using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    // Inside the namespace, or the compositor's own Toplevel would be found first.
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    public sealed class DecorationTests : IDisposable
    {
        private const uint Left = 0x110;
        private static readonly SKColor background = new (0x33, 0x41, 0x55);
        private static readonly SKColor bar = TitleBar.ActiveBar;

        private readonly CompositorHost _host = new ();
        private readonly WindowSystem _system;
        private int _presses;

        public DecorationTests () => _system = _host.ConnectWindows ();

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private static unsafe void Fill (Frame frame, SKColor color)
        {
            for (var y = 0; y < frame.Height; y++)
                new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) color);
        }

        private void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                _system.Loop.RunOnce (10);
            }
        }

        private void Shows (int x, int y, SKColor color) => Until (() => _host.Pixel (x, y) == color);

        // 200 by 100, leaving the title bar to the compositor: its contents start 28 down.
        private Toplevel Show ()
        {
            var window = _system.CreateToplevel ();
            window.Size = new Size (200, 100);
            window.Render += frame => Fill (frame, SKColors.Red);
            window.PointerButton += _ => _presses++;
            window.Show ();
            Shows (0, 28, SKColors.Red);
            return window;
        }

        private void Drag (double fromX, double fromY, double toX, double toY) => _host.Do (compositor => {
            compositor.Seat.PointerMoved (fromX, fromY);
            compositor.Seat.PointerButton (Left, true);
            compositor.Seat.PointerMoved (toX, toY);
            compositor.Seat.PointerButton (Left, false);
        });

        private void Click (double x, double y) => Drag (x, y, x, y);

        [Fact]
        public void AWindowThatDoesNotDrawItsTitleBarIsGivenOne ()
        {
            var window = Show ();

            Shows (120, 3, bar);
            Assert.False (window.HasClientDecorations);
            Assert.Equal (new Size (200, 100), window.Size);
            Assert.Equal (background, _host.Pixel (0, 128));
        }

        [Fact]
        public void TheTitleBarMovesTheWindow ()
        {
            Show ();

            Drag (60, 10, 160, 110);

            Shows (150, 180, SKColors.Red);
            Shows (220, 103, bar);
            Assert.Equal (background, _host.Pixel (99, 180));
            // And never so far up that it cannot be taken hold of again.
            Drag (160, 110, 160, 0);
            Shows (220, 3, bar);
            Assert.Equal (0, _presses);
        }

        [Fact]
        public void ItsButtonsMaximizeAndClose ()
        {
            var window = Show ();
            var closed = false;
            window.CloseRequested += () => closed = true;

            Click (158, 14);
            Until (() => window.Size == new Size (400, 272));
            Shows (399, 299, SKColors.Red);

            // Let go elsewhere, a button does nothing.
            Drag (386, 14, 200, 200);
            Click (386, 14);
            Until (() => closed);
        }

        [Fact]
        public void ADoubleClickOnTheTitleBarMaximizesAndPutsBack ()
        {
            var window = Show ();

            Click (60, 10);
            Assert.Equal (new Size (200, 100), window.Size);
            Click (62, 11);
            Until (() => window.Size == new Size (400, 272));
            // Where the window is now, twice: the first of these does not go with the two before.
            Click (62, 11);
            Click (62, 11);
            Until (() => window.Size == new Size (200, 100));

            // A click and then a drag moves it, as do two clicks far apart nothing.
            Click (60, 10);
            Drag (60, 10, 160, 110);
            Shows (150, 180, SKColors.Red);
            Click (150, 110);
            Click (220, 110);
            _system.Loop.RunOnce (50);
            Assert.Equal ((new Size (200, 100), 0), (window.Size, _presses));
        }

        [Fact]
        public void TheEdgesAroundItResize ()
        {
            var window = Show ();

            // Just outside the bottom right corner.
            Drag (202, 130, 252, 160);

            Until (() => window.Size == new Size (250, 130));
            Assert.Equal (0, _presses);
        }
    }
}
