using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    public sealed class SnappingTests : IDisposable
    {
        private const uint Button = 0x110, Escape = 1, Left = 105, Up = 103, Down = 108;

        // 400 by 300, with no panel.
        private readonly CompositorHost _host = new ();
        private readonly WindowSystem _system;

        public SnappingTests () => _system = _host.ConnectWindows ();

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
            window.PointerButton += input => {
                if (input.Pressed)
                    window.BeginMove ();
            };
            window.Show ();
            Until (() => window.HasFocus);
            return window;
        }

        // Takes hold of a window at one point and drops it at another.
        private void Drag (int fromX, int fromY, int toX, int toY)
        {
            _host.Do (compositor => {
                compositor.Seat.PointerMoved (fromX, fromY);
                compositor.Seat.PointerButton (Button, true);
            });
            // Until the client has asked to be moved.
            var clock = Stopwatch.StartNew ();
            while (clock.ElapsedMilliseconds < 200)
                _system.Loop.RunOnce (10);
            _host.Do (compositor => {
                compositor.Seat.PointerMoved (toX, toY);
                compositor.Seat.PointerButton (Button, false);
            });
        }

        private void Click (double x, double y) => _host.Do (compositor => {
            compositor.Seat.PointerMoved (x, y);
            compositor.Seat.PointerButton (Button, true);
            compositor.Seat.PointerButton (Button, false);
        });

        private void Shortcut (uint key) => _host.Do (compositor => {
            compositor.Seat.Modifiers (KeyBindings.Super, 0, 0, 0);
            compositor.Seat.Key (key, true);
            compositor.Seat.Key (key, false);
            compositor.Seat.Modifiers (0, 0, 0, 0);
        });

        private SnapZone? Offered => _host.Invoke (() => _host.Compositor.Assist?.Zone);

        [Theory]
        [InlineData (0, 150, 200, 300)]
        [InlineData (399, 150, 200, 300)]
        [InlineData (0, 10, 200, 150)]
        [InlineData (399, 299, 200, 150)]
        public void AWindowDroppedAtTheEdgeTakesThatPartOfTheScreen (int x, int y, int width, int height)
        {
            var window = Show (SKColors.Red);

            Drag (10, 10, x, y);

            Until (() => window.Size == new Size (width, height));
            var corner = (x < 200 ? 1 : 398, y < 150 ? 1 : 298);
            Until (() => _host.Pixel (corner.Item1, corner.Item2) == SKColors.Red);
            // Nothing else is open, so nothing is offered.
            Assert.Null (Offered);
        }

        [Fact]
        public void DraggedAwayItHasItsOldSizeAgain ()
        {
            var window = Show (SKColors.Red);
            Drag (10, 10, 0, 150);
            Until (() => window.Size == new Size (200, 300));

            Drag (100, 10, 180, 120);

            Until (() => window.Size == new Size (100, 80));
            // Under the pointer, at the same part of its width.
            Until (() => _host.Pixel (180, 120) == SKColors.Red);
            Until (() => _host.Pixel (5, 250) != SKColors.Red);
        }

        [Fact]
        public void TheOtherWindowIsOfferedTheOtherHalf ()
        {
            var first = Show (SKColors.Red);
            var second = Show (SKColors.Blue);

            Drag (40, 40, 0, 150);

            Until (() => second.Size == new Size (200, 300));
            Assert.Equal (SnapZone.Right, Offered);
            var card = _host.Invoke (() => _host.Compositor.Assist!.Card (0));
            Click (card.MidX, card.MidY);

            Until (() => first.Size == new Size (200, 300) && first.HasFocus);
            Until (() => _host.Pixel (300, 250) == SKColors.Red && _host.Pixel (100, 250) == SKColors.Blue);
            Assert.Null (Offered);
        }

        [Fact]
        public void QuartersAreOfferedOneAfterAnother ()
        {
            Show (SKColors.Red);
            var second = Show (SKColors.Lime);
            var third = Show (SKColors.Blue);

            Drag (70, 70, 0, 10);
            Until (() => third.Size == new Size (200, 150));
            Assert.Equal (SnapZone.TopRight, Offered);
            var card = _host.Invoke (() => _host.Compositor.Assist!.Card (0));
            Click (card.MidX, card.MidY);

            Until (() => second.Size == new Size (200, 150));
            // Below the one just filled.
            Assert.Equal (SnapZone.BottomRight, Offered);
        }

        [Fact]
        public void EscapeTurnsTheOfferDown ()
        {
            var first = Show (SKColors.Red);
            Show (SKColors.Blue);
            Drag (40, 40, 0, 150);
            Until (() => Offered is not null);

            _host.Do (compositor => {
                compositor.Seat.Key (Escape, true);
                compositor.Seat.Key (Escape, false);
            });

            Assert.Null (Offered);
            Assert.Equal (new Size (100, 80), first.Size);
        }

        [Fact]
        public void ArrowsMoveAWindowBetweenHalvesQuartersAndTheWholeScreen ()
        {
            var window = Show (SKColors.Red);

            Shortcut (Left);
            Until (() => window.Size == new Size (200, 300));
            Shortcut (Up);
            Until (() => window.Size == new Size (200, 150));
            Shortcut (Down);
            Until (() => window.Size == new Size (200, 300));
            Shortcut (Down);
            Until (() => window.Size == new Size (200, 150));
            Until (() => _host.Pixel (10, 250) == SKColors.Red);
        }
    }
}
