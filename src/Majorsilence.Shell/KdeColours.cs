using System.ComponentModel;
using System.Diagnostics;

namespace Majorsilence.Shell
{
    /// <summary>
    /// Light and dark for KDE's programs, which have a colour scheme of their own and do not go by the system's.
    /// </summary>
    internal static class KdeColours
    {
        private const string Light = "BreezeLight", Dark = "BreezeDark";

        /// <summary>
        /// The scheme to change to, or null to leave it be: it is right already, or it is one the person has
        /// picked that is neither of KDE's own two.
        /// </summary>
        /// <param name="globals">The lines of <c>kdeglobals</c>.</param>
        /// <param name="scheme">What the system says: "default", "prefer-light" or "prefer-dark".</param>
        public static string? Wanted (IEnumerable<string> globals, string scheme)
        {
            var section = string.Empty;
            string? now = null;
            foreach (var line in globals) {
                if (line.StartsWith ('['))
                    section = line.Trim ();
                else if (section == "[General]" && line.Split ('=', 2) is ["ColorScheme", var name])
                    now = name.Trim ();
            }

            var wanted = scheme == "prefer-dark" ? Dark : Light;
            return now is null or Light or Dark && (now ?? Light) != wanted ? wanted : null;
        }

        /// <summary>Has KDE's programs, those running too, look as the system does.</summary>
        public static void Follow (string scheme)
        {
            var home = Environment.GetEnvironmentVariable ("XDG_CONFIG_HOME") is { Length: > 0 } set
                ? set : Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".config");
            var path = Path.Combine (home, "kdeglobals");
            try {
                if (Wanted (File.Exists (path) ? File.ReadAllLines (path) : [], scheme) is not { } wanted)
                    return;

                var start = new ProcessStartInfo ("plasma-apply-colorscheme", [wanted]);
                // It shows nothing, but will not start without a display to show it on.
                start.Environment["QT_QPA_PLATFORM"] = "offscreen";
                Process.Start (start)?.Dispose ();
            } catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException) {
                Console.Error.WriteLine ($"KDE's colours were left as they are: {ex.Message}");
            }
        }
    }
}
