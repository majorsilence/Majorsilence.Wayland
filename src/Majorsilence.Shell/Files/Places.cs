namespace Majorsilence.Shell.Files
{
    internal sealed record Place (string Name, string Path, FileKind Kind);

    /// <summary>The folders people go to.</summary>
    internal static class Places
    {
        /// <summary>Stands for the trash, which is not one folder.</summary>
        public const string Trash = "trash:///";

        public static string Home => Environment.GetFolderPath (Environment.SpecialFolder.UserProfile);

        /// <summary>The folder shown on the desktop, or null if the person has none.</summary>
        public static string? Desktop => Named (Lines (), "DESKTOP", Home) is { } folder && folder != Home ? folder : null;

        /// <summary>The folder somebody asked for by path or address, and what to choose in it.</summary>
        public static (string Folder, IReadOnlyList<string> Choose) Find (string? what)
        {
            if (what is null || what.Length == 0)
                return (Home, []);
            if (what.StartsWith ("trash:", StringComparison.Ordinal))
                return (Trash, []);

            var path = what.StartsWith ("file:", StringComparison.Ordinal) && Uri.TryCreate (what, UriKind.Absolute, out var uri) ? uri.LocalPath : what;
            path = System.IO.Path.TrimEndingDirectorySeparator (System.IO.Path.GetFullPath (path));
            return File.Exists (path) ? (System.IO.Path.GetDirectoryName (path)!, [path]) : (path, []);
        }

        // Kept by xdg-user-dirs, in the person's language.
        private static string[] Lines ()
        {
            var configuration = Environment.GetEnvironmentVariable ("XDG_CONFIG_HOME") is { Length: > 0 } set ? set : Path.Combine (Home, ".config");
            try {
                return File.ReadAllLines (Path.Combine (configuration, "user-dirs.dirs"));
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                return [];
            }
        }

        /// <summary>The folder <c>user-dirs.dirs</c> gives for a use, or the usual one.</summary>
        public static string Named (IEnumerable<string> lines, string use, string home)
        {
            var line = lines.LastOrDefault (l => l.StartsWith ($"XDG_{use}_DIR=", StringComparison.Ordinal));
            var given = line?[(line.IndexOf ('=', StringComparison.Ordinal) + 1)..].Trim ().Trim ('"').Replace ("$HOME", home, StringComparison.Ordinal);
            return given is { Length: > 0 } && Path.IsPathRooted (given) ? Path.TrimEndingDirectorySeparator (given)
                : Path.Combine (home, use[0] + use[1..].ToLowerInvariant ());
        }

        /// <summary>Disks that have been put in, or mounted by hand.</summary>
        public static IEnumerable<string> Mounts ()
        {
            try {
                // From the kernel's list alone: asking about each would wait on one that has gone.
                return Outermost (DriveInfo.GetDrives ().Select (d => Path.TrimEndingDirectorySeparator (d.Name))
                    .Where (p => p.StartsWith ("/media/", StringComparison.Ordinal) || p.StartsWith ("/run/media/", StringComparison.Ordinal)
                        || p.StartsWith ("/mnt/", StringComparison.Ordinal) || p == "/mnt")
                    .Distinct ());
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                return [];
            }
        }

        /// <summary>Those that are not inside another, as a container's parts are on the disk it is kept on.</summary>
        internal static string[] Outermost (IEnumerable<string> mounts)
        {
            var all = mounts.ToArray ();
            return all.Where (m => !all.Any (o => m.StartsWith (o + "/", StringComparison.Ordinal))).ToArray ();
        }

        public static IReadOnlyList<Place> All ()
        {
            var (home, lines) = (Home, Lines ());
            var all = new List<Place> { new ("Home", home, FileKind.Home) };
            foreach (var use in (string[]) ["DESKTOP", "DOCUMENTS", "DOWNLOADS", "MUSIC", "PICTURES", "VIDEOS"]) {
                // XDG says DOWNLOAD, and the folder is Downloads.
                var folder = use == "DOWNLOADS" && lines.Any (l => l.StartsWith ("XDG_DOWNLOAD_DIR=", StringComparison.Ordinal))
                    ? Named (lines, "DOWNLOAD", home) : Named (lines, use, home);
                if (folder != home && Directory.Exists (folder))
                    all.Add (new Place (Path.GetFileName (folder), folder, FileKind.Folder));
            }

            all.Add (new Place ("Trash", Trash, FileKind.Trash));
            all.Add (new Place ("Computer", "/", FileKind.Drive));
            all.AddRange (Mounts ().Select (m => new Place (Path.GetFileName (m), m, FileKind.Drive)));
            return all;
        }
    }
}
