using System.Drawing;
using Majorsilence.Forms.Backends;
using Majorsilence.Wayland.Windowing.Tests;
using Xunit;
using MF = Majorsilence.Forms;

namespace Majorsilence.Forms.Wayland.Tests
{
    public class BackendTests
    {
        private static MF.Form Form (params MF.Control[] controls)
        {
            var form = new MF.Form { Text = "Wayland test", Size = new Size (400, 300) };
            foreach (var control in controls)
                form.Controls.Add (control);
            return form;
        }

        [Fact]
        public void A_form_becomes_a_titled_borderless_toplevel_of_its_size ()
        {
            using var harness = new Harness (new FakeServer ("zxdg_decoration_manager_v1") { DecorationMode = 1 });

            harness.Show (Form ());

            Assert.Equal ("Wayland test", harness.Server.Requests ("xdg_toplevel", "set_title")[^1].Args[0]);
            Assert.Equal (new object[] { 0, 0, 400, 300 }, harness.Server.Requests ("xdg_surface", "set_window_geometry")[^1].Args);
            // Forms draws its own title bar, so the compositor is asked not to.
            Assert.Equal (1u, harness.Server.Requests ("zxdg_toplevel_decoration_v1", "set_mode")[^1].Args[0]);
            Assert.NotEmpty (harness.Server.Requests ("wl_surface", "attach"));
        }

        [Fact]
        public void Clicking_a_button_raises_click ()
        {
            using var harness = new Harness ();
            var button = new MF.Button { Text = "OK", Left = 40, Top = 50, Width = 100, Height = 30 };
            var clicks = 0;
            button.Click += (_, _) => clicks++;
            harness.Show (Form (button));

            harness.Click (button);

            Assert.Equal (1, clicks);
        }

        [Fact]
        public void On_a_scaled_output_the_pointer_still_hits_the_control ()
        {
            using var harness = new Harness (new FakeServer { OutputScale = 2 });
            var button = new MF.Button { Left = 250, Top = 200, Width = 60, Height = 30 };
            var clicks = 0;
            button.Click += (_, _) => clicks++;
            harness.Show (Form (button));

            harness.Click (button);

            Assert.Equal (1, clicks);
        }

        [Fact]
        public void Typing_reaches_a_text_box ()
        {
            using var harness = new Harness ();
            var box = new MF.TextBox { Left = 20, Top = 20, Width = 200 };
            harness.Show (Form (box));
            harness.FocusKeyboard (harness.Surface);
            harness.Click (box);

            harness.Type (35);   // h
            harness.Type (23);   // i
            harness.Type (14);   // Backspace
            harness.Server.Send ("wl_keyboard", "modifiers", harness.Server.NextSerial (), 1u, 0u, 0u, 0u);   // Shift
            harness.Type (2);    // 1, which Shift makes an exclamation mark

            Assert.Equal ("h!", box.Text);
        }

        [Fact]
        public void Copy_and_paste_go_through_the_system_clipboard ()
        {
            using var harness = new Harness (new FakeServer ("wl_data_device_manager"));
            var box = new MF.TextBox { Left = 20, Top = 20, Width = 200 };
            harness.Show (Form (box));
            harness.FocusKeyboard (harness.Surface);
            harness.Click (box);
            harness.Server.OfferData["text/plain;charset=utf-8"] = "pasted"u8.ToArray ();
            harness.Server.OfferSelection ("text/plain;charset=utf-8");
            harness.Pump ();
            harness.Server.Send ("wl_keyboard", "modifiers", harness.Server.NextSerial (), 4u, 0u, 0u, 0u);   // Control

            harness.Type (47);   // V
            Assert.Equal ("pasted", box.Text);

            harness.Type (30);   // A
            harness.Type (46);   // C

            var source = (uint) Assert.Single (harness.Server.Requests ("wl_data_device", "set_selection")).Args[0];
            Assert.NotEqual (0u, source);
            Assert.Equal ("pasted", MF.Clipboard.GetText ());
        }

