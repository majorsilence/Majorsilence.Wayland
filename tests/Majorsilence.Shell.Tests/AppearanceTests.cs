using System.Diagnostics;
using Majorsilence.Compositor;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class AppearanceTests
    {
        private sealed class System_ : ISystemAppearance
        {
            private string? _scheme = "default";

            public List<string> Accents { get; } = [];

            public string? ColorScheme {
                get => _scheme;
                set {
                    if (_scheme == value)
                        return;
                    _scheme = value;
                    Changed?.Invoke ();
                }
            }

            public void SetAccent (string name) => Accents.Add (name);

            public bool HighContrast { get; private set; }

            public void SetHighContrast (bool on) => HighContrast = on;

            public event Action? Changed;
        }

        [Fact]
        public void LightDarkAndTheAccentAreDrawnKeptAndToldToTheSystem ()
        {
            using var host = new CompositorHost (1000, 800);
            PanelLink link = null!;
            host.Do (compositor => link = new PanelLink (compositor));
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();

            var saved = new List<Settings> ();
            var system = new System_ ();
            var file = Path.GetTempFileName ();
            try {
                using var desktop = new Desktop (null, null, () => [], _ => { }, windows: link, save: saved.Add, appearance: system);
                desktop.Show ();
                // Nothing chosen: dark, and nothing said to the system.
                Assert.True (Palette.Current.Dark);
                Assert.Equal ("default", system.ColorScheme);

                void Settle ()
                {
                    for (var i = 0; i < 60; i++) {
                        backend.DoEvents ();
                        Thread.Sleep (10);
                    }
                }

                void Picture (string name)
                {
                    if (Environment.GetEnvironmentVariable ("PANEL_PICTURES") is not { } folder)
                        return;

                    Settle ();
                    host.Do (compositor => {
                        using var picture = File.Create (Path.Combine (folder, name + ".png"));
                        compositor.Picture.Encode (picture, SkiaSharp.SKEncodedImageFormat.Png, 100);
                    });
                }

                desktop.OpenSettings ();
                var window = desktop.SettingsOpen!;
                Settle ();
                Picture ("dark");

                window.Modes[Appearance.Light].PerformClick ();
                window.Accents["orange"].PerformClick ();
                Settle ();
                Assert.Equal ((false, "orange"), (Palette.Current.Dark, Palette.Current.Accent.Name));
                Assert.Equal ("prefer-light", system.ColorScheme);
                Assert.Equal (["orange"], system.Accents);
                Picture ("light");

                saved[^1].Save (file);
                var kept = Settings.Load (file);
                Assert.Equal ((Appearance.Light, "orange", "default"), (kept.Appearance, kept.Accent, kept.SystemScheme));

                // Following the system gives it back what it had, and then goes where it goes.
                window.Modes[Appearance.System].PerformClick ();
                Assert.Equal ("default", system.ColorScheme);
                Assert.Null (saved[^1].SystemScheme);
                system.ColorScheme = "prefer-dark";
                var clock = Stopwatch.StartNew ();
                while (!Palette.Current.Dark) {
                    Assert.True (clock.Elapsed < TimeSpan.FromSeconds (10), "Timed out.");
                    backend.DoEvents ();
                    Thread.Sleep (5);
                }

                Assert.Empty (host.Failures);
            } finally {
                File.Delete (file);
                host.Do (_ => link.Dispose ());
                Palette.Current = new Palette (true, Accent.All[0]);
            }
        }
    }
}
