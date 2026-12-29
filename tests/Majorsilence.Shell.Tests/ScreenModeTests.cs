using System.Diagnostics;
using Majorsilence.Compositor;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class ScreenModeTests
    {
        private sealed class Monitor : IScreenModes
        {
            public static readonly DisplayMode Large = new (1920, 1080, 60), Small = new (1280, 720, 60);

            private volatile object _mode = Large;

            public string Name => "eDP-1";

            public IReadOnlyList<string> Screens => ["eDP-1", "DP-1", "DP-2"];

            public IReadOnlyList<DisplayMode> Modes => [Large, Small];

            public DisplayMode Mode => (DisplayMode) _mode;

            public bool Use (DisplayMode mode)
            {
                if (!Modes.Contains (mode))
                    return false;

                _mode = mode;
                return true;
            }
        }

        [Fact]
        public void AResolutionIsTriedAndGoesBackUnlessKept ()
        {
            using var host = new CompositorHost (1280, 800);
            var monitor = new Monitor ();
            host.Do (compositor => compositor.ScreenModes = monitor);
            PanelLink link = null!;
            host.Do (compositor => link = new PanelLink (compositor));
            try {
                using var backend = new WaylandPlatformBackend (host.ConnectWindows);
                Platform.Backend = backend;
                backend.Initialize ();

                var saved = new List<Settings> ();
                using var window = new SettingsWindow (new Settings (), saved.Add, null,
                    new Preferences { Scale = 100 }, monitor: link);
                window.Show ();
                window.ShowPage (SettingsPage.Computer);
                Button Press (string key) => (Button) window.Devices[key];
                var apply = Press ("mode.apply");
                void Until (Func<bool> condition)
                {
                    var clock = Stopwatch.StartNew ();
                    while (!condition ()) {
                        Assert.True (clock.Elapsed < TimeSpan.FromSeconds (10), "Timed out.");
                        backend.DoEvents ();
                        Thread.Sleep (5);
                    }
                }

                Assert.Equal ("1920×1080  60 Hz", window.Devices["mode"].Text);
                Assert.False (apply.Visible);
                host.Do (compositor => compositor.TrialTime = TimeSpan.FromMilliseconds (300));
                Press ("mode.less").PerformClick ();
                apply.PerformClick ();
                Until (() => monitor.Mode == Monitor.Small && apply.Text == "Keep");
                // Nobody said they could see it.
                Until (() => monitor.Mode == Monitor.Large && !apply.Visible);
                Assert.Empty (saved);

                host.Do (compositor => compositor.TrialTime = TimeSpan.FromSeconds (30));
                Press ("mode.less").PerformClick ();
                apply.PerformClick ();
                Until (() => apply.Text == "Keep");
                apply.PerformClick ();
                Until (() => !apply.Visible);
                Assert.Equal (Monitor.Small, monitor.Mode);
                Assert.Equal ("eDP-1 1280x720@60", saved[^1].Preferences.Mode);

                // The next one by name is put first, and the rest stay as they were.
                Assert.Equal ("eDP-1", window.Devices["main-screen"].Text);
                Press ("main-screen").PerformClick ();
                Assert.Equal ("DP-1 eDP-1 DP-2", saved[^1].Preferences.Screens);

                var file = Path.GetTempFileName ();
                saved[^1].Save (file);
                Assert.Equal ("eDP-1 1280x720@60", Settings.Load (file).Preferences.Mode);
                Assert.Equal ("DP-1 eDP-1 DP-2", Settings.Load (file).Preferences.Screens);
                File.Delete (file);
            } finally {
                host.Do (_ => link.Dispose ());
            }
        }
    }
}