        [Fact]
        public void A_dialog_is_modal_to_the_window_over_which_it_is_shown ()
        {
            using var harness = new Harness (new FakeServer ("xdg_wm_dialog_v1"));
            var owner = harness.Show (Form ());
            Assert.Empty (harness.Server.Requests ("xdg_dialog_v1", "set_modal"));
            using var dialog = Form ();

            var shown = dialog.ShowDialogAsync (owner);
            harness.Pump ();

            Assert.Single (harness.Server.Requests ("xdg_dialog_v1", "set_modal"));
            Assert.Single (harness.Server.Requests ("xdg_toplevel", "set_parent"));
            dialog.Close ();
            harness.Pump ();
            Assert.True (shown.IsCompleted);
        }

        [Fact]
        public void A_forms_icon_becomes_the_windows ()
        {
            using var harness = new Harness (new FakeServer ("xdg_toplevel_icon_manager_v1"));
            using var picture = new SkiaSharp.SKBitmap (128, 64);
            picture.Erase (SkiaSharp.SKColors.Red);
            using var png = picture.Encode (SkiaSharp.SKEncodedImageFormat.Png, 100);
            var form = harness.Show (Form ());

            form.PresentationWindow.Backend.SetIcon (png.ToArray ());
            harness.Pump ();

            // Square buffers, of the small size and the picture's own.
            var widths = harness.Server.Requests ("wl_shm_pool", "create_buffer").Select (r => ((int) r.Args[2], (int) r.Args[3])).ToList ();
            Assert.Contains ((48, 48), widths);
            Assert.Contains ((128, 128), widths);
            Assert.Single (harness.Server.Requests ("xdg_toplevel_icon_manager_v1", "set_icon"));
        }

        [Fact]
        public void Files_dragged_in_from_outside_reach_the_control_under_the_pointer ()
        {
            using var harness = new Harness (new FakeServer ("wl_data_device_manager"));
            var target = new MF.Panel { Left = 100, Top = 80, Width = 150, Height = 100, AllowDrop = true };
            var events = new List<string> ();
            string[]? files = null;
            var effect = MF.DragDropEffects.None;
            target.DragEnter += (_, e) => {
                events.Add ("enter");
                e.Effect = e.Data!.GetDataPresent (MF.DataFormats.FileDrop.Name) ? MF.DragDropEffects.Copy : MF.DragDropEffects.None;
            };
            target.DragLeave += (_, _) => events.Add ("leave");
            target.DragDrop += (_, e) => {
                events.Add ("drop");
                files = (string[]?) e.Data!.GetData (MF.DataFormats.FileDrop.Name);
                effect = e.Effect;
            };
            var form = harness.Show (Form (target));
            harness.Server.OfferData["text/uri-list"] = "file:///etc/hostname\r\n"u8.ToArray ();
            var (x, y) = Harness.Centre (target);

            var offer = harness.Server.OfferDrag (3, "text/uri-list");
            // Enters beside the panel, then moves onto it.
            harness.Server.Send ("wl_data_device", "enter", harness.Server.NextSerial (), harness.Surface, 5.0, 5.0, offer);
            harness.Pump ();
            Assert.Empty (events);
            harness.Server.Send ("wl_data_device", "motion", 0u, x, y);
            harness.Pump ();
            Assert.Equal (new object[] { 1u, 1u }, harness.Server.Requests ("wl_data_offer", "set_actions")[^1].Args);
            harness.Server.Send ("wl_data_device", "drop");
            harness.Pump ();

            Assert.Equal (new[] { "enter", "drop" }, events);
            Assert.Equal (new[] { "/etc/hostname" }, files);
            Assert.Equal (MF.DragDropEffects.Copy, effect);
            Assert.Single (harness.Server.Requests ("wl_data_offer", "finish"));
            Assert.Single (harness.Server.Requests ("wl_data_offer", "receive"));
        }

        [Fact]
        public void Key_events_use_windows_virtual_keys ()
        {
            using var harness = new Harness ();
            var form = Form ();
            form.KeyPreview = true;
            var keys = new List<MF.Keys> ();
            form.KeyDown += (_, e) => keys.Add (e.KeyData);
            harness.Show (form);
            harness.FocusKeyboard (harness.Surface);

            harness.Server.Send ("wl_keyboard", "modifiers", harness.Server.NextSerial (), 5u, 0u, 0u, 0u);   // Shift and Control
            harness.Type (2);    // 1
            harness.Type (63);   // F5

            Assert.Contains (MF.Keys.D1 | MF.Keys.Control | MF.Keys.Shift, keys);
            Assert.Contains (MF.Keys.F5 | MF.Keys.Control | MF.Keys.Shift, keys);
        }

