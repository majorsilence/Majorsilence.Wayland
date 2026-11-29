using System.Drawing;
using Majorsilence.Wayland.Windowing.Input;
using Xunit;

namespace Majorsilence.Wayland.Windowing.Tests
{
    public class WindowTests
    {
        private static List<Frame> Record (Window window)
        {
            var frames = new List<Frame> ();
            window.Render += frames.Add;
            return frames;
        }

        [Fact]
        public void A_shown_window_is_drawn_after_it_is_configured ()
        {
            using var harness = new Harness ();
            var window = harness.System.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Title = "Title";
            var frames = Record (window);

            window.Show ();
            Assert.Empty (frames);
            harness.Pump ();

            var frame = Assert.Single (frames);
            Assert.Equal ((640, 480, 640 * 4, 1.0), (frame.Width, frame.Height, frame.Stride, frame.Scale));
            Assert.Equal ("Title", harness.Server.Requests ("xdg_toplevel", "set_title").Single ().Args[0]);
            var names = harness.Server.Log.Where (r => r.Interface is "wl_surface" or "xdg_surface").Select (r => r.Name).ToList ();
            // The first commit has no buffer; the buffer follows the configure and its acknowledgement.
            Assert.True (names.IndexOf ("commit") < names.IndexOf ("ack_configure"));
            Assert.True (names.IndexOf ("ack_configure") < names.IndexOf ("attach"));
        }

        [Fact]
        public void Released_buffers_are_reused ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            var frames = Record (window);

            for (var i = 0; i < 10; i++) {
                window.Invalidate ();
                harness.Pump ();
            }

            Assert.Equal (10, frames.Count);
            Assert.InRange (harness.Server.Requests ("wl_shm_pool", "create_buffer").Count, 1, 2);
        }

        [Fact]
        public void Without_releases_drawing_stops_at_the_pool_limit_and_resumes_after_one ()
        {
            using var harness = new Harness (new FakeServer { AutoRelease = false });
            var window = harness.System.CreateToplevel ();
            var frames = Record (window);
            window.Show ();
            harness.Pump ();

            for (var i = 0; i < 10; i++) {
                window.Invalidate ();
                harness.Pump ();
            }

            Assert.Equal (BufferPool.MaxBuffers, frames.Count);

            var first = (uint) harness.Server.Requests ("wl_shm_pool", "create_buffer")[0].Args[0];
            harness.Server.SendTo (first, "release");
            harness.Pump ();

            Assert.Equal (BufferPool.MaxBuffers + 1, frames.Count);
        }

        [Fact]
        public void Frames_wait_for_the_compositor_unless_presented_now ()
        {
            using var harness = new Harness (new FakeServer { AutoFrame = false });
            var window = harness.System.CreateToplevel ();
            var frames = Record (window);
            window.Show ();
            harness.Pump ();
            Assert.Single (frames);

            window.Invalidate ();
            harness.Pump ();
            Assert.Single (frames);

            window.PresentNow ();
            Assert.Equal (2, frames.Count);

            window.Invalidate ();
            harness.Server.Send ("wl_callback", "done", 0u);
            harness.Pump ();
            Assert.Equal (3, frames.Count);
        }

        [Fact]
        public void An_output_scale_makes_a_larger_buffer ()
        {
            using var harness = new Harness (new FakeServer { OutputScale = 2 });
            var window = harness.System.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            var frames = Record (window);

            window.Show ();
            harness.Pump ();

            Assert.Equal ((1280, 960, 2.0), (frames[0].Width, frames[0].Height, frames[0].Scale));
            Assert.Equal (2, harness.Server.Requests ("wl_surface", "set_buffer_scale").Last ().Args[0]);
            Assert.Equal (new Size (1920 / 2, 1080 / 2), Assert.Single (harness.System.Outputs).Bounds.Size);
        }

        [Fact]
        public void A_fractional_scale_draws_at_that_scale_and_sets_the_logical_size ()
        {
            using var harness = new Harness (new FakeServer ("wp_viewporter", "wp_fractional_scale_manager_v1"));
            var window = harness.Show ();
            var frames = Record (window);
            var scales = new List<double> ();
            window.ScaleChanged += scales.Add;

            harness.Server.Send ("wp_fractional_scale_v1", "preferred_scale", 180u);
            harness.Pump ();

            Assert.Equal (1.5, Assert.Single (scales));
            Assert.Equal ((960, 720, 1.5), (frames[^1].Width, frames[^1].Height, frames[^1].Scale));
            Assert.Equal (new object[] { 640, 480 }, harness.Server.Requests ("wp_viewport", "set_destination").Last ().Args);
        }

