using System.Diagnostics;
using System.Drawing;
using Majorsilence.Shell;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    public sealed class TilingTests : IDisposable
    {
        private const uint Button = 0x110, Right_ = 0x111, T = 20, F = 33, H = 35, Two = 3, Left = 105, Right = 106, Down = 108;

        // 400 by 300, with no panel and, until a test says otherwise, no gaps.
        private readonly CompositorHost _host = new ();
        private readonly WindowSystem _system;

        public TilingTests ()
        {
            _system = _host.ConnectWindows ();
            Tile (new Tiling { On = true, Gap = 0 });
        }

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private void Tile (Tiling how) => _host.Do (compositor => compositor.Tiling = how);

        private void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                _system.Loop.RunOnce (10);
            }
        }

        private unsafe Toplevel Show (SKColor color, Action<Toplevel>? before = null)
        {
            var window = _system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (100, 80);
            window.Render += frame => {
                for (var y = 0; y < frame.Height; y++)
                    new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) color);
            };
            before?.Invoke (window);
            window.Show ();
            Until (() => window.HasFocus);
            return window;
        }

        private void Press (uint key, uint also = 0) => _host.Do (compositor => {
            compositor.Seat.Modifiers (KeyBindings.Super | also, 0, 0, 0);
            compositor.Seat.Key (key, true);
            compositor.Seat.Key (key, false);
            compositor.Seat.Modifiers (0, 0, 0, 0);
        });

        // With Super held, so that the compositor moves or sizes the window whatever is in it.
        private void Drag (uint button, int fromX, int fromY, int toX, int toY) => _host.Do (compositor => {
            compositor.Seat.Modifiers (KeyBindings.Super, 0, 0, 0);
            compositor.Seat.PointerMoved (fromX, fromY);
            compositor.Seat.PointerButton (button, true);
            compositor.Seat.PointerMoved ((fromX + toX) / 2, (fromY + toY) / 2);
            compositor.Seat.PointerMoved (toX, toY);
            compositor.Seat.PointerButton (button, false);
            compositor.Seat.Modifiers (0, 0, 0, 0);
        });

        private SKRectI? CellOf (int opened)
            => _host.Invoke (() => _host.Compositor.AllToplevels.OrderBy (w => w.Id).ElementAt (opened).Cell);

        [Fact]
        public void WindowsShareTheScreenAsTheyOpenAndClose ()
        {
            var red = Show (SKColors.Red);
            Until (() => red.Size == new Size (400, 300));

            var lime = Show (SKColors.Lime);
            Until (() => red.Size == new Size (200, 300) && lime.Size == new Size (200, 300));

            var blue = Show (SKColors.Blue);
            Until (() => lime.Size == new Size (200, 150) && blue.Size == new Size (200, 150));
            Until (() => _host.Pixel (100, 150) == SKColors.Red && _host.Pixel (300, 20) == SKColors.Lime && _host.Pixel (300, 280) == SKColors.Blue);

            red.Dispose ();
            Until (() => lime.Size == new Size (200, 300) && blue.Size == new Size (200, 300));
        }

        [Fact]
        public void ThereAreGapsBetweenWindowsAndAroundThem ()
        {
            Tile (new Tiling { On = true, Gap = 10, Main = 50 });
            Show (SKColors.Red);
            Show (SKColors.Lime);

            Assert.Equal (new SKRectI (10, 10, 195, 290), CellOf (0));
            Assert.Equal (new SKRectI (205, 10, 390, 290), CellOf (1));
        }

        [Fact]
        public void TurnedOffWindowsHaveTheirOwnSizesAgain ()
        {
            var red = Show (SKColors.Red);
            var lime = Show (SKColors.Lime);
            Until (() => lime.Size == new Size (200, 300));

            Press (T);

            Until (() => red.Size == new Size (100, 80) && lime.Size == new Size (100, 80));
            Press (T);
            Until (() => red.Size == new Size (200, 300) && lime.Size == new Size (200, 300));
        }

        [Fact]
        public void OnlyTheWorkspaceOnScreenIsSwitched ()
        {
            Tile (new Tiling { Gap = 0 });
            Press (T);

            Assert.True (_host.Invoke (() => _host.Compositor.IsTiling (0)));
            Assert.False (_host.Invoke (() => _host.Compositor.IsTiling (1)));
            var red = Show (SKColors.Red);
            Until (() => red.Size == new Size (400, 300));

            // Sent where windows float, it floats. Out of sight it does not draw, so it is followed there.
            Press (Two, KeyBindings.Shift);
            Press (Two);
            Until (() => red.Size == new Size (100, 80));
        }

        [Fact]
        public void AWindowPutAwayLeavesItsRoomAndComesBackToItsPlace ()
        {
            var red = Show (SKColors.Red);
            var lime = Show (SKColors.Lime);
            Press (Left);
            Until (() => red.HasFocus);

            Press (H);
            Until (() => lime.Size == new Size (400, 300));

            _host.Do (compositor => compositor.Activate (compositor.Toplevels.Find (w => w.Minimized)!));
            Until (() => lime.Size == new Size (200, 300) && _host.Pixel (50, 50) == SKColors.Red);
        }

        [Fact]
        public void ADialogFloatsAndStaysAboveWhenATileIsClicked ()
        {
            var red = Show (SKColors.Red);
            var dialog = Show (SKColors.Blue, w => w.Parent = red);
            var lime = Show (SKColors.Lime);
            Assert.Null (CellOf (1));
            Assert.Equal (new Size (100, 80), dialog.Size);
            Until (() => red.Size == new Size (200, 300) && lime.Size == new Size (200, 300));

            _host.Do (compositor => {
                compositor.Seat.PointerMoved (10, 290);
                compositor.Seat.PointerButton (Button, true);
                compositor.Seat.PointerButton (Button, false);
            });

            Until (() => red.HasFocus);
            var middle = _host.Invoke (() => _host.Compositor.AllToplevels.Single (w => w.Parent is not null).Bounds);
            Until (() => _host.Pixel (middle.MidX, middle.MidY) == SKColors.Blue);
        }

        [Fact]
        public void AWindowOfOneSizeFloats ()
        {
            var red = Show (SKColors.Red, w => (w.MinimumSize, w.MaximumSize) = (new Size (100, 80), new Size (100, 80)));

            Assert.Null (CellOf (0));
            Assert.Equal (new Size (100, 80), red.Size);
        }

        [Fact]
        public void OneWindowCanBeLetOutAndTakenBack ()
        {
            var red = Show (SKColors.Red);
            var lime = Show (SKColors.Lime);
            Until (() => red.Size == new Size (200, 300));

            Press (T, KeyBindings.Shift);
            Until (() => lime.Size == new Size (100, 80) && red.Size == new Size (400, 300));

            Press (T, KeyBindings.Shift);
            Until (() => red.Size == new Size (200, 300) && lime.Size == new Size (200, 300));
        }

        [Fact]
        public void ArrowsGoBetweenTilesMoveThemAndSizeThem ()
        {
            var red = Show (SKColors.Red);
            var lime = Show (SKColors.Lime);
            var blue = Show (SKColors.Blue);

            Press (Left);
            Until (() => red.HasFocus);
            // Back to the one of the two come from.
            Press (Right);
            Until (() => blue.HasFocus);

            Press (Left, KeyBindings.Shift);
            Until (() => blue.Size == new Size (200, 300) && red.Size == new Size (200, 150) && blue.HasFocus);
            Until (() => _host.Pixel (10, 290) == SKColors.Blue && _host.Pixel (390, 290) == SKColors.Red && _host.Pixel (390, 10) == SKColors.Lime);

            Press (Right, KeyBindings.Control);
            Until (() => blue.Size == new Size (240, 300) && red.Size == new Size (160, 150));
            Press (Right);
            Until (() => red.HasFocus);
            // The last of its column and row grows too, towards the others.
            Press (Down, KeyBindings.Control);
            Until (() => red.Size == new Size (160, 190) && lime.Size == new Size (160, 110));
            Press (Right, KeyBindings.Control);
            Until (() => red.Size == new Size (200, 190) && blue.Size == new Size (200, 300));
            Press (Left, KeyBindings.Control);
            Until (() => red.Size == new Size (160, 190) && blue.Size == new Size (240, 300));
        }

        [Fact]
        public void ATileDroppedOnAnotherChangesPlacesWithIt ()
        {
            var red = Show (SKColors.Red);
            var lime = Show (SKColors.Lime);
            Until (() => red.Size == new Size (200, 300) && lime.Size == new Size (200, 300));

            Drag (Button, 50, 150, 350, 150);
            Until (() => _host.Pixel (10, 10) == SKColors.Lime && _host.Pixel (390, 10) == SKColors.Red);

            // Dropped where it was, it stays there.
            Drag (Button, 50, 150, 80, 200);
            Until (() => lime.Size == new Size (200, 300) && _host.Pixel (10, 10) == SKColors.Lime);
        }

        [Fact]
        public void DraggingAnEdgeSizesTheTilesOnBothSides ()
        {
            var red = Show (SKColors.Red);
            var lime = Show (SKColors.Lime);
            Until (() => red.Size == new Size (200, 300) && lime.Size == new Size (200, 300));

            Drag (Right_, 150, 150, 200, 150);
            Until (() => red.Size == new Size (250, 300) && lime.Size == new Size (150, 300));

            // As small as they go.
            Drag (Right_, 200, 150, 399, 150);
            Until (() => red.Size == new Size (320, 300) && lime.Size == new Size (80, 300));
        }

        [Fact]
        public void AMaximizedTileCoversTheOthersWhileItIsInUse ()
        {
            var red = Show (SKColors.Red);
            var lime = Show (SKColors.Lime);
            Press (F);
            Until (() => lime.Size == new Size (400, 300) && _host.Pixel (10, 10) == SKColors.Lime);

            Press (F);
            Until (() => lime.Size == new Size (200, 300) && _host.Pixel (10, 10) == SKColors.Red);
        }

        [Fact]
        public void EachScreenHasItsOwnTilesAndAWindowCanGoAcross ()
        {
            _host.Do (compositor => compositor.AddOutput ("second", 300, 300));
            var red = Show (SKColors.Red);
            var lime = Show (SKColors.Lime);
            Until (() => red.Size == new Size (200, 300) && lime.Size == new Size (200, 300));

            Press (Right, KeyBindings.Shift);
            Until (() => red.Size == new Size (400, 300) && lime.Size == new Size (300, 300));
            Assert.Equal (new SKRectI (400, 0, 700, 300), CellOf (1));

            // By the pointer it is brought back, in front of the one it is dropped on.
            Drag (Button, 500, 100, 100, 100);
            Until (() => red.Size == new Size (200, 300) && lime.Size == new Size (200, 300));
            Assert.Equal (0, CellOf (1)!.Value.Left);

            // And a monitor that goes leaves its windows to the other.
            Press (Right);
            Press (Right, KeyBindings.Shift);
            Until (() => red.Size == new Size (300, 300));
            _host.Do (compositor => compositor.RemoveOutput (compositor.Outputs[1]));
            Until (() => red.Size == new Size (200, 300) && lime.Size == new Size (200, 300));
        }

        [Theory]
        [InlineData (nameof (TileLayout.Main), 1, new[] { 1 })]
        [InlineData (nameof (TileLayout.Main), 4, new[] { 1, 3 })]
        [InlineData (nameof (TileLayout.Columns), 3, new[] { 1, 1, 1 })]
        [InlineData (nameof (TileLayout.Grid), 2, new[] { 1, 1 })]
        [InlineData (nameof (TileLayout.Grid), 3, new[] { 1, 2 })]
        [InlineData (nameof (TileLayout.Grid), 4, new[] { 2, 2 })]
        [InlineData (nameof (TileLayout.Grid), 5, new[] { 1, 2, 2 })]
        [InlineData (nameof (TileLayout.Grid), 7, new[] { 2, 2, 3 })]
        public void TheLayoutsHaveTheseColumns (string layout, int windows, int[] columns)
            => Assert.Equal (columns, TileGrid.Columns (Enum.Parse<TileLayout> (layout), windows));

        [Fact]
        public void TheTilesAndGapsFillTheAreaExactly ()
        {
            for (var length = 90; length < 1000; length += 7)
                foreach (var gap in (int[]) [0, 3, 32])
                    for (var count = 1; count < 12; count++) {
                        var parts = TileGrid.Divide (5, 5 + length, gap, Enumerable.Range (1, count).Select (i => (double) i).ToArray ());
                        var between = parts[0].From - 5;
                        Assert.Equal (5 + length - between, parts[^1].To);
                        for (var i = 0; i < count; i++) {
                            Assert.True (parts[i].To >= parts[i].From);
                            Assert.True (i == 0 || parts[i].From - parts[i - 1].To == between);
                        }
                    }
        }
    }
}
