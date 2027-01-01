using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class SettingsTests : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory ("wl-settings");

        public void Dispose () => _directory.Delete (recursive: true);

        [Fact]
        public void WhatIsChosenForTheComputerIsKeptAndTheRestLeftAlone ()
        {
            var directory = Directory.CreateTempSubdirectory ("wl-preferences");
            try {
                var path = Path.Combine (directory.FullName, "settings");
                new Settings ().Save (path);
                Assert.Equal (new Preferences (), Settings.Load (path).Preferences);
                Assert.DoesNotContain ("screen.", File.ReadAllText (path));

                var chosen = new Preferences { Layout = "us,de", Tap = false, Speed = -4, Scale = 125, LockAfter = 0, SuspendOnBattery = 15, SuspendPluggedIn = 0 };
                new Settings { Preferences = chosen }.Save (path);
                Assert.Equal (chosen, Settings.Load (path).Preferences);

                var machine = new Preferences { Layout = "gb", Tap = true, Speed = 0, Scale = 100, BlankAfter = 5, LockAfter = 10 };
                Assert.Equal (chosen with { BlankAfter = 5 }, chosen.Over (machine) with { NaturalScroll = null });

                File.WriteAllText (path, "screen.scale = 900\npointer.speed = -90\n");
                Assert.Equal (new Preferences { Scale = 200, Speed = -10 }, Settings.Load (path).Preferences);
            } finally {
                directory.Delete (recursive: true);
            }
        }

        [Fact]
        public void WhatIsChosenIsReadBack ()
        {
            var path = Path.Combine (_directory.FullName, "majorsilence", "settings");
            Assert.Equal (new Chord (Chord.Super, 30), Settings.Load (path).Keys[Shortcut.Launcher]);

            var chosen = new Settings { Position = PanelPosition.Left, Size = 48, Opacity = 70, Floating = true, Calendar = "xdg-open https://a.example/?a=b" }
                .Bind (Shortcut.Lock, Chord.Parse ("Ctrl+Alt+L"))
                .Bind (Shortcut.Minimize, null);
            chosen.Save (path);
            var read = Settings.Load (path);

            Assert.Equal (chosen with { Keys = read.Keys }, read);
            Assert.Equal ("Ctrl+Alt+L", read.Keys[Shortcut.Lock].ToString ());
            Assert.False (read.Keys.ContainsKey (Shortcut.Minimize));
        }

        [Fact]
        public void KeysGivenToOneShortcutAreTakenFromAnother ()
        {
            var settings = new Settings ().Bind (Shortcut.Lock, Chord.Parse ("super+a"));

            Assert.False (settings.Keys.ContainsKey (Shortcut.Launcher));
            Assert.Equal ("Super+A", settings.Keys[Shortcut.Lock].ToString ());
        }

        [Fact]
        public void HowWindowsAreTiledIsKeptAndIsOffUntilChosen ()
        {
            var path = Path.Combine (_directory.FullName, "settings");
            new Settings ().Save (path);
            Assert.DoesNotContain ("tiling", File.ReadAllText (path).Replace ("shortcut.tile", string.Empty));
            Assert.False (Settings.Load (path).Tiling.On);

            var chosen = new Tiling { On = true, Layout = TileLayout.Grid, Main = 65, Gap = 0 };
            new Settings { Tiling = chosen }.Save (path);
            Assert.Equal (chosen, Settings.Load (path).Tiling);

            File.WriteAllText (path, "tiling.main = 99\ntiling.gap = 500\ntiling.layout = 7\n");
            Assert.Equal (new Tiling { Main = Tiling.LargestMain, Gap = Tiling.LargestGap }, Settings.Load (path).Tiling);
        }

        [Fact]
        public void ANewShortcutDoesNotTakeKeysThePersonHasGivenToAnother ()
        {
            var path = Path.Combine (_directory.FullName, "settings");
            File.WriteAllText (path, "shortcut.terminal = Super+T\n");

            var keys = Settings.Load (path).Keys;

            Assert.Equal ("Super+T", keys[Shortcut.Terminal].ToString ());
            Assert.False (keys.ContainsKey (Shortcut.Tile));
            Assert.Equal ("Super+Shift+T", keys[Shortcut.Float].ToString ());
        }

        [Fact]
        public void WhatMakesNoSenseIsPassedOver ()
        {
            var path = Path.Combine (_directory.FullName, "settings");
            File.WriteAllLines (path, ["panel.position = 9", "panel.size = 4000", "panel.opacity = none", "shortcut.lock = L", "shortcut.close = Hyper+Q", "junk"]);

            var read = Settings.Load (path);

            Assert.Equal (PanelPosition.Top, read.Position);
            Assert.Equal (Settings.LargestPanel, read.Size);
            Assert.Equal (100, read.Opacity);
            // A plain letter is for typing, not a shortcut.
            Assert.Equal ("Super+L", read.Keys[Shortcut.Lock].ToString ());
            Assert.Equal ("Super+Q", read.Keys[Shortcut.Close].ToString ());
        }
    }
}
