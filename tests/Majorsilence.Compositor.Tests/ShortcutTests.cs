using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    // Inside the namespace, or the compositor's own types would be found first.
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    public sealed class ShortcutTests : IDisposable
    {
        private const uint Left = 0x110, Right = 0x111;
        private const uint Key1 = 2, Key2 = 3, Tab = 15, Q = 16, Enter = 28, F = 33, A = 30;
        private static readonly SKColor background = new (0x33, 0x41, 0x55);

        private readonly CompositorHost _host = new ();
        private readonly WindowSystem _system;
        private readonly List<string> _keys = new ();

        public ShortcutTests () => _system = _host.ConnectWindows ();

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

        // 100 by 80; the first is put at the top left, and each after it 32 further down and right.
        private Toplevel Show (string name, SKColor color)
        {
            var window = _system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (100, 80);
            window.Render += frame => Fill (frame, color);
            window.KeyDown += key => _keys.Add ($"{name} {key.KeyCode}");
            window.Show ();
            Until (() => window.HasFocus);
            return window;
        }

        // A key with Super held, and Shift if asked.
        private void Shortcut (uint key, bool shift = false)
        {
            var modifiers = KeyBindings.Super | (shift ? KeyBindings.Shift : 0);
            _host.Do (compositor => {
                compositor.Seat.Modifiers (modifiers, 0, 0, 0);
                compositor.Seat.Key (key, true);
                compositor.Seat.Key (key, false);
                compositor.Seat.Modifiers (0, 0, 0, 0);
            });
        }

        private void Press (uint key) => _host.Do (compositor => {
            compositor.Seat.Key (key, true);
            compositor.Seat.Key (key, false);
        });

        [Fact]
        public void WorkspacesHoldTheirOwnWindows ()
        {
            var one = Show ("one", SKColors.Red);
            Shows (0, 0, SKColors.Red);

            Shortcut (Key2);
            Shows (0, 0, background);
            Until (() => !one.HasFocus);
            var two = Show ("two", SKColors.Blue);
            Shows (40, 40, SKColors.Blue);

            Shortcut (Key1);
            Until (() => one.HasFocus && !two.HasFocus);
            Shows (0, 0, SKColors.Red);
            Assert.Equal (background, _host.Pixel (110, 90));

            // Taken along to the second workspace, it is no longer on the first.
            Shortcut (Key2, shift: true);
            Shows (0, 0, background);
            Shortcut (Key2);
            Shows (0, 0, SKColors.Red);
            Until (() => one.HasFocus);
            // The shortcuts themselves reached nobody.
            Press (A);
            Until (() => _keys.Count > 0);
            Assert.Equal (["one 30"], _keys);
        }

        [Fact]
        public void TabGoesRoundTheWindowsAndBack ()
        {
            var one = Show ("one", SKColors.Red);
            var two = Show ("two", SKColors.Blue);
            var three = Show ("three", SKColors.Lime);

            // With Super held throughout, each press goes one window further down.
            _host.Do (compositor => compositor.Seat.Modifiers (KeyBindings.Super, 0, 0, 0));
            Press (Tab);
            Until (() => two.HasFocus);
            Press (Tab);
            Until (() => one.HasFocus);
            _host.Do (compositor => compositor.Seat.Modifiers (0, 0, 0, 0));

            // Let go and pressed again, it is back to the one just left.
            Shortcut (Tab);
            Until (() => two.HasFocus);
            Assert.False (three.HasFocus);
            Assert.Empty (_keys);
        }

        [Fact]
        public void TheActiveWindowCanBeMaximizedAndClosed ()
        {
            var window = Show ("one", SKColors.Red);
            var closed = false;
            window.CloseRequested += () => closed = true;

            Shortcut (F);
            Until (() => window.Size == new Size (400, 300));
            Shortcut (F);
            Until (() => window.Size == new Size (100, 80));
            Shortcut (Q);
            Until (() => closed);
        }

        [Fact]
        public void TheTerminalIsAskedFor ()
        {
            var asked = 0;
            _host.Do (compositor => compositor.Bindings.OpenTerminal = () => asked++);

            Shortcut (Enter);

            Assert.Equal (1, _host.Invoke (() => asked));
        }

        [Fact]
        public void SuperDragsWindowsByAnyPartOfThem ()
        {
            var window = Show ("one", SKColors.Red);
            var pressed = 0;
            window.PointerButton += _ => pressed++;
            Shows (0, 0, SKColors.Red);

            void Drag (uint button, double fromX, double fromY, double toX, double toY) => _host.Do (compositor => {
                compositor.Seat.Modifiers (KeyBindings.Super, 0, 0, 0);
                compositor.Seat.PointerMoved (fromX, fromY);
                compositor.Seat.PointerButton (button, true);
                compositor.Seat.PointerMoved (toX, toY);
                compositor.Seat.PointerButton (button, false);
                compositor.Seat.Modifiers (0, 0, 0, 0);
            });

            Drag (Left, 50, 40, 150, 140);
            Shows (195, 175, SKColors.Red);
            Assert.Equal (background, _host.Pixel (99, 99));

            // Near the bottom right corner, which follows the pointer.
            Drag (Right, 190, 170, 220, 190);
            Until (() => window.Size == new Size (130, 100));
            // Sampled clear of the cursor.
            Shows (225, 105, SKColors.Red);
            Shows (105, 195, SKColors.Red);
            Assert.Equal (0, pressed);
        }
    }
}
