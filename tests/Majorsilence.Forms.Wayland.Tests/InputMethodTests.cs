using System.Drawing;
using Majorsilence.Wayland.Windowing;
using Majorsilence.Wayland.Windowing.Tests;
using Xunit;
using MF = Majorsilence.Forms;

namespace Majorsilence.Forms.Wayland.Tests
{
    public sealed class InputMethodTests : IDisposable
    {
        private readonly Harness _harness = new (new FakeServer ("zwp_text_input_manager_v3"));
        private readonly MF.TextBox _box = new () { Left = 20, Top = 60, Width = 200 };
        private readonly MF.TextBox _password = new () { Left = 20, Top = 110, Width = 200, PasswordChar = '*' };
        private readonly MF.Form _form;

        public InputMethodTests ()
        {
            _form = new MF.Form { Size = new Size (400, 300) };
            _form.Controls.Add (_box);
            _form.Controls.Add (_password);
            _harness.Show (_form);
            _harness.FocusKeyboard (_harness.Surface);
            _harness.Server.Send ("zwp_text_input_v3", "enter", _harness.Surface);
            _harness.Pump ();
        }

        public void Dispose () => _harness.Dispose ();

        private object[] LastCursor => _harness.Server.Requests ("zwp_text_input_v3", "set_cursor_rectangle")[^1].Args;

        private void Send (string name, params object[] args)
        {
            _harness.Server.Send ("zwp_text_input_v3", name, args);
            _harness.Server.Send ("zwp_text_input_v3", "done", 0u);
            _harness.Pump ();
        }

        [Fact]
        public void Composed_text_is_typed_into_the_focused_box_and_the_cursor_follows ()
        {
            _harness.Click (_box);
            var before = (int) LastCursor[0];

            // The caret is somewhere inside the box, in the window's coordinates (the title bar included).
            var (x, y) = Harness.Centre (_box);
            Assert.InRange (before, x - _box.Width / 2.0, x + _box.Width / 2.0);
            Assert.InRange ((int) LastCursor[1], y - _box.Height / 2.0, y + _box.Height / 2.0);

            Send ("commit_string", "日本語");

            Assert.Equal ("日本語", _box.Text);
            Assert.True ((int) LastCursor[0] > before + 10, "The cursor rectangle did not follow the caret.");
        }

        [Fact]
        public void A_password_box_is_declared_and_leaving_text_boxes_stops ()
        {
            _harness.Click (_password);
            Assert.Equal (8u, _harness.Server.Requests ("zwp_text_input_v3", "set_content_type")[^1].Args[1]);

            var button = new MF.Button { Left = 20, Top = 160 };
            _form.Controls.Add (button);
            _harness.Pump ();
            button.Focus ();
            _harness.Pump ();
            Assert.True (button.Focused);

            Assert.Equal ("disable", _harness.Server.Log.Last (r => r.Interface == "zwp_text_input_v3" && r.Name is "enable" or "disable").Name);
        }

        [Fact]
        public unsafe void Text_being_composed_is_drawn_at_the_caret ()
        {
            _harness.Click (_box);
            var window = ((WaylandWindowHost) _form.PresentationWindow.Backend).PresentedWindow!;
            var cursor = LastCursor;
            var point = new Point ((int) cursor[0] + 30, (int) cursor[1] + (int) cursor[3] - 1);   // on the underline
            var pixel = 0u;
            window.Render += frame => pixel = ((uint*) (frame.Pixels + point.Y * frame.Stride))[point.X];
            window.Invalidate ();
            _harness.Pump ();
            var plain = pixel;

            Send ("preedit_string", "composing", 0, 0);

            Assert.Equal (0xff000000u, pixel);
            Assert.NotEqual (plain, pixel);
            Assert.Equal ("", _box.Text);

            Send ("preedit_string", "", -1, -1);
            Assert.Equal (plain, pixel);
        }
    }

    // Separate: this one needs a different display.
    public sealed class ScaledInputMethodTests
    {
        [Fact]
        public void On_a_scaled_display_the_cursor_is_still_given_in_logical_units ()
        {
            using var scaled = new Harness (new FakeServer ("zwp_text_input_manager_v3") { OutputScale = 2 });
            var box = new MF.TextBox { Left = 120, Top = 150, Width = 200 };
            var form = new MF.Form { Size = new Size (400, 300) };
            form.Controls.Add (box);
            scaled.Show (form);
            scaled.FocusKeyboard (scaled.Surface);
            scaled.Server.Send ("zwp_text_input_v3", "enter", scaled.Surface);
            scaled.Pump ();

            scaled.Click (box);

            var cursor = scaled.Server.Requests ("zwp_text_input_v3", "set_cursor_rectangle")[^1].Args;
            var (x, y) = Harness.Centre (box);
            Assert.InRange ((int) cursor[0], x - box.Width / 2.0, x - box.Width / 2.0 + 12);
            Assert.InRange ((int) cursor[1], y - box.Height / 2.0 - 2, y);
        }
    }
}
