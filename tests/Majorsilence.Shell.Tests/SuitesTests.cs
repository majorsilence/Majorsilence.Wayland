using Majorsilence.Compositor.Tests;
using Majorsilence.Forms;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class SuitesTests : IDisposable
    {
        private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory ("wl-suites");

        public void Dispose () => _folder.Delete (recursive: true);

        private Suites Installed (params string[] ids)
        {
            foreach (var id in ids)
                File.WriteAllText (Path.Combine (_folder.FullName, id + ".desktop"),
                    $"[Desktop Entry]\nType=Application\nName={id}\nExec=run {id}\nNoDisplay=true\nOnlyShowIn=Other;\nNotShowIn=Majorsilence;\n");
            return new Suites ([_folder.FullName], "en");
        }

        [Fact]
        public void OneProgramOfADesktopsIsNotTheDesktop ()
        {
            var suites = Installed ("org.kde.dolphin", "xfce-settings-manager");

            Assert.Equal (["xfce"], suites.Installed.Select (s => s.Id));
        }

        [Fact]
        public void TheOneWhoseFileManagerIsUsedIsUsedUntilAnotherIsChosen ()
        {
            var suites = Installed ("systemsettings", "org.gnome.Settings", "matecc");

            Assert.Equal ("kde", suites.Use (null, null)!.Id);
            Assert.Equal ("gnome", suites.Use (null, "org.gnome.Nautilus.desktop")!.Id);
            Assert.Equal ("mate", suites.Use ("mate", "org.gnome.Nautilus.desktop")!.Id);
            // Chosen once and taken off since.
            Assert.Equal ("gnome", suites.Use ("lxqt", "org.gnome.Nautilus.desktop")!.Id);
            Assert.Null (new Suites ([], "en").Use ("kde", null));
        }

        [Fact]
        public void WhatADesktopLacksComesFromElsewhere ()
        {
            var suites = Installed ("matecc", "mate-user-admin", "org.gnome.Settings", "gnome-users-panel", "gnome-sound-panel", "pavucontrol", "gnome-datetime-panel");
            var mate = suites.Use ("mate", null);

            Assert.Equal ("mate-user-admin", suites.Find (Tool.Users, mate)!.Name);
            Assert.Equal ("pavucontrol", suites.Find (Tool.Sound, mate)!.Name);
            Assert.Equal ("gnome-datetime-panel", suites.Find (Tool.Time, mate)!.Name);
            Assert.Null (suites.Find (Tool.Firewall, mate));
        }

        [Fact]
        public void ProgramsAreToldOfTheMenuAndTheLookThereAre ()
        {
            var kde = Suites.All[0];
            string[] files = ["/etc/xdg/menus/gnome-applications.menu", "/etc/xdg/menus/plasma-applications.menu",
                "/usr/lib/qt6/plugins/platformthemes/KDEPlasmaPlatformTheme6.so"];

            Assert.Equal ([("XDG_MENU_PREFIX", "plasma-"), ("QT_QPA_PLATFORMTHEME", "kde")], Suites.Variables (kde, _ => null, files.Contains));
            // No menu of its own: any will do. Without the plugin there is no look to ask for.
            Assert.Equal ([("XDG_MENU_PREFIX", "gnome-")], Suites.Variables (kde, _ => null, files[..1].Contains));
            Assert.Empty (Suites.Variables (kde, _ => "mine", files.Contains));
            Assert.Empty (Suites.Variables (kde, _ => null, ((string[]) ["/etc/xdg/menus/applications.menu"]).Contains));
        }

        [Fact]
        public void FootIsPreferredAndThenTheDesktopsOwnTerminal ()
        {
            Assert.Equal ("foot", Terminals.Find (Suites.All[0], _ => true));
            Assert.Equal ("konsole", Terminals.Find (Suites.All[0], p => p != "foot"));
            Assert.Equal ("xterm", Terminals.Find (null, p => p == "xterm"));
            Assert.Equal ("foot", Terminals.Find (null, _ => false));
        }

        [Fact]
        public void PlasmasWidgetsAreOfferedWhereTheyCanBeShown ()
        {
            static bool Exists (string path) => path.EndsWith ("/org.kde.plasma.timer.so", StringComparison.Ordinal);

            Assert.Equal ("plasmawindowed org.kde.plasma.timer", string.Join (' ', Assert.Single (PlasmaWidgets.Find (_ => true, Exists)).Command));
            Assert.Empty (PlasmaWidgets.Find (_ => false, Exists));
        }

        [Theory]
        [InlineData ("", "prefer-dark", "BreezeDark")]
        [InlineData ("", "prefer-light", null)]
        [InlineData ("[General]\nColorScheme=BreezeDark", "prefer-dark", null)]
        [InlineData ("[General]\nColorScheme=BreezeDark", "default", "BreezeLight")]
        [InlineData ("[General]\nColorScheme=Oxygen", "prefer-dark", null)]
        [InlineData ("[Other]\nColorScheme=Oxygen", "prefer-dark", "BreezeDark")]
        public void KdesOwnColoursFollowButNotOnesThePersonPicked (string globals, string scheme, string? expected)
            => Assert.Equal (expected, KdeColours.Wanted (globals.Split ('\n'), scheme));

        [Fact]
        public void SettingsOpensTheToolsOfTheDesktopChosen ()
        {
            var suites = Installed ("systemsettings", "kcm_users", "org.gnome.Settings", "gnome-users-panel");
            using var host = new CompositorHost (1280, 800);
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();
            var (saved, opened) = (new List<Settings> (), new List<string> ());
            using var window = new SettingsWindow (new Settings (), saved.Add, null, suites: suites, open: e => opened.Add (e.Name));
            window.Show ();
            window.ShowPage (SettingsPage.Apps);

            Assert.Equal ("KDE Plasma", window.Devices["tools"].Text);
            if (Environment.GetEnvironmentVariable ("PANEL_PICTURES") is { } folder) {
                for (var i = 0; i < 60; i++) {
                    backend.DoEvents ();
                    Thread.Sleep (10);
                }

                host.Do (compositor => {
                    using var picture = File.Create (Path.Combine (folder, "tools.png"));
                    compositor.Picture.Encode (picture, SkiaSharp.SKEncodedImageFormat.Png, 100);
                });
            }

            ((Button) window.Devices["tool.Users"]).PerformClick ();
            ((Button) window.Devices["tools.more"]).PerformClick ();
            Assert.Equal ("GNOME", window.Devices["tools"].Text);
            Assert.Equal ("gnome", saved[^1].Suite);
            ((Button) window.Devices["tool.Users"]).PerformClick ();
            Assert.Equal (["kcm_users", "gnome-users-panel"], opened);
            Assert.False (window.Devices.ContainsKey ("tool.Printers"));
        }
    }
}