        [Fact]
        public void The_close_button_of_the_compositor_closes_the_form_unless_cancelled ()
        {
            using var harness = new Harness ();
            var form = Form ();
            var cancel = true;
            var closed = 0;
            form.FormClosing += (_, e) => e.Cancel = cancel;
            form.FormClosed += (_, _) => closed++;
            harness.Show (form);

            harness.Server.Send ("xdg_toplevel", "close");
            harness.Pump ();
            Assert.Equal (0, closed);
            Assert.Empty (harness.Server.Requests ("xdg_toplevel", "destroy"));

            cancel = false;
            harness.Server.Send ("xdg_toplevel", "close");
            harness.Pump ();

            Assert.Equal (1, closed);
            Assert.Single (harness.Server.Requests ("xdg_toplevel", "destroy"));
        }

        [Fact]
        public void A_size_from_the_compositor_relays_out_the_form ()
        {
            using var harness = new Harness ();
            var panel = new MF.Panel { Dock = MF.DockStyle.Fill };
            var form = harness.Show (Form (panel));
            var before = panel.Width;

            harness.Server.Send ("xdg_toplevel", "configure", 700, 500, Array.Empty<byte> ());
            harness.Server.Send ("xdg_surface", "configure", harness.Server.NextSerial ());
            harness.Pump ();

            Assert.Equal (new Size (700, 500), form.Size);
            Assert.Equal (before + 300, panel.Width);
        }

        [Theory]
        [InlineData (1)]
        [InlineData (2)]
        public void A_popup_is_placed_where_the_form_asks_and_takes_the_grab (int scale)
        {
            using var harness = new Harness (new FakeServer { OutputScale = scale });
            var button = new MF.Button { Left = 30, Top = 60, Width = 100, Height = 30 };
            var form = harness.Show (Form (button));
            harness.Click (button);
            var popup = new MF.PopupWindow (form) { Size = new Size (120, 80) };

            popup.Show (button, 0, button.Height);
            harness.Pump ();

            var (x, y) = Harness.Centre (button);
            Assert.Equal (new object[] { (int) x - 50, (int) y + 15, 1, 1 }, harness.Server.Requests ("xdg_positioner", "set_anchor_rect")[^1].Args);
            Assert.Equal (new object[] { 120, 80 }, harness.Server.Requests ("xdg_positioner", "set_size")[^1].Args);
            Assert.Single (harness.Server.Requests ("xdg_popup", "grab"));

            harness.Server.Send ("xdg_popup", "popup_done");
            harness.Pump ();

            Assert.False (popup.Visible);
        }

        [Fact]
        public void Opening_a_menu_creates_a_popup_and_clicking_an_item_runs_it ()
        {
            using var harness = new Harness ();
            var menu = new MF.MenuStrip ();
            var file = new MF.ToolStripMenuItem ("File");
            var open = new MF.ToolStripMenuItem ("Open");
            var chosen = 0;
            open.Click += (_, _) => chosen++;
            file.DropDownItems.Add (open);
            menu.Items.Add (file);
            var form = harness.Show (Form (menu));
            var main = harness.Surface;

            file.ShowDropDown ();
            harness.Pump ();

            Assert.Single (harness.Server.Requests ("xdg_surface", "get_popup"));
            var surface = harness.Surface;
            Assert.NotEqual (main, surface);

            // The first item, near the top of the drop-down.
            harness.PointerEnter (surface, 20, 12);
            harness.Press ();
            harness.Release ();

            Assert.Equal (1, chosen);
            Assert.Single (harness.Server.Requests ("xdg_popup", "destroy"));
        }

