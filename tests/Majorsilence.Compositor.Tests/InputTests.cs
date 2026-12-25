using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland.Windowing;
using Majorsilence.Wayland.Windowing.Input;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    // Inside the namespace, or the compositor's own types would be found first.
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;
    using Window = Majorsilence.Wayland.Windowing.Window;
    using Popup = Majorsilence.Wayland.Windowing.Popup;

    public sealed class InputTests : IDisposable
    {
        private const uint Left = 0x110, Right = 0x111;
        private const uint KeyA = 30;
        private const uint Shift = 1;

        private readonly CompositorHost _host = new ();
        private readonly List<string> _log = new ();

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

        private static void Until (WindowSystem system, Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                system.Loop.RunOnce (10);
            }
        }

        private void Record (string name, Window window)
        {
            window.PointerMoved += move => _log.Add ($"{name} at {move.X},{move.Y}");
            window.PointerLeft += () => _log.Add ($"{name} left");
            window.PointerButton += input => _log.Add ($"{name} {input.Button} {(input.Pressed ? "down" : "up")}");
            window.Scroll += input => _log.Add ($"{name} scroll {input.DeltaX},{input.DeltaY}");
            window.KeyDown += key => _log.Add ($"{name} key {key.Text}");
            window.FocusChanged += focused => _log.Add ($"{name} focus {focused}");
        }

        // A window of 100 by 80, on screen, with everything that happens to it recorded.
        private Toplevel Show (WindowSystem system, CompositorHost host, string name, SKColor color)
        {
            var window = system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (100, 80);
            window.Render += frame => Fill (frame, color);
            Record (name, window);
            window.Show ();
            Until (system, () => window.HasFocus);
            return window;
        }

        private void Heard (WindowSystem system, string entry) => Until (system, () => _log.Contains (entry));

        private static void Click (CompositorHost host, double x, double y, uint button = Left)
            => host.Do (compositor => {
                compositor.Seat.PointerMoved (x, y);
                compositor.Seat.PointerButton (button, true);
                compositor.Seat.PointerButton (button, false);
            });

        private static void Press (CompositorHost host, uint key)
            => host.Do (compositor => {
                compositor.Seat.Key (key, true);
                compositor.Seat.Key (key, false);
            });

        [Fact]
        public void ThePointerReachesTheWindowUnderIt ()
        {
            var system = _host.ConnectWindows ();
            Show (system, _host, "one", SKColors.Red);

            _host.Do (compositor => compositor.Seat.PointerMoved (10, 20));
            Heard (system, "one at 10,20");
            _host.Do (compositor => compositor.Seat.PointerMoved (30, 40));
            Heard (system, "one at 30,40");
            _host.Do (compositor => {
                compositor.Seat.PointerButton (Left, true);
                compositor.Seat.PointerButton (Left, false);
                compositor.Seat.PointerScroll (0, 2);
            });
            Heard (system, "one scroll 0,2");
            Assert.Contains ("one Left down", _log);
            Assert.Contains ("one Left up", _log);

            _host.Do (compositor => compositor.Seat.PointerMoved (300, 200));
            Heard (system, "one left");
        }

        [Fact]
        public void TheKeyboardTypesWithItsModifiers ()
        {
            var system = _host.ConnectWindows ();
            Show (system, _host, "one", SKColors.Red);

            Press (_host, KeyA);
            Heard (system, "one key a");

            _host.Do (compositor => compositor.Seat.Modifiers (Shift, 0, 0, 0));
            Press (_host, KeyA);
            Heard (system, "one key A");
        }

        [Fact]
        public void AClickRaisesAWindowAndGivesItTheKeyboard ()
        {
            var system = _host.ConnectWindows ();
            var first = Show (system, _host, "one", SKColors.Red);
            var second = Show (system, _host, "two", SKColors.Blue);
            Until (system, () => !first.HasFocus);

            // The second window hangs 32 down and right of the first, which shows above and left of it.
            Click (_host, 10, 10);
            Until (system, () => first.HasFocus && !second.HasFocus);
            Until (system, () => _host.Pixel (40, 40) == SKColors.Red);
            Press (_host, KeyA);
            Heard (system, "one key a");
        }

        [Fact]
        public void APressElsewhereClosesAMenu ()
        {
            var system = _host.ConnectWindows ();
            var window = Show (system, _host, "one", SKColors.Red);
            var dismissed = false;
            Popup? menu = null;
            window.PointerButton += input => {
                if (!input.Pressed || input.Button != PointerButtonCode.Right)
                    return;

                menu = system.CreatePopup (window);
                menu.Size = new Size (50, 30);
                menu.Grabs = true;
                menu.Placement = new PopupPlacement { AnchorRectangle = new Rectangle (10, 10, 1, 1) };
                menu.Render += frame => Fill (frame, SKColors.Lime);
                menu.Dismissed += () => dismissed = true;
                Record ("menu", menu);
                menu.Show ();
            };

            Click (_host, 10, 10, Right);
            Until (system, () => menu is { HasFocus: true });
            // Well clear of the cursor, which is drawn over the menu.
            Until (system, () => _host.Pixel (55, 38) == SKColors.Lime);
            _host.Do (compositor => compositor.Seat.PointerMoved (20, 20));
            Heard (system, "menu at 10,9");
            Assert.False (dismissed);

            Click (_host, 300, 200);
            Until (system, () => dismissed);
            Until (system, () => window.HasFocus);
            Until (system, () => _host.Pixel (55, 38) == SKColors.Red);
        }

        [Fact]
        public void AWindowCanBeDraggedAbout ()
        {
            var system = _host.ConnectWindows ();
            var window = Show (system, _host, "one", SKColors.Red);
            window.PointerButton += input => {
                if (input.Pressed)
                    window.BeginMove ();
            };

            _host.Do (compositor => {
                compositor.Seat.PointerMoved (10, 10);
                compositor.Seat.PointerButton (Left, true);
            });
            Heard (system, "one left");
            _host.Do (compositor => {
                compositor.Seat.PointerMoved (210, 110);
                compositor.Seat.PointerButton (Left, false);
            });

            Until (system, () => _host.Pixel (200, 100) == SKColors.Red);
            Assert.NotEqual (SKColors.Red, _host.Pixel (199, 100));
            // The pointer is the window's again, where it was before.
            Heard (system, "one at 10,10");
        }

        [Fact]
        public void TheCursorAClientSetsIsDrawn ()
        {
            var system = _host.ConnectWindows ();
            var window = Show (system, _host, "one", SKColors.Red);
            var pixels = new byte[4 * 4 * 4];
            Array.Fill (pixels, (byte) 0xff);
            window.CursorImage = new CursorImage (pixels, new Size (4, 4), Point.Empty);

            _host.Do (compositor => compositor.Seat.PointerMoved (50, 50));

            Until (system, () => _host.Pixel (51, 51) == SKColors.White);
            _host.Do (compositor => compositor.Seat.PointerMoved (300, 200));
            Until (system, () => _host.Pixel (51, 51) == SKColors.Red);
        }

        [Fact]
        public void ANestedCompositorPassesInputOnToItsClients ()
        {
            using var nested = new CompositorHost (200, 150, desktop: _host.Connect ());
            var system = nested.ConnectWindows ();
            Show (system, nested, "inner", SKColors.Blue);
            // The nested output appears on the outer one, inside the frame of its window.
            Until (system, () => _host.Invoke (() => _host.Compositor.Toplevels.Count == 1));
            var origin = SKPointI.Empty;
            Until (system, () => (origin = Find (SKColors.Blue)) != SKPointI.Empty);

            Click (_host, origin.X + 10, origin.Y + 20);
            Heard (system, "inner Left up");
            Assert.Contains ("inner at 10,20", _log);
            Press (_host, KeyA);
            Heard (system, "inner key a");

            _host.Do (compositor => compositor.Seat.Modifiers (Shift, 0, 0, 0));
            Press (_host, KeyA);
            Heard (system, "inner key A");
            Assert.Empty (nested.Failures);
        }

        // The top left of the first area of a colour on the outer output.
        private SKPointI Find (SKColor color) => _host.Invoke (() => {
            var picture = _host.Compositor.Picture;
            for (var y = 0; y < picture.Height; y++)
                for (var x = 0; x < picture.Width; x++)
                    if (picture.GetPixel (x, y) == color)
                        return new SKPointI (x, y);
            return SKPointI.Empty;
        });
    }
}
