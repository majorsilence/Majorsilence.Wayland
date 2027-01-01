using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Majorsilence.Shell
{
    /// <summary>An installed application, as its <c>.desktop</c> file describes it.</summary>
    /// <param name="Name">What to call it, in the user's language if the file says it.</param>
    /// <param name="Command">The program and its arguments.</param>
    /// <param name="Terminal">True for a program that needs a terminal around it.</param>
    /// <param name="Description">What it is for, in a few words, or empty if the file does not say.</param>
    internal sealed record DesktopEntry (string Name, IReadOnlyList<string> Command, bool Terminal, string Description = "")
    {
        /// <summary>
        /// The applications to offer, by name. Folders come in order of preference: a file in an earlier one
        /// replaces, or hides, one of the same name later.
        /// </summary>
        /// <param name="desktops">The desktop whose own applications are offered too, by its names in OnlyShowIn.</param>
        public static IReadOnlyList<DesktopEntry> Load (IEnumerable<string> folders, string language, IReadOnlyList<string>? desktops = null)
        {
            var seen = new HashSet<string> (StringComparer.Ordinal);
            var entries = new List<DesktopEntry> ();
            foreach (var folder in folders) {
                if (!Directory.Exists (folder))
                    continue;

                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                foreach (var file in Directory.EnumerateFiles (folder, "*.desktop", options)) {
                    // The name it is known by, with folders inside as part of it.
                    if (!seen.Add (Path.GetRelativePath (folder, file).Replace ('/', '-')))
                        continue;

                    try {
                        if (Parse (File.ReadLines (file), language, desktops) is { } entry)
                            entries.Add (entry);
                    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                        // A broken link or the like: one application fewer.
                    }
                }
            }

            entries.Sort ((a, b) => string.Compare (a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
            return entries;
        }

        /// <summary>
        /// The one known by <paramref name="id"/>, such as <c>org.gnome.Calendar.desktop</c>, whether or not it
        /// is offered in menus. Null if it is not installed.
        /// </summary>
        public static DesktopEntry? Find (IEnumerable<string> folders, string id, string language)
        {
            if (id.Contains ('/', StringComparison.Ordinal))
                return null;

            foreach (var folder in folders) {
                var path = Path.Combine (folder, id);
                if (File.Exists (path))
                    // Named as the one to use, it is used, listed or not.
                    return Parse (File.ReadLines (path).Where (l => !l.StartsWith ("NoDisplay", StringComparison.Ordinal)
                        && !l.StartsWith ("OnlyShowIn", StringComparison.Ordinal) && !l.StartsWith ("NotShowIn", StringComparison.Ordinal)), language);
            }

            return null;
        }

        /// <summary>Where the system keeps them, the user's own first.</summary>
        public static IEnumerable<string> Folders ()
        {
            var home = Environment.GetEnvironmentVariable ("XDG_DATA_HOME");
            if (string.IsNullOrEmpty (home))
                home = Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".local", "share");
            var system = Environment.GetEnvironmentVariable ("XDG_DATA_DIRS");
            if (string.IsNullOrEmpty (system))
                system = "/usr/local/share:/usr/share";

            return system.Split (':', StringSplitOptions.RemoveEmptyEntries).Prepend (home).Select (f => Path.Combine (f, "applications"));
        }

        /// <summary>The entry a file describes, or null if it is not for showing in a menu.</summary>
        /// <param name="desktops">The desktop whose own applications count as for here.</param>
        public static DesktopEntry? Parse (IEnumerable<string> lines, string language, IReadOnlyList<string>? desktops = null)
        {
            var values = new Dictionary<string, string> (StringComparer.Ordinal);
            var inside = false;
            foreach (var line in lines) {
                if (line.StartsWith ('[')) {
                    inside = line.TrimEnd () == "[Desktop Entry]";
                    continue;
                }

                var equals = line.IndexOf ('=', StringComparison.Ordinal);
                if (inside && equals > 0 && !line.StartsWith ('#'))
                    values[line[..equals].Trim ()] = line[(equals + 1)..].Trim ();
            }

            bool Is (string key) => values.GetValueOrDefault (key) == "true";

            // Ones only for particular desktops are for their settings and the like, which are wanted only from the
            // one we lean on.
            bool Ours (string key) => values.GetValueOrDefault (key)?.Split (';', StringSplitOptions.TrimEntries)
                .Any (d => d == "Majorsilence" || desktops?.Contains (d) == true) == true;
            if (values.GetValueOrDefault ("Type") != "Application" || Is ("NoDisplay") || Is ("Hidden")
                || values.ContainsKey ("OnlyShowIn") && !Ours ("OnlyShowIn") || Ours ("NotShowIn"))
                return null;

            var short_ = language.Split ('_', '.', '@')[0];
            string? Said (string key) => values.GetValueOrDefault ($"{key}[{language.Split ('.', '@')[0]}]")
                ?? values.GetValueOrDefault ($"{key}[{short_}]") ?? values.GetValueOrDefault (key);
            var name = Said ("Name");
            // Some say only what kind of program it is, and some only their name again.
            var description = new[] { Said ("Comment"), Said ("GenericName") }
                .FirstOrDefault (d => !string.IsNullOrEmpty (d) && !string.Equals (d, name, StringComparison.CurrentCultureIgnoreCase));
            var command = Split (values.GetValueOrDefault ("Exec") ?? string.Empty);
            return name is { Length: > 0 } && command.Count > 0 ? new DesktopEntry (name, command, Is ("Terminal"), description ?? string.Empty) : null;
        }

        // Exec is split on spaces outside double quotes; %f and the like stand for files we have none of.
        private static List<string> Split (string exec)
        {
            var arguments = new List<string> ();
            var current = new StringBuilder ();
            var (quoted, any) = (false, false);
            for (var i = 0; i < exec.Length; i++) {
                var c = exec[i];
                if (c == '"') {
                    quoted = !quoted;
                    any = true;
                } else if (c == '\\' && quoted && i + 1 < exec.Length) {
                    current.Append (exec[++i]);
                } else if (c == '%' && i + 1 < exec.Length) {
                    if (exec[++i] == '%')
                        current.Append ('%');
                } else if (c == ' ' && !quoted) {
                    if (current.Length > 0 || any)
                        arguments.Add (current.ToString ());
                    current.Clear ();
                    any = false;
                } else {
                    current.Append (c);
                }
            }

            if (current.Length > 0 || any)
                arguments.Add (current.ToString ());
            return arguments;
        }

        /// <summary>How to start it, in <paramref name="terminal"/> if it needs one.</summary>
        public ProcessStartInfo StartInfo (string terminal)
        {
            var command = Terminal ? Terminals.Before (terminal).Prepend (terminal).Concat (Command) : Command;
            var start = new ProcessStartInfo (command.First ());
            foreach (var argument in command.Skip (1))
                start.ArgumentList.Add (argument);
            // These will not open for a desktop they do not know.
            if (Path.GetFileName (Command[0]) is "gnome-control-center" or "budgie-control-center")
                start.Environment["XDG_CURRENT_DESKTOP"] = Path.GetFileName (Command[0]) == "gnome-control-center" ? "GNOME" : "Budgie:GNOME";
            start.WorkingDirectory = Environment.GetFolderPath (Environment.SpecialFolder.UserProfile);
            return start;
        }

        /// <inheritdoc/>
        public override string ToString () => Name.ToString (CultureInfo.CurrentCulture);
    }
}
