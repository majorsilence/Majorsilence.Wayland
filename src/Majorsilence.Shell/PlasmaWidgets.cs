namespace Majorsilence.Shell
{
    /// <summary>
    /// Plasma's widgets, which its <c>plasmawindowed</c> shows in windows of their own, on any desktop. The
    /// applets of the other desktops run only inside those desktops' panels.
    /// </summary>
    internal static class PlasmaWidgets
    {
        private const string Program = "plasmawindowed";

        // Those that are of use by themselves: not the clocks, pagers and launchers a panel is made of.
        private static readonly (string Id, string Name)[] Known = [
            ("org.kde.plasma.battery", "Battery"),
            ("org.kde.plasma.bluetooth", "Bluetooth"),
            ("org.kde.plasma.calendar", "Calendar"),
            ("org.kde.plasma.mediacontroller", "Media player"),
            ("org.kde.plasma.networkmanagement", "Networks"),
            ("org.kde.plasma.notes", "Sticky note"),
            ("org.kde.plasma.printmanager", "Printers"),
            ("org.kde.plasma.systemmonitor.cpu", "Processor use"),
            ("org.kde.plasma.systemmonitor.memory", "Memory use"),
            ("org.kde.plasma.systemmonitor.net", "Network speed"),
            ("org.kde.plasma.timer", "Timer"),
            ("org.kde.plasma.vault", "Vaults"),
            ("org.kde.plasma.volume", "Audio volume"),
            ("org.kde.plasma_applet_dict", "Dictionary")
        ];

        /// <summary>Those installed, as applications to start.</summary>
        /// <param name="installed">Whether there is such a program.</param>
        /// <param name="exists">Whether there is such a file or folder.</param>
        public static IEnumerable<DesktopEntry> Find (Func<string, bool> installed, Func<string, bool> exists)
            => !installed (Program) ? [] : Known
                .Where (w => exists ($"/usr/share/plasma/plasmoids/{w.Id}") || Suites.QtFolders.Any (f => exists ($"{f}/plasma/applets/{w.Id}.so")))
                .Select (w => new DesktopEntry ($"{w.Name} (widget)", [Program, w.Id], false, "Plasma widget"));
    }
}
