using Xunit;

namespace Majorsilence.Wayland.Windowing.Tests
{
    public sealed class DesktopTests
    {
        private static Harness Create () => new (new FakeServer ("xdg_activation_v1", "xdg_wm_dialog_v1", "xdg_toplevel_icon_manager_v1"));

        [Fact]
        public void ActivationUsesTheUsersLastInput ()
        {
            using var harness = Create ();
            harness.Show ();
            var first = harness.SurfaceId;
            harness.FocusKeyboard ();
            harness.Key (30, true);
            var second = harness.Show ();
            var target = harness.SurfaceId;
            harness.Server.Clear ();

            second.Activate ();
            harness.Pump ();

            var serial = Assert.Single (harness.Server.Requests ("xdg_activation_token_v1", "set_serial"));
            Assert.Equal (harness.Server.Object ("wl_seat"), (uint) serial.Args[1]);
            Assert.NotEqual (0u, (uint) serial.Args[0]);
            Assert.Equal (first, (uint) Assert.Single (harness.Server.Requests ("xdg_activation_token_v1", "set_surface")).Args[0]);
            Assert.Equal (new object[] { "granted-token", target }, Assert.Single (harness.Server.Requests ("xdg_activation_v1", "activate")).Args);
            Assert.Single (harness.Server.Requests ("xdg_activation_token_v1", "destroy"));
        }

        [Fact]
        public void AWindowHiddenBeforeTheTokenArrivesIsNotActivated ()
        {
            using var harness = Create ();
            var window = harness.Show ();

            window.Activate ();
            window.Hide ();
            harness.Pump ();

            Assert.Empty (harness.Server.Requests ("xdg_activation_v1", "activate"));
        }

        [Fact]
        public void TheLaunchersTokenIsSpentOnTheFirstWindow ()
        {
            using var harness = Create ();
            harness.System.StartupActivationToken = "from-launcher";

            harness.Show ();
            var first = harness.SurfaceId;
            harness.Show ();

            Assert.Equal (new object[] { "from-launcher", first }, Assert.Single (harness.Server.Requests ("xdg_activation_v1", "activate")).Args);
        }

        [Fact]
        public void AModalWindowSaysSo ()
        {
            using var harness = Create ();
            var window = harness.System.CreateToplevel ();
            window.Modal = true;

            window.Show ();
            harness.Pump ();
            Assert.Single (harness.Server.Requests ("xdg_dialog_v1", "set_modal"));

            window.Modal = false;
            harness.Pump ();
            Assert.Single (harness.Server.Requests ("xdg_dialog_v1", "unset_modal"));

            window.Hide ();
            harness.Pump ();
            Assert.Single (harness.Server.Requests ("xdg_dialog_v1", "destroy"));
        }

        [Fact]
        public void AnIconIsSentAsSquareBuffersThatOutliveTheIconObject ()
        {
            using var harness = Create ();
            var window = harness.Show ();
            harness.Server.Clear ();

            window.Icon = [new IconImage (new byte[16 * 16 * 4], 16), new IconImage (new byte[32 * 32 * 4], 32)];
            harness.Pump ();

            var log = harness.Server.Log;
            Assert.Equal (2, harness.Server.Requests ("xdg_toplevel_icon_v1", "add_buffer").Count);
            var set = Assert.Single (harness.Server.Requests ("xdg_toplevel_icon_manager_v1", "set_icon"));
            Assert.NotEqual (0u, (uint) set.Args[1]);
            var destroyed = log.FindIndex (r => r.Interface == "xdg_toplevel_icon_v1" && r.Name == "destroy");
            var buffers = log.Select ((r, i) => (r, i)).Where (e => e.r.Interface == "wl_buffer" && e.r.Name == "destroy").ToList ();
            Assert.True (destroyed >= 0);
            Assert.All (buffers.TakeLast (2), e => Assert.True (e.i > destroyed));
            // Applied by a commit.
            Assert.Contains (log.Skip (destroyed), r => r.Interface == "wl_surface" && r.Name == "commit");

            window.Icon = [];
            harness.Pump ();
            Assert.Equal (0u, (uint) harness.Server.Requests ("xdg_toplevel_icon_manager_v1", "set_icon").Last ().Args[1]);
        }

        [Fact]
        public void WithoutTheseProtocolsTheyDoNothing ()
        {
            using var harness = new Harness ();
            var window = harness.System.CreateToplevel ();
            window.Modal = true;
            window.Icon = [new IconImage (new byte[4], 1)];
            window.Show ();
            window.Activate ();
            harness.Pump ();

            Assert.True (window.IsConfigured);
        }
    }
}