        [Fact]
        public void The_compositor_can_choose_the_size_and_states_and_restoring_returns_the_old_size ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            var sizes = new List<Size> ();
            window.Resized += sizes.Add;
            var maximized = BitConverter.GetBytes (1u).Concat (BitConverter.GetBytes (4u)).ToArray ();

            harness.Server.Send ("xdg_toplevel", "configure", 1000, 700, maximized);
            harness.Server.Send ("xdg_surface", "configure", harness.Server.NextSerial ());
            harness.Pump ();

            Assert.Equal (new Size (1000, 700), window.Size);
            Assert.Equal (ToplevelStates.Maximized | ToplevelStates.Activated, window.States);

            harness.Server.Send ("xdg_toplevel", "configure", 0, 0, Array.Empty<byte> ());
            harness.Server.Send ("xdg_surface", "configure", harness.Server.NextSerial ());
            harness.Pump ();

            Assert.Equal (new Size (640, 480), window.Size);
            Assert.Equal ([new Size (1000, 700), new Size (640, 480)], sizes);
        }

        [Fact]
        public void Our_own_decorations_surround_the_content ()
        {
            using var harness = new Harness ();
            var window = harness.System.CreateToplevel ();
            var frames = Record (window);
            window.Show ();
            harness.Pump ();

            Assert.True (window.HasClientDecorations);
            Assert.Equal ((640, 480), (frames[0].Width, frames[0].Height));
            Assert.Equal (new object[] { 0, 0, 650, 515 }, harness.Server.Requests ("xdg_surface", "set_window_geometry")[^1].Args);

            // Pointer positions are relative to the content, not the frame.
            var moves = new List<PointerMove> ();
            window.PointerMoved += moves.Add;
            harness.PointerEnter (15, 40);
            Assert.Equal ((10.0, 10.0), (moves[^1].X, moves[^1].Y));
        }

        [Fact]
        public void Pressing_the_title_bar_moves_and_the_close_button_asks_to_close ()
        {
            using var harness = new Harness ();
            var window = harness.System.CreateToplevel ();
            window.Show ();
            harness.Pump ();
            var closes = 0;
            var clicks = 0;
            window.CloseRequested += () => closes++;
            window.PointerButton += _ => clicks++;

            harness.PointerEnter (100, 15);
            var serial = harness.Click ();

            Assert.Equal (serial, harness.Server.Requests ("xdg_toplevel", "move").Single ().Args[1]);
            Assert.Equal (0, closes);

            harness.Server.Send ("wl_pointer", "motion", 0u, 650 - 20.0, 15.0);
            harness.Click ();

            Assert.Equal (1, closes);
            Assert.Equal (0, clicks);
        }

        [Fact]
        public void A_resize_edge_starts_an_interactive_resize ()
        {
            using var harness = new Harness ();
            harness.System.CreateToplevel ().Show ();
            harness.Pump ();

            harness.PointerEnter (648, 513);
            harness.Click ();

            Assert.Equal ((uint) ResizeEdge.BottomRight, harness.Server.Requests ("xdg_toplevel", "resize").Single ().Args[2]);
        }

        [Fact]
        public void Server_side_decorations_replace_ours ()
        {
            using var harness = new Harness (new FakeServer ("zxdg_decoration_manager_v1"));

            var window = harness.Show (DecorationMode.Automatic);

            Assert.False (window.HasClientDecorations);
            Assert.Equal (new object[] { 0, 0, 640, 480 }, harness.Server.Requests ("xdg_surface", "set_window_geometry")[^1].Args);
        }

        [Fact]
        public void A_hidden_window_can_be_shown_again ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            var frames = Record (window);

            window.Hide ();
            harness.Pump ();
            Assert.False (window.IsConfigured);
            window.Show ();
            harness.Pump ();

            Assert.Single (frames);
        }

        [Fact]
        public void A_popup_is_positioned_relative_to_its_parents_content_and_grabs_with_the_press ()
        {
            using var harness = new Harness ();
            var window = harness.System.CreateToplevel ();
            window.Show ();
            harness.Pump ();
            harness.PointerEnter (100, 100);
            var serial = harness.Click ();

            var popup = harness.System.CreatePopup (window);
            popup.Size = new Size (150, 90);
            popup.Grabs = true;
            popup.Placement = new PopupPlacement { AnchorRectangle = new Rectangle (30, 40, 50, 20) };
            var frames = Record (popup);
            popup.Show ();
            harness.Pump ();

            Assert.Equal (new object[] { 150, 90 }, harness.Server.Requests ("xdg_positioner", "set_size").Single ().Args);
            // Offset by our own border and title bar.
            Assert.Equal (new object[] { 35, 70, 50, 20 }, harness.Server.Requests ("xdg_positioner", "set_anchor_rect").Single ().Args);
            Assert.Equal (6u, harness.Server.Requests ("xdg_positioner", "set_anchor").Single ().Args[0]);
            Assert.Equal (8u, harness.Server.Requests ("xdg_positioner", "set_gravity").Single ().Args[0]);
            Assert.Equal (serial, harness.Server.Requests ("xdg_popup", "grab").Single ().Args[1]);
            Assert.Equal (new Point (10 - 5, 20 - 30), popup.Position);
            Assert.Equal ((150, 90), (frames[^1].Width, frames[^1].Height));
        }

        [Fact]
        public void A_dismissed_popup_is_hidden ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            var popup = harness.System.CreatePopup (window);
            var dismissed = 0;
            popup.Dismissed += () => dismissed++;
            popup.Show ();
            harness.Pump ();

            harness.Server.Send ("xdg_popup", "popup_done");
            harness.Pump ();

            Assert.Equal (1, dismissed);
            Assert.False (popup.IsVisible);
            Assert.Empty (window.Popups);
        }

        [Fact]
        public void Hiding_a_window_destroys_its_popups_first_newest_first ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            var menu = harness.System.CreatePopup (window);
            menu.Show ();
            harness.Pump ();
            var submenu = harness.System.CreatePopup (menu);
            submenu.Show ();
            harness.Pump ();
            var popups = harness.Server.Requests ("xdg_surface", "get_popup").Select (r => (uint) r.Args[0]).ToList ();

            window.Hide ();
            harness.Pump ();

            var destroyed = harness.Server.Log.Where (r => r.Name == "destroy" && r.Interface is "xdg_popup" or "xdg_toplevel").ToList ();
            Assert.Equal (["xdg_popup", "xdg_popup", "xdg_toplevel"], destroyed.Select (r => r.Interface));
            Assert.Equal ([popups[1], popups[0]], destroyed.Take (2).Select (r => r.Id));
            Assert.False (submenu.IsVisible);
        }

        [Fact]
        public void A_popup_of_a_hidden_window_is_refused_and_stays_hidden ()
        {
            using var harness = new Harness ();
            var popup = harness.System.CreatePopup (harness.System.CreateToplevel ());

            Assert.Throws<InvalidOperationException> (popup.Show);

            Assert.False (popup.IsVisible);
        }

        private static Popup Grabbing (Harness harness, Window parent)
        {
            var popup = harness.System.CreatePopup (parent);
            popup.Grabs = true;
            popup.Show ();
            harness.Pump ();
            return popup;
        }

        [Fact]
        public void A_second_grabbing_popup_displaces_the_first ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            harness.PointerEnter (1, 1);
            harness.Click ();
            var first = Grabbing (harness, window);
            var submenu = Grabbing (harness, first);
            var displaced = new List<Popup> ();
            first.Displaced += () => displaced.Add (first);
            submenu.Displaced += () => displaced.Add (submenu);
            harness.Server.Clear ();

            var second = Grabbing (harness, window);

            Assert.Equal ([submenu, first], displaced);
            Assert.False (first.IsVisible);
            Assert.True (second.IsVisible);
            // The old chain is destroyed before the new popup asks for the grab.
            var log = harness.Server.Log.Where (r => r.Interface == "xdg_popup").Select (r => r.Name).ToList ();
            Assert.Equal (["destroy", "destroy", "grab"], log);
        }

        [Fact]
        public void A_popup_of_a_popup_without_a_grab_does_not_grab ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            harness.PointerEnter (1, 1);
            harness.Click ();
            var tooltip = harness.System.CreatePopup (window);
            tooltip.Show ();
            harness.Pump ();

            Grabbing (harness, tooltip);

            Assert.Empty (harness.Server.Requests ("xdg_popup", "grab"));
        }

        [Fact]
        public void A_size_set_while_maximized_applies_on_restore ()
        {
            using var harness = new Harness ();
            var window = harness.Show ();
            harness.Server.Send ("xdg_toplevel", "configure", 1000, 700, BitConverter.GetBytes (1u));
            harness.Server.Send ("xdg_surface", "configure", harness.Server.NextSerial ());
            harness.Pump ();

            window.Size = new Size (300, 200);
            Assert.Equal (new Size (1000, 700), window.Size);

            harness.Server.Send ("xdg_toplevel", "configure", 0, 0, Array.Empty<byte> ());
            harness.Server.Send ("xdg_surface", "configure", harness.Server.NextSerial ());
            harness.Pump ();

            Assert.Equal (new Size (300, 200), window.Size);
        }

        [Fact]
        public void A_removed_output_is_forgotten ()
        {
            using var harness = new Harness ();

            harness.Server.Send ("wl_registry", "global_remove", 5u);
            harness.Pump ();

            Assert.Empty (harness.System.Outputs);
        }
    }
}
