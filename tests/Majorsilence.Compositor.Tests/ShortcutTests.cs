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
            window.Title = name;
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
        public void TheOverviewShowsEveryWorkspaceAndWindowsCanBeDraggedBetweenThem ()
        {
            const uint W = 17;
            var one = Show ("one", SKColors.Red);
            var two = Show ("two", SKColors.Blue);

            void Drag (Func<Overview, SKPoint> from, Func<Overview, SKPoint> to) => _host.Do (compositor => {
                var overview = compositor.Overview!;
                var (start, end) = (from (overview), to (overview));
                compositor.Seat.PointerMoved (start.X, start.Y);
                compositor.Seat.PointerButton (0x110, true);
                compositor.Seat.PointerMoved (end.X, end.Y);
                compositor.Seat.PointerButton (0x110, false);
            });
            SKPoint Middle (SKRect rect) => new (rect.MidX, rect.MidY);
            Majorsilence.Compositor.Toplevel[] On (int workspace) => _host.Invoke (() => _host.Compositor.WindowsOn (workspace).ToArray ());

            Shortcut (W);
            // The one in use, and an empty one.
            Assert.Equal ([0, 1], _host.Invoke (() => _host.Compositor.Overview!.Workspaces));
            Drag (o => Middle (o.Small (0, _host.Compositor.Toplevels[^1])), o => Middle (o.Screen (1)));
            Assert.Single (On (0));
            Assert.Equal ("two", _host.Invoke (() => _host.Compositor.WindowsOn (1)[0].Title));
            Until (() => one.HasFocus && !two.HasFocus);
            // Still up, for more of the same; a click on the window now over there goes to it.
            Drag (o => Middle (o.Small (1, _host.Compositor.WindowsOn (1)[0])), o => Middle (o.Small (1, _host.Compositor.WindowsOn (1)[0])));
            Assert.Null (_host.Invoke (() => _host.Compositor.Overview));
            Assert.Equal (1, _host.Invoke (() => _host.Compositor.Workspace));
            Until (() => two.HasFocus);

            // Escape takes it away and changes nothing.
            Shortcut (W);
            Press (1);
            Assert.Null (_host.Invoke (() => _host.Compositor.Overview));
            Assert.Equal (1, _host.Invoke (() => _host.Compositor.Workspace));
            Assert.Empty (_keys);
        }

        [Fact]
        public void TabGoesRoundTheWindowsAndBack ()
        {
            var one = Show ("one", SKColors.Red);
            var two = Show ("two", SKColors.Blue);
            var three = Show ("three", SKColors.Lime);

            // With Super held, each press moves the choice on; nothing changes until it is let go.
            _host.Do (compositor => compositor.Seat.Modifiers (KeyBindings.Super, 0, 0, 0));
            Press (Tab);
            Press (Tab);
            Assert.Equal ("one", _host.Invoke (() => _host.Compositor.Switcher!.Selected.Title));
            Assert.True (three.HasFocus);
            _host.Do (compositor => compositor.Seat.Modifiers (0, 0, 0, 0));
            Until (() => one.HasFocus);
            Assert.Null (_host.Invoke (() => _host.Compositor.Switcher));

            // Pressed again it is back to the one just left, and Alt does what Super does.
            _host.Do (compositor => compositor.Seat.Modifiers (KeyBindings.Alt, 0, 0, 0));
            Press (Tab);
            _host.Do (compositor => compositor.Seat.Modifiers (0, 0, 0, 0));
            Until (() => three.HasFocus);

            // Escape leaves things as they were.
            _host.Do (compositor => compositor.Seat.Modifiers (KeyBindings.Alt, 0, 0, 0));
            Press (Tab);
            Press (1);
            _host.Do (compositor => compositor.Seat.Modifiers (0, 0, 0, 0));
            Assert.Null (_host.Invoke (() => _host.Compositor.Switcher));
            Assert.Equal ("three", _host.Invoke (() => _host.Compositor.Active!.Title));

            // And a click on a card chooses that one: the last is the one used longest ago.
            _host.Do (compositor => {
                compositor.Seat.Modifiers (KeyBindings.Alt, 0, 0, 0);
                compositor.Seat.Key (Tab, true);
                compositor.Seat.Key (Tab, false);
                var at = compositor.Switcher!.Card (2);
                compositor.Seat.PointerMoved (at.MidX, at.MidY);
                compositor.Seat.PointerButton (0x110, true);
                compositor.Seat.PointerButton (0x110, false);
                compositor.Seat.Modifiers (0, 0, 0, 0);
            });
            Until (() => two.HasFocus);
            Assert.False (one.HasFocus);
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
