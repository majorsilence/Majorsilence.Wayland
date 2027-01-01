namespace Majorsilence.Shell
{
    /// <summary>A sort of thing opened, such as web pages, and the MIME types that stand for it.</summary>
    internal sealed record AppKind (string Name, IReadOnlyList<string> Types);

    internal sealed record AppChoice (string Id, string Name);

    /// <summary>
    /// Which program opens what, as the MIME applications specification keeps it: read from all its lists and
    /// chosen in the person's own.
    /// </summary>
    /// <param name="lists">Where defaults can be named, those that count first.</param>
    /// <param name="folders">Where the desktop files are.</param>
    /// <param name="own">The list the person's choices are written to.</param>
    internal sealed class DefaultApps (IReadOnlyList<string> lists, IReadOnlyList<string> folders, string own, string language)
    {
        private const string Section = "[Default Applications]";

        public static IReadOnlyList<AppKind> Kinds { get; } = [
            new ("Web browser", ["x-scheme-handler/https", "x-scheme-handler/http", "text/html"]),
            new ("File manager", ["inode/directory"]),
            new ("Mail", ["x-scheme-handler/mailto"]),
            new ("Calendar", ["text/calendar"])
        ];

        /// <summary>Those of the system and the person running this.</summary>
        public static DefaultApps Mine ()
        {
            var configuration = Environment.GetEnvironmentVariable ("XDG_CONFIG_HOME") is { Length: > 0 } set
                ? set : Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".config");
            return new DefaultApps (Calendar.Lists (), DesktopEntry.Folders ().ToArray (), Path.Combine (configuration, "mimeapps.list"),
                Environment.GetEnvironmentVariable ("LANG") ?? "en");
        }

        /// <summary>The installed programs that say they open this, by name.</summary>
        public IReadOnlyList<AppChoice> Choices (AppKind kind)
        {
            var seen = new HashSet<string> (StringComparer.Ordinal);
            var choices = new List<AppChoice> ();
            foreach (var folder in folders) {
                try {
                    if (!Directory.Exists (folder))
                        continue;

                    var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                    foreach (var file in Directory.EnumerateFiles (folder, "*.desktop", options)) {
                        // An earlier folder's file stands for any later one of its name.
                        var id = Path.GetRelativePath (folder, file).Replace ('/', '-');
                        if (!seen.Add (id))
                            continue;

                        var lines = File.ReadAllLines (file);
                        var opens = lines.FirstOrDefault (l => l.StartsWith ("MimeType=", StringComparison.Ordinal))?["MimeType=".Length..]
                            .Split (';', StringSplitOptions.TrimEntries);
                        if (opens?.Contains (kind.Types[0]) == true && DesktopEntry.Parse (lines, language) is { } entry)
                            choices.Add (new AppChoice (id, entry.Name));
                    }
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    Console.Error.WriteLine ($"{folder} could not be looked in: {ex.Message}");
                }
            }

            return choices.OrderBy (c => c.Name, StringComparer.CurrentCultureIgnoreCase).ToArray ();
        }

        private static AppKind Folders { get; } = Kinds.First (k => k.Types.Contains ("inode/directory"));

        /// <summary>The desktop file of our own file manager.</summary>
        public const string OwnFiles = "majorsilence-files.desktop";

        /// <summary>Whether folders are opened with our own: chosen, or nothing else is.</summary>
        public bool OpensFoldersItself => Current (Folders) is null or OwnFiles;

        /// <summary>What opens folders, other than our own, or null if nothing is named for it.</summary>
        public string? FileManager => Current (Folders, except: OwnFiles);

        /// <summary>The one named for it and installed, or null if the system is left to pick.</summary>
        /// <param name="kind">What is to be opened.</param>
        /// <param name="except">One to pass over.</param>
        public string? Current (AppKind kind, string? except = null)
        {
            foreach (var list in lists.Prepend (own)) {
                try {
                    if (!File.Exists (list))
                        continue;

                    var defaults = false;
                    foreach (var line in File.ReadLines (list)) {
                        if (line.StartsWith ('[')) {
                            defaults = line.Trim () == Section;
                            continue;
                        }

                        if (!defaults || line.Split ('=', 2) is not [var type, var ids] || type.Trim () != kind.Types[0])
                            continue;

                        foreach (var id in ids.Split (';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
                            if (id != except && DesktopEntry.Find (folders, id, language) is not null)
                                return id;
                    }
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    Console.Error.WriteLine ($"{list} could not be read: {ex.Message}");
                }
            }

            return null;
        }

        /// <summary>Names <paramref name="id"/> for all of the kind's types, leaving the rest of the list as it is.</summary>
        public void Choose (AppKind kind, string id)
        {
            try {
                var lines = File.Exists (own) ? File.ReadAllLines (own).ToList () : new List<string> ();
                var start = lines.FindIndex (l => l.Trim () == Section);
                if (start < 0) {
                    lines.Add (Section);
                    start = lines.Count - 1;
                }

                var end = lines.FindIndex (start + 1, l => l.StartsWith ('['));
                end = end < 0 ? lines.Count : end;
                foreach (var type in kind.Types) {
                    var at = lines.FindIndex (start + 1, end - start - 1, l => l.Split ('=', 2)[0].Trim () == type);
                    if (at < 0) {
                        lines.Insert (start + 1, $"{type}={id}");
                        end++;
                    } else {
                        lines[at] = $"{type}={id}";
                    }
                }

                Directory.CreateDirectory (Path.GetDirectoryName (own)!);
                // Whole or not at all: other programs' choices are in it too.
                File.WriteAllLines (own + ".new", lines);
                File.Move (own + ".new", own, overwrite: true);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Console.Error.WriteLine ($"{own} could not be written: {ex.Message}");
            }
        }
    }
}