        [Fact]
        public void A_modal_dialog_is_parented_and_blocks_until_closed ()
        {
            using var harness = new Harness ();
            var owner = harness.Show (Form ());
            var ownerToplevel = harness.Server.Object ("xdg_toplevel");
            var dialog = new MF.Form { Size = new Size (200, 100) };
            dialog.Shown += (_, _) => {
                var timer = new MF.Timer { Interval = 20 };
                timer.Tick += (_, _) => {
                    timer.Stop ();
                    dialog.DialogResult = MF.DialogResult.OK;
                };
                timer.Start ();
            };

            var result = dialog.ShowDialog (owner);
            harness.Pump ();

            Assert.Equal (MF.DialogResult.OK, result);
            Assert.Equal (ownerToplevel, harness.Server.Requests ("xdg_toplevel", "set_parent")[^1].Args[0]);
        }

        [Fact]
        public void Posted_work_runs_on_the_ui_thread ()
        {
            using var harness = new Harness ();
            var ui = Environment.CurrentManagedThreadId;
            var ran = new List<int> ();
            var poster = new Thread (() => harness.Backend.Post (() => ran.Add (Environment.CurrentManagedThreadId)));
            poster.Start ();
            poster.Join ();

            harness.Pump ();

            Assert.Equal (ui, Assert.Single (ran));
        }

        [Fact]
        public void Cursors_follow_the_control_under_the_pointer ()
        {
            using var harness = new Harness (new FakeServer ("wp_cursor_shape_manager_v1"));
            var box = new MF.TextBox { Left = 20, Top = 20, Width = 200 };
            harness.Show (Form (box));

            var (x, y) = Harness.Centre (box);
            harness.PointerEnter (harness.Surface, x, y);
            // Forms applies the cursor a control asked for on the move after the one that reached it.
            harness.Server.Send ("wl_pointer", "motion", 0u, x + 1, y);
            harness.Pump ();

            // wp_cursor_shape_device_v1.shape.text
            Assert.Equal (9u, harness.Server.Requests ("wp_cursor_shape_device_v1", "set_shape")[^1].Args[1]);
        }

        [Fact]
        public void Screens_are_reported_in_device_pixels ()
        {
            using var harness = new Harness (new FakeServer { OutputScale = 2 });

            var screen = Assert.Single (harness.Backend.GetScreens ());

            Assert.Equal (("FAKE-1", new Rectangle (0, 0, 1920, 1080), true), (screen.DeviceName, screen.Bounds, screen.IsPrimary));
        }

        [Fact]
        public void A_compositor_move_releases_the_button_the_form_saw_pressed ()
        {
            using var harness = new Harness ();
            var form = harness.Show (Form ());
            // The caption Forms draws: a press and drag there hands the window to the compositor.
            harness.PointerEnter (harness.Surface, 150, 15);
            harness.Press ();
            harness.Server.Send ("wl_pointer", "motion", 0u, 170.0, 25.0);
            harness.Pump ();
            Assert.Single (harness.Server.Requests ("xdg_toplevel", "move"));

            harness.Server.Send ("wl_pointer", "leave", harness.Server.NextSerial (), harness.Surface);
            harness.Pump ();

            Assert.Equal (MF.MouseButtons.None, MF.Control.MouseButtons);
        }

        [Theory]
        [InlineData (true)]
        [InlineData (false)]
        public void A_double_click_on_the_caption_maximizes_a_form_that_can_be (bool can)
        {
            using var harness = new Harness ();
            var form = Form ();
            form.MaximizeBox = can;
            harness.Show (form);
            // Before the pointer has one too, for its picture.
            var surface = harness.Surface;

            for (var i = 0; i < 2; i++) {
                harness.PointerEnter (surface, 150, 15);
                harness.Press ();
                harness.Pump ();
                // The compositor has the pointer while the window is held.
                harness.Server.Send ("wl_pointer", "leave", harness.Server.NextSerial (), surface);
                harness.Server.Send ("wl_pointer", "frame");
                harness.Pump ();
            }

            Assert.Equal (can ? 1 : 0, harness.Server.Requests ("xdg_toplevel", "set_maximized").Count);
            Assert.Equal (can ? 1 : 2, harness.Server.Requests ("xdg_toplevel", "move").Count);
        }
    }
}
