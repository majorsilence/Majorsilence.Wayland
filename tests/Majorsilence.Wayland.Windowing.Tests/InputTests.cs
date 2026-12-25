using Majorsilence.Wayland.Windowing.Input;
using Xunit;

namespace Majorsilence.Wayland.Windowing.Tests
{
    public class InputTests
    {
        // evdev key codes
        private const uint E = 18, A = 30, Apostrophe = 40, LeftShift = 42, Enter = 28;

        private static (List<KeyInput> Down, List<KeyInput> Up) Record (Window window)
        {
            var down = new List<KeyInput> ();
            var up = new List<KeyInput> ();
            window.KeyDown += down.Add;
            window.KeyUp += up.Add;
            return (down, up);
        }

        [Fact]
        public void Keys_become_symbols_and_text_under_the_keymap ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            var (down, up) = Record (window);
            harness.FocusKeyboard ();
            Assert.True (window.HasFocus);

            harness.Key (A, true);
            harness.Key (A, false);
            harness.Server.Send ("wl_keyboard", "modifiers", harness.Server.NextSerial (), 1u, 0u, 0u, 0u);   // Shift
            harness.Key (A, true);
            harness.Key (A, false);
            harness.Key (Enter, true);

            Assert.Equal ((0x61u, "a", Modifiers.None), (down[0].KeySym, down[0].Text, down[0].Modifiers));
            Assert.Equal ((0x41u, "A", Modifiers.Shift), (down[1].KeySym, down[1].Text, down[1].Modifiers));
            // Enter types a control character, which is not text.
            Assert.Equal ((0xff0du, (string?) null), (down[2].KeySym, down[2].Text));
            Assert.Equal (2, up.Count);
            Assert.Null (up[0].Text);
        }

        [Fact]
        public void A_dead_key_composes_with_the_next_one ()
        {
            Environment.SetEnvironmentVariable ("LC_ALL", "en_US.UTF-8");
            using var harness = new Harness ();
            var window = harness.Show ();
            var (down, _) = Record (window);
            harness.FocusKeyboard ("us", "intl");

            harness.Key (Apostrophe, true);
            harness.Key (Apostrophe, false);
            harness.Key (E, true);

            Assert.Null (down[0].Text);
            Assert.Equal ("é", down[1].Text);
        }

        [Fact]
        public void A_held_key_repeats_until_released ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            var (down, _) = Record (window);
            harness.FocusKeyboard ();
            harness.Server.Send ("wl_keyboard", "repeat_info", 100, 20);

            harness.Key (A, true);
            harness.PumpUntil (() => down.Count >= 4);
            harness.Key (A, false);
            var count = down.Count;
            Thread.Sleep (60);
            harness.Pump ();

