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
        private sealed class Monitors : IScreenModes
        {
            public static readonly DisplayMode Large = new (1920, 1080, 60), Small = new (1280, 720, 60);

            private volatile IReadOnlyList<MonitorState> _monitors =
                new[] { "eDP-1", "DP-1", "DP-2" }.Select (n => new MonitorState (n, [Large, Small], Large)).ToArray ();

            IReadOnlyList<MonitorState> IScreenModes.Monitors => _monitors;

            public DisplayMode this[string name] => _monitors.Single (m => m.Name == name).Mode;

            public bool Use (string monitor, DisplayMode mode)
            {
                if (!_monitors.Any (m => m.Name == monitor && m.Modes.Contains (mode)))
                    return false;

                _monitors = _monitors.Select (m => m.Name == monitor ? m with { Mode = mode } : m).ToArray ();
                return true;
            }
        }

        [Fact]
        public void AResolutionIsTriedAndGoesBackUnlessKept ()
        {
            using var host = new CompositorHost (1280, 800);
            var monitor = new Monitors ();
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
                Until (() => monitor["eDP-1"] == Monitors.Small && apply.Text == "Keep");
                // Nobody said they could see it.
                Until (() => monitor["eDP-1"] == Monitors.Large && !apply.Visible);
                Assert.Empty (saved);

                host.Do (compositor => compositor.TrialTime = TimeSpan.FromSeconds (30));
                Press ("mode.less").PerformClick ();
                apply.PerformClick ();
                Until (() => apply.Text == "Keep");
                apply.PerformClick ();
                Until (() => !apply.Visible);
                Assert.Equal (Monitors.Small, monitor["eDP-1"]);
                Assert.Equal ("eDP-1 1280x720@60", saved[^1].Preferences.Modes);

                // Another monitor has its own, and the first keeps what was chosen for it.
                Press ("monitor").PerformClick ();
                Assert.Equal ("DP-1", window.Devices["monitor"].Text);
                Assert.Equal ("1920×1080  60 Hz", window.Devices["mode"].Text);
                Press ("mode.less").PerformClick ();
                apply.PerformClick ();
                Until (() => apply.Text == "Keep");
                apply.PerformClick ();
                Until (() => !apply.Visible);
                Assert.Equal ((Monitors.Small, Monitors.Large), (monitor["DP-1"], monitor["DP-2"]));
                Assert.Equal ("eDP-1 1280x720@60, DP-1 1280x720@60", saved[^1].Preferences.Modes);
                Press ("scale.more").PerformClick ();
                Press ("scale.more").PerformClick ();
                Assert.Equal ("150%", window.Devices["scale"].Text);
                Assert.Equal ("DP-1 150", saved[^1].Preferences.Scales);
                Press ("monitor").PerformClick ();
                Assert.Equal ("100%", window.Devices["scale"].Text);

                // The next one by name is put first, and the rest stay as they were.
                Assert.Equal ("eDP-1", window.Devices["main-screen"].Text);
                Press ("main-screen").PerformClick ();
                Assert.Equal ("DP-1 eDP-1 DP-2", saved[^1].Preferences.Screens);

                var file = Path.GetTempFileName ();
                saved[^1].Save (file);
                Assert.Equal ("eDP-1 1280x720@60, DP-1 1280x720@60", Settings.Load (file).Preferences.Modes);
                Assert.Equal ("DP-1 150", Settings.Load (file).Preferences.Scales);
                Assert.Equal ("DP-1 eDP-1 DP-2", Settings.Load (file).Preferences.Screens);
                File.Delete (file);
            } finally {
                host.Do (_ => link.Dispose ());
            }
        }

        [Theory]
        [InlineData ("eDP-1 1280x720@60", "eDP-1 1280x720@60")]
        [InlineData ("eDP-1 huge, DP-1 1280x720@60,, x", "DP-1 1280x720@60")]
        [InlineData ("nonsense", null)]
        public void OnlyModesThatMakeSenseAreRead (string written, string? read)
        {
            var file = Path.GetTempFileName ();
            File.WriteAllLines (file, [$"screen.mode = {written}", "screen.scales = DP-1 9000, eDP-1 125", "screen.scale = 150"]);
            var chosen = Settings.Load (file).Preferences;
            File.Delete (file);
            Assert.Equal (read, chosen.Modes);
            // The one that makes no sense has what all the others have.
            Assert.Equal ((125, 150), (chosen.ScaleOf ("eDP-1"), chosen.ScaleOf ("DP-1")));
        }
    }
}
