namespace Majorsilence.Shell
{
    /// <summary>The person's calendar application: what their system opens <c>text/calendar</c> with.</summary>
    internal static class Calendar
    {
        private const string Type = "text/calendar";

        /// <summary>
        /// The desktop file named as the default for calendars, as the MIME applications specification orders
        /// the lists that can name one. Null if none does, or what they name is not installed.
        /// </summary>
        public static DesktopEntry? Default (IReadOnlyList<string> lists, IReadOnlyList<string> folders, string language)
        {
            foreach (var list in lists) {
                if (!File.Exists (list))
                    continue;

                var defaults = false;
                foreach (var line in File.ReadLines (list)) {
                    if (line.StartsWith ('[')) {
                        defaults = line.Trim () == "[Default Applications]";
                        continue;
                    }

                    var equals = line.IndexOf ('=', StringComparison.Ordinal);
                    if (!defaults || equals < 0 || line[..equals].Trim () != Type)
                        continue;

                    foreach (var id in line[(equals + 1)..].Split (';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)) {
                        if (DesktopEntry.Find (folders, id, language) is { } entry)
                            return entry;
                    }
                }
            }

            return null;
        }

        /// <summary>Where the lists are, the person's own first.</summary>
        public static IReadOnlyList<string> Lists ()
        {
            static string Variable (string name, string otherwise) => Environment.GetEnvironmentVariable (name) is { Length: > 0 } set ? set : otherwise;

            var home = Environment.GetFolderPath (Environment.SpecialFolder.UserProfile);
            var configuration = Variable ("XDG_CONFIG_DIRS", "/etc/xdg").Split (':', StringSplitOptions.RemoveEmptyEntries)
                .Prepend (Variable ("XDG_CONFIG_HOME", Path.Combine (home, ".config")));
            var data = Variable ("XDG_DATA_DIRS", "/usr/local/share:/usr/share").Split (':', StringSplitOptions.RemoveEmptyEntries)
                .Prepend (Variable ("XDG_DATA_HOME", Path.Combine (home, ".local", "share")))
                .Select (d => Path.Combine (d, "applications"));
            // A desktop's own list comes before the general one beside it.
            var desktops = Variable ("XDG_CURRENT_DESKTOP", string.Empty).ToLowerInvariant ().Split (':', StringSplitOptions.RemoveEmptyEntries);
            return configuration.Concat (data)
                .SelectMany (folder => desktops.Select (d => Path.Combine (folder, d + "-mimeapps.list")).Append (Path.Combine (folder, "mimeapps.list"))
                    // Where the defaults that packages bring are kept.
                    .Append (Path.Combine (folder, "defaults.list")))
                .ToArray ();
        }
    }
}
