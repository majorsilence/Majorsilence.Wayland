using System.Diagnostics;
using System.Drawing;
using Majorsilence.Compositor.Hardware;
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
        private const uint KeyA = 30, F2 = 60, BackSpace = 14, LeftControl = 29, LeftShift = 42, LeftAlt = 56;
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
        public void KeysFromHardwareCarryTheirModifiers ()
        {
            var system = _host.ConnectWindows ();
            Show (system, _host, "one", SKColors.Red);
            var keyboard = _host.Invoke (() => new Keyboard (_host.Compositor.Seat, DefaultKeymap.Load ()));
            var quits = 0;
            keyboard.QuitRequested += () => quits++;
            var consoles = new List<uint> ();
            keyboard.SwitchRequested += consoles.Add;
            void Hold (uint key, bool down) => _host.Do (_ => keyboard.Key (key, down));
            void Tap (uint key)
            {
                Hold (key, true);
                Hold (key, false);
            }

            Hold (LeftShift, true);
            Tap (KeyA);
            Heard (system, "one key A");
            Hold (LeftShift, false);
            Tap (KeyA);
            Heard (system, "one key a");

            // Backspace alone is the application's.
            Tap (BackSpace);
            Assert.Equal (0, _host.Invoke (() => quits));
            Hold (LeftControl, true);
            Hold (LeftAlt, true);
            Tap (BackSpace);
            Assert.Equal (1, _host.Invoke (() => quits));
            Tap (F2);
            Assert.Equal ([2u], consoles);
            _host.Do (_ => keyboard.Dispose ());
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
        public void ADragAskedForLateStartsFromWhereTheButtonWentDown ()
        {
            var system = _host.ConnectWindows ();
            var window = Show (system, _host, "one", SKColors.Red);
            var pressed = false;
            window.PointerButton += input => pressed = input.Pressed;
            window.PointerMoved += move => {
                if (pressed)
                    window.BeginMove ();
            };

            _host.Do (compositor => {
                compositor.Seat.PointerMoved (10, 10);
                compositor.Seat.PointerButton (Left, true);
                compositor.Seat.PointerMoved (60, 40);
            });
            // Nothing more moves: the window catches up as soon as it asks.
            Until (system, () => _host.Pixel (140, 100) == SKColors.Red);
            Assert.NotEqual (SKColors.Red, _host.Pixel (49, 30));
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

        [Theory]
        // The corner dragged, where the window then begins and its size.
        [InlineData (ResizeEdge.BottomRight, 0, 0, 130, 100)]
        [InlineData (ResizeEdge.TopLeft, -30, -20, 130, 100)]
        public void AWindowCanBeResizedByItsEdges (ResizeEdge edge, int left, int top, int width, int height)
        {
            var system = _host.ConnectWindows ();
            var window = Show (system, _host, "one", SKColors.Red);
            var starting = false;
            window.PointerButton += input => {
                if (input.Pressed && starting)
                    window.BeginMove ();
                else if (input.Pressed)
                    window.BeginResize (edge);
            };

            // Away from the corner of the output, so there is room to grow up and left.
            starting = true;
            Drag (system, 10, 10, 110, 100);
            // Sampled clear of the cursor.
            Until (system, () => _host.Pixel (150, 130) == SKColors.Red);
            starting = false;

            var (dx, dy) = edge == ResizeEdge.TopLeft ? (-30, -20) : (30, 20);
            Drag (system, 150, 130, 150 + dx, 130 + dy);

            Until (system, () => window.Size == new Size (width, height));
            Until (system, () => _host.Pixel (100 + left, 90 + top) == SKColors.Red && _host.Pixel (99 + left + width, 89 + top + height) == SKColors.Red);
            Assert.NotEqual (SKColors.Red, _host.Pixel (99 + left, 90 + top));
            Assert.NotEqual (SKColors.Red, _host.Pixel (100 + left + width, 89 + top + height));
        }

        // Presses at one point, waits for the compositor to take the pointer, and lets go at another.
        private void Drag (WindowSystem system, double fromX, double fromY, double toX, double toY)
        {
            _log.Clear ();
            _host.Do (compositor => {
                compositor.Seat.PointerMoved (fromX, fromY);
                compositor.Seat.PointerButton (Left, true);
            });
            Heard (system, "one left");
            _host.Do (compositor => {
                compositor.Seat.PointerMoved (toX, toY);
                compositor.Seat.PointerButton (Left, false);
            });
        }

        // Reading blocks until the other application has sent, so it needs this thread to run that one.
        private static string Paste (WindowSystem into, WindowSystem from)
        {
            var paste = Task.Run (into.Clipboard.GetText);
            Until (from, () => paste.IsCompleted);
            return paste.Result;
        }

        [Fact]
        public void TextCopiedInOneApplicationIsPastedInAnother ()
        {
            var first = _host.ConnectWindows ();
            var one = Show (first, _host, "one", SKColors.Red);
            Press (_host, KeyA);
            Heard (first, "one key a");
            first.Clipboard.SetText ("copied \u00e9");
            first.Connection.Roundtrip ();

            var second = _host.ConnectWindows ();
            Show (second, _host, "two", SKColors.Blue);
            Until (first, () => !one.HasFocus);

            // Reading blocks until the other application has sent, so it needs this thread to run it.
            Assert.Equal ("copied \u00e9", Paste (second, from: first));
        }

        [Fact]
        public void OnlyTheApplicationBeingTypedIntoCanCopy ()
        {
            var first = _host.ConnectWindows ();
            var one = Show (first, _host, "one", SKColors.Red);
            Press (_host, KeyA);
            Heard (first, "one key a");
            var second = _host.ConnectWindows ();
            var two = Show (second, _host, "two", SKColors.Blue);
            Until (first, () => !one.HasFocus);

            first.Clipboard.SetText ("from behind");
            first.Connection.Roundtrip ();

            Assert.Equal (string.Empty, Paste (second, from: first));
            Assert.True (two.HasFocus);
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
