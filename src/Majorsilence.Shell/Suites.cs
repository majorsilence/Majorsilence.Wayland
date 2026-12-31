namespace Majorsilence.Shell
{
    /// <summary>What a full desktop has a program for and this one leaves to it.</summary>
    internal enum Tool
    {
        Settings, Network, Wifi, Bluetooth, Sound, Printers, Users, Accounts, Time, Region, Firewall, Disks, Software, Monitor, About, Calendar
    }

    /// <summary>Another desktop whose programs may be installed.</summary>
    /// <param name="Id">How it is kept in the settings.</param>
    /// <param name="Desktops">What desktop files call it, in OnlyShowIn and NotShowIn.</param>
    /// <param name="Files">What its file manager's desktop file begins with.</param>
    /// <param name="Menu">What its applications menu begins with, in <c>/etc/xdg/menus</c>.</param>
    /// <param name="Terminals">Its terminals' programs, the one to prefer first.</param>
    /// <param name="Tools">The desktop files of its tools; of several, the first that is installed.</param>
    internal sealed record Suite (string Id, string Name, IReadOnlyList<string> Desktops, string Files, string Menu,
        IReadOnlyList<string> Terminals, IReadOnlyDictionary<Tool, string[]> Tools);

    /// <summary>
    /// The desktops whose programs are installed here, and which of them to use. A minimal desktop has no
    /// settings for printers or accounts, and need not where KDE, GNOME or another has brought theirs.
    /// </summary>
    /// <param name="folders">Where the desktop files are.</param>
    internal sealed class Suites (IReadOnlyList<string> folders, string language)
    {
        public static IReadOnlyList<Suite> All { get; } = [
            new ("kde", "KDE Plasma", ["KDE"], "org.kde.dolphin", "plasma-", ["konsole"], new Dictionary<Tool, string[]> {
                [Tool.Settings] = ["systemsettings", "kdesystemsettings"],
                [Tool.Network] = ["kcm_networkmanagement"],
                [Tool.Wifi] = ["kcm_networkmanagement"],
                [Tool.Bluetooth] = ["kcm_bluetooth"],
                [Tool.Sound] = ["kcm_pulseaudio"],
                [Tool.Printers] = ["kcm_printer_manager"],
                [Tool.Users] = ["kcm_users"],
                [Tool.Accounts] = ["kcm_kaccounts"],
                [Tool.Time] = ["kcm_clock"],
                [Tool.Region] = ["kcm_regionandlang"],
                [Tool.Firewall] = ["kcm_firewall"],
                [Tool.Disks] = ["org.kde.partitionmanager"],
                [Tool.Software] = ["org.kde.discover"],
                [Tool.Monitor] = ["org.kde.plasma-systemmonitor", "org.kde.ksysguard"],
                [Tool.About] = ["org.kde.kinfocenter", "kcm_about-distro"],
                [Tool.Calendar] = ["org.kde.merkuro.calendar", "org.kde.korganizer"]
            }),
            new ("gnome", "GNOME", ["GNOME"], "org.gnome.Nautilus", "gnome-", ["ptyxis", "kgx", "gnome-terminal"], new Dictionary<Tool, string[]> {
                [Tool.Settings] = ["org.gnome.Settings", "gnome-control-center"],
                [Tool.Network] = ["gnome-network-panel"],
                [Tool.Wifi] = ["gnome-wifi-panel"],
                [Tool.Bluetooth] = ["gnome-bluetooth-panel"],
                [Tool.Sound] = ["gnome-sound-panel"],
                [Tool.Printers] = ["gnome-printers-panel"],
                [Tool.Users] = ["gnome-users-panel", "gnome-user-accounts-panel"],
                [Tool.Accounts] = ["gnome-online-accounts-panel"],
                [Tool.Time] = ["gnome-datetime-panel"],
                [Tool.Region] = ["gnome-region-panel"],
                [Tool.Disks] = ["org.gnome.DiskUtility"],
                [Tool.Software] = ["org.gnome.Software"],
                [Tool.Monitor] = ["org.gnome.SystemMonitor", "gnome-system-monitor"],
                [Tool.About] = ["gnome-about-panel", "gnome-info-overview-panel"],
                [Tool.Calendar] = ["org.gnome.Calendar"]
            }),
            new ("xfce", "Xfce", ["XFCE"], "thunar", "xfce-", ["xfce4-terminal"], new Dictionary<Tool, string[]> {
                [Tool.Settings] = ["xfce-settings-manager"],
                [Tool.Monitor] = ["xfce4-taskmanager"],
                [Tool.Calendar] = ["org.xfce.orage"]
            }),
            new ("mate", "MATE", ["MATE"], "caja", "mate-", ["mate-terminal"], new Dictionary<Tool, string[]> {
                [Tool.Settings] = ["matecc"],
                [Tool.Users] = ["mate-user-admin"],
                [Tool.Time] = ["mate-time-admin"],
                [Tool.Monitor] = ["mate-system-monitor"]
            }),
            new ("cinnamon", "Cinnamon", ["X-Cinnamon"], "nemo", "cinnamon-", ["gnome-terminal"], new Dictionary<Tool, string[]> {
                [Tool.Settings] = ["cinnamon-settings"],
                [Tool.Network] = ["cinnamon-network-panel"],
                [Tool.Wifi] = ["cinnamon-network-panel"],
                [Tool.Sound] = ["cinnamon-settings-sound"],
                [Tool.Users] = ["cinnamon-settings-users"],
                [Tool.Time] = ["cinnamon-settings-calendar"],
                [Tool.About] = ["cinnamon-settings-info"]
            }),
            new ("lxqt", "LXQt", ["LXQt"], "pcmanfm-qt", "lxqt-", ["qterminal"], new Dictionary<Tool, string[]> {
                [Tool.Settings] = ["lxqt-config"],
                [Tool.Sound] = ["pavucontrol-qt"],
                [Tool.Users] = ["lxqt-admin-user"],
                [Tool.Time] = ["lxqt-admin-time"],
                [Tool.Region] = ["lxqt-config-locale"],
                [Tool.Monitor] = ["qps"]
            }),
            new ("budgie", "Budgie", ["Budgie"], "nemo", "budgie-", ["gnome-terminal", "tilix"], new Dictionary<Tool, string[]> {
                [Tool.Settings] = ["org.buddiesofbudgie.ControlCenter", "budgie-control-center"],
                [Tool.Network] = ["budgie-network-panel"],
                [Tool.Wifi] = ["budgie-wifi-panel"],
                [Tool.Sound] = ["budgie-sound-panel"],
                [Tool.Printers] = ["budgie-printers-panel"],
                [Tool.Users] = ["budgie-user-accounts-panel"],
                [Tool.Time] = ["budgie-datetime-panel"],
                [Tool.Region] = ["budgie-region-panel"],
                [Tool.About] = ["budgie-info-overview-panel"]
            }),
            new ("cosmic", "COSMIC", ["COSMIC"], "com.system76.CosmicFiles", "cosmic-", ["cosmic-term"], new Dictionary<Tool, string[]> {
                [Tool.Settings] = ["com.system76.CosmicSettings"],
                [Tool.Software] = ["com.system76.CosmicStore"]
            }),
            new ("pantheon", "Pantheon", ["Pantheon"], "io.elementary.files", "pantheon-", ["io.elementary.terminal"], new Dictionary<Tool, string[]> {
                [Tool.Settings] = ["io.elementary.settings", "io.elementary.switchboard"],
                [Tool.Software] = ["io.elementary.appcenter"],
                [Tool.Monitor] = ["io.elementary.monitor"],
                [Tool.Calendar] = ["io.elementary.calendar"]
            })
        ];

        // Those that belong to no desktop, and do for the ones that have none of their own.
        private static readonly Dictionary<Tool, string[]> Common = new () {
            [Tool.Network] = ["nm-connection-editor"],
            [Tool.Wifi] = ["nm-connection-editor"],
            [Tool.Bluetooth] = ["blueman-manager"],
            [Tool.Sound] = ["org.pulseaudio.pavucontrol", "pavucontrol", "pavucontrol-qt"],
            [Tool.Printers] = ["system-config-printer"],
            [Tool.Disks] = ["gparted"],
            [Tool.Firewall] = ["gufw", "firewall-config"]
        };

        public static Suites Mine ()
            => new (DesktopEntry.Folders ().ToArray (), Environment.GetEnvironmentVariable ("LC_MESSAGES") ?? Environment.GetEnvironmentVariable ("LANG") ?? string.Empty);

        /// <summary>Those with their settings here. One program of a desktop's, brought by itself, is not the desktop.</summary>
        public IReadOnlyList<Suite> Installed { get; } = All.Where (s => s.Tools[Tool.Settings].Any (id => Has (folders, id))).ToArray ();

        /// <summary>
        /// The one to use: that chosen, else the one whose file manager opens folders, else the first there is.
        /// </summary>
        /// <param name="chosen">The <see cref="Suite.Id"/> in the settings.</param>
        /// <param name="fileManager">The desktop file that opens folders.</param>
        public Suite? Use (string? chosen, string? fileManager)
            => Installed.FirstOrDefault (s => s.Id == chosen)
                ?? Installed.FirstOrDefault (s => fileManager?.StartsWith (s.Files, StringComparison.OrdinalIgnoreCase) == true)
                ?? (Installed.Count > 0 ? Installed[0] : null);

        /// <summary>
        /// What to open for something: the suite's own, else one that belongs to no desktop, else another's.
        /// </summary>
        public DesktopEntry? Find (Tool tool, Suite? suite)
        {
            var ids = (suite?.Tools.GetValueOrDefault (tool) ?? [])
                .Concat (Common.GetValueOrDefault (tool) ?? [])
                .Concat (Installed.Where (s => s != suite).SelectMany (s => s.Tools.GetValueOrDefault (tool) ?? []));
            foreach (var id in ids) {
                try {
                    if (DesktopEntry.Find (folders, id + ".desktop", language) is { } entry)
                        return entry;
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    // The next, then.
                }
            }

            return null;
        }

        /// <summary>What programs started from here should be told, so that the suite's are at home.</summary>
        /// <param name="set">What is set already, which is left alone.</param>
        /// <param name="exists">Whether there is such a file.</param>
        public static IEnumerable<(string Name, string Value)> Variables (Suite? suite, Func<string, string?> set, Func<string, bool> exists)
        {
            // KDE's programs list what can open a file from a menu, and look for it by the name of the desktop they
            // are on. Ours has none, but any desktop's will do.
            if (string.IsNullOrEmpty (set ("XDG_MENU_PREFIX"))) {
                var folders = (set ("XDG_CONFIG_DIRS") is { Length: > 0 } given ? given : "/etc/xdg").Split (':', StringSplitOptions.RemoveEmptyEntries);
                bool There (string prefix) => folders.Any (f => exists ($"{f}/menus/{prefix}applications.menu"));
                if (!There (string.Empty) && (suite is null ? All : All.Prepend (suite)).FirstOrDefault (s => There (s.Menu)) is { } menu)
                    yield return ("XDG_MENU_PREFIX", menu.Menu);
            }

            // Its colours, icons and file chooser, in its own programs.
            if (string.IsNullOrEmpty (set ("QT_QPA_PLATFORMTHEME")) && suite?.Id switch {
                "kde" => ("kde", "platformthemes/KDEPlasmaPlatformTheme6.so"),
                "lxqt" => ("lxqt", "platformthemes/libqtlxqt.so"),
                _ => default
            } is ({ } theme, { } plugin) && QtFolders.Any (f => exists ($"{f}/{plugin}")))
                yield return ("QT_QPA_PLATFORMTHEME", theme);
        }

        /// <summary>Where distributions keep Qt's plugins.</summary>
        public static IReadOnlyList<string> QtFolders { get; } = [
            "/usr/lib/x86_64-linux-gnu/qt6/plugins", "/usr/lib/aarch64-linux-gnu/qt6/plugins", "/usr/lib64/qt6/plugins", "/usr/lib/qt6/plugins"
        ];

        private static bool Has (IReadOnlyList<string> folders, string id) => folders.Any (f => File.Exists (Path.Combine (f, id + ".desktop")));
    }
}
