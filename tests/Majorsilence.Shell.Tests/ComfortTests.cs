using System.Diagnostics;
using Majorsilence.Compositor;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Xunit;
using Color = System.Drawing.Color;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell.Tests
{
    public sealed class ComfortTests
    {
        private sealed class Modes : IPowerProfiles
        {
            public IReadOnlyList<string> Available => ["power-saver", "balanced"];

            public string Active { get; private set; } = "balanced";

            public void Use (string profile)
            {
                Active = profile;
                Changed?.Invoke ();
            }

            public event Action? Changed;
        }

        private sealed class Screen : IGamma
        {
            public int GammaSize => 16;

            public volatile bool Warm;

            public bool SetGamma (ReadOnlySpan<ushort> ramps) => Warm = true;

            public void ResetGamma () => Warm = false;
        }

        [Fact]
        public void PowerModeContrastNightLightAndTheOnScreenKeyboardDoAsChosen ()
        {
            using var host = new CompositorHost (1000, 700);
            PanelLink link = null!;
            var screen = new Screen ();
            host.Do (compositor => {
                compositor.Gamma = screen;
                compositor.Seat.HasTouch = true;
                link = new PanelLink (compositor);
            });
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();

            void Until (Func<bool> condition)
            {
                var clock = Stopwatch.StartNew ();
                while (!condition ()) {
                    Assert.True (clock.Elapsed < TimeSpan.FromSeconds (10), "Timed out.");
                    backend.DoEvents ();
                    Thread.Sleep (5);
                }
            }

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

            var saved = new List<Settings> ();
            var modes = new Modes ();
            try {
                using var desktop = new Desktop (Color.Black, null, () => [], _ => { }, windows: link, save: saved.Add, power: modes);
                desktop.Show ();
                Assert.Null (desktop.KeyboardToggle);

                // A window to type into.
                using var form = new Form { Text = "Notes", Size = new Size (400, 200) };
                var box = new TextBox ();
                box.SetBounds (20, 20, 300, 30);
                form.Controls.Add (box);
                form.Show ();
                box.Focus ();
                Until (() => host.Invoke (() => host.Compositor.Active is not null));

                desktop.OpenSettings ();
                var window = desktop.SettingsOpen!;
                window.ShowPage (SettingsPage.Computer);
                ((Button) window.Devices["night.1"]).PerformClick ();
                Until (() => screen.Warm);
                ((Button) window.Devices["night.0"]).PerformClick ();
                Until (() => !screen.Warm);
                ((Button) window.Devices["power.0"]).PerformClick ();
                Assert.Equal ("power-saver", modes.Active);
                ((Button) window.Devices["on-screen"]).PerformClick ();
                Assert.True (saved[^1].KeyboardButton);
                Picture ("computer-page");
                window.ShowPage (SettingsPage.General);
                ((Button) window.Devices["contrast"]).PerformClick ();
                Assert.True (Palette.Current.High);
                Picture ("contrast");
                window.Close ();
                Until (() => desktop.SettingsOpen is null);

                // Back to typing.
                form.Activate ();
                box.Focus ();
                Settle ();
                Assert.NotNull (desktop.KeyboardToggle);
                desktop.ToggleKeyboard ();
                var keys = desktop.Keyboard!;
                // The windows make room above it.
                Until (() => host.Invoke (() => host.Compositor.WorkArea.Height) == 700 - 36 - KeyBoard.Height_);
                Until (() => keys.KeyButtons[30].Text == "a");

                void Tap (uint code, bool finger = false)
                {
                    var button = keys.KeyButtons[code];
                    var at = button.PointToScreen (new System.Drawing.Point (button.Width / 2, button.Height / 2));
                    var from = keys.PointToScreen (System.Drawing.Point.Empty);
                    var (left, top) = ((1000 - keys.Width) / 2, 700 - keys.Height);
                    host.Do (compositor => {
                        if (finger) {
                            compositor.Seat.TouchDown (0, left + at.X - from.X, top + at.Y - from.Y);
                            compositor.Seat.TouchUp (0);
                            return;
                        }

                        compositor.Seat.PointerMoved (left + at.X - from.X, top + at.Y - from.Y);
                        compositor.Seat.PointerButton (0x110, true);
                        compositor.Seat.PointerButton (0x110, false);
                    });
                }

                Settle ();
                // Shift holds for the one key after it. Clicking the keyboard leaves the typing where it was.
                Tap (42);
                Until (() => keys.KeyButtons[30].Text == "A");
                Tap (30);
                Until (() => box.Text == "A");
                // A finger does as well, and leaves the typing where it was too.
                Tap (48, finger: true);
                Until (() => box.Text == "Ab");
                Picture ("on-screen-keyboard");
                Tap (0);
                Until (() => desktop.Keyboard is null);
                Assert.Empty (host.Failures);
            } finally {
                host.Do (_ => link.Dispose ());
                Palette.Current = new Palette (true, Accent.All[0]);
            }
        }

        [Fact]
        public void TheNightLightIsOnWhenItWasAskedFor ()
        {
            var noon = new DateTime (2026, 6, 1, 12, 0, 0);
            var settings = new Settings { NightLight = NightLight.Evenings, Warmth = 4 };
            Assert.Equal ((0, 4000, 4000, 0), (settings.Kelvin (noon), settings.Kelvin (noon.AddHours (8)),
                settings.Kelvin (noon.AddHours (-6)), settings.Kelvin (noon.AddHours (-5))));
            Assert.Equal (4000, (settings with { NightLight = NightLight.On }).Kelvin (noon));
            Assert.Equal (0, (settings with { NightLight = NightLight.Off }).Kelvin (noon.AddHours (10)));

            var file = Path.GetTempFileName ();
            try {
                (settings with { HighContrast = true, KeyboardButton = true }).Save (file);
                var kept = Settings.Load (file);
                Assert.Equal ((NightLight.Evenings, 4, true, true), (kept.NightLight, kept.Warmth, kept.HighContrast, kept.KeyboardButton));
            } finally {
                File.Delete (file);
            }
        }
    }
}