            Assert.Equal (count, down.Count);
            Assert.False (down[0].IsRepeat);
            Assert.All (down.Skip (1), k => Assert.True (k.IsRepeat && k.Text == "a"));
        }

        [Fact]
        public void Modifier_keys_do_not_repeat ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            var (down, _) = Record (window);
            harness.FocusKeyboard ();
            harness.Server.Send ("wl_keyboard", "repeat_info", 100, 10);

            harness.Key (LeftShift, true);
            Thread.Sleep (60);
            harness.Pump ();

            Assert.Single (down);
        }

        [Fact]
        public void Losing_focus_stops_a_repeat ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            var (down, _) = Record (window);
            harness.FocusKeyboard ();
            // A delay long enough that a busy machine gets the leave in before the first repeat is due.
            harness.Server.Send ("wl_keyboard", "repeat_info", 100, 500);
            harness.Key (A, true);

            harness.Server.Send ("wl_keyboard", "leave", harness.Server.NextSerial (), harness.SurfaceId);
            harness.Pump ();
            Thread.Sleep (600);
            harness.Pump ();

            Assert.Single (down);
            Assert.False (window.HasFocus);
        }

        [Fact]
        public void The_pointer_is_routed_with_the_buttons_held ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            var moves = new List<PointerMove> ();
            var buttons = new List<PointerButtonInput> ();
            var left = 0;
            window.PointerMoved += moves.Add;
            window.PointerButton += buttons.Add;
            window.PointerLeft += () => left++;

            harness.PointerEnter (5, 6);
            harness.Server.Send ("wl_pointer", "button", harness.Server.NextSerial (), 0u, (uint) PointerButtonCode.Right, 1u);
            harness.Server.Send ("wl_pointer", "motion", 0u, 7.5, 8.0);
            harness.Server.Send ("wl_pointer", "leave", harness.Server.NextSerial (), harness.SurfaceId);
            harness.Pump ();

            Assert.Equal ((5.0, 6.0, PointerButtons.None), (moves[0].X, moves[0].Y, moves[0].Buttons));
            Assert.Equal ((7.5, 8.0, PointerButtons.Right), (moves[1].X, moves[1].Y, moves[1].Buttons));
            Assert.Equal ((PointerButtonCode.Right, true, 5.0), (buttons[0].Button, buttons[0].Pressed, buttons[0].X));
            Assert.Equal (1, left);
        }

        [Fact]
        public void Scrolling_counts_wheel_notches_or_distance ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            var scrolls = new List<ScrollInput> ();
            window.Scroll += scrolls.Add;
            harness.PointerEnter (1, 1);

            // A wheel: the distance comes too, but the notches are what count.
            harness.Server.Send ("wl_pointer", "axis", 0u, 0u, 15.0);
            harness.Server.Send ("wl_pointer", "axis_value120", 0u, 120);
            harness.Server.Send ("wl_pointer", "frame");
            // A touchpad: distance only.
            harness.Server.Send ("wl_pointer", "axis", 0u, 1u, -5.0);
            harness.Server.Send ("wl_pointer", "frame");
            harness.Pump ();

            Assert.Equal ((0.0, 1.0), (scrolls[0].DeltaX, scrolls[0].DeltaY));
            Assert.Equal ((-0.5, 0.0), (scrolls[1].DeltaX, scrolls[1].DeltaY));
        }

        [Fact]
        public void A_cursor_shape_is_requested_where_the_compositor_supports_it ()
        {
            using var harness = new Harness (new FakeServer ("wp_cursor_shape_manager_v1"));
            var window = harness.Show ();
            window.Cursor = CursorShape.Text;

            harness.PointerEnter (1, 1);
            window.Cursor = CursorShape.Hand;
            harness.Pump ();

            // wp_cursor_shape_device_v1.shape: text is 9, pointer is 4.
            Assert.Equal (new object[] { 9u, 4u }, harness.Server.Requests ("wp_cursor_shape_device_v1", "set_shape").Select (r => r.Args[1]));
        }

        [Fact]
        public void A_custom_cursor_gets_its_own_surface_and_a_hidden_one_none ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            harness.PointerEnter (1, 1);
            harness.Server.Clear ();

            window.CursorImage = new CursorImage (new byte[8 * 8 * 4], new (8, 8), new (2, 3));
            window.Cursor = CursorShape.Hidden;
            harness.Pump ();

            var set = harness.Server.Requests ("wl_pointer", "set_cursor");
            Assert.Equal ((2, 3), ((int) set[0].Args[2], (int) set[0].Args[3]));
            Assert.NotEqual (0u, set[0].Args[1]);
            Assert.Equal (0u, set[^1].Args[1]);
        }

        [Fact]
        public void The_application_can_shut_down_from_an_input_handler ()
        {
            var harness = new Harness ();
            var window = harness.Show ();
            window.PointerButton += _ => harness.System.Dispose ();
            harness.PointerEnter (1, 1);
            using var limit = new CancellationTokenSource (3000);

            harness.Server.Send ("wl_pointer", "button", harness.Server.NextSerial (), 0u, (uint) PointerButtonCode.Left, 1u);
            harness.System.Loop.Run (limit.Token);

            Assert.False (limit.IsCancellationRequested);
            Assert.True (window.IsDisposed);
            harness.Server.Dispose ();
        }

        [Fact]
        public void Touch_points_stay_with_the_window_they_started_on ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            var touches = new List<TouchInput> ();
            window.Touch += touches.Add;

            harness.Server.Send ("wl_touch", "down", harness.Server.NextSerial (), 0u, harness.SurfaceId, 4, 1.0, 2.0);
            harness.Server.Send ("wl_touch", "motion", 0u, 4, 3.0, 4.0);
            harness.Server.Send ("wl_touch", "up", harness.Server.NextSerial (), 0u, 4);
            harness.Server.Send ("wl_touch", "motion", 0u, 4, 9.0, 9.0);
            harness.Pump ();

            Assert.Equal (
                [new TouchInput (4, TouchPhase.Down, 1, 2), new TouchInput (4, TouchPhase.Move, 3, 4), new TouchInput (4, TouchPhase.Up, 3, 4)],
                touches);
        }
    }
}
