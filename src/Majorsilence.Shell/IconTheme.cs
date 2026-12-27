namespace Majorsilence.Shell
{
    /// <summary>Finds an icon's file by its name: a PNG of a fitting size, or else an SVG.</summary>
    internal static class IconTheme
    {
        /// <summary>The side, in pixels, that is enough for the panel at any usual scale.</summary>
        public const int Wanted = 32;

        private static readonly string[] Themes = ["hicolor", "Yaru", "Adwaita"];
        private static readonly string[] Sizes = ["48x48", "64x64", "32x32", "128x128", "256x256", "512x512", "24x24", "22x22", "16x16", "scalable"];
        private static readonly string[] Kinds = ["status", "apps", "devices", "actions", "panel"];

        /// <param name="name">A name in the icon themes, or the path of a file.</param>
        /// <param name="folder">A folder of the program's own to look in first, or empty.</param>
        public static string? Find (string name, string folder)
        {
            if (System.IO.Path.IsPathRooted (name)) {
                var extension = System.IO.Path.GetExtension (name).ToLowerInvariant ();
                return extension is ".png" or ".svg" && File.Exists (name) ? name : null;
            }
            // A name, not a way out of the folders looked in.
            if (name.Contains ('/', StringComparison.Ordinal))
                return null;

            var home = Environment.GetEnvironmentVariable ("XDG_DATA_HOME") is { Length: > 0 } set
                ? set : System.IO.Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".local", "share");
            var data = (Environment.GetEnvironmentVariable ("XDG_DATA_DIRS") is { Length: > 0 } dirs ? dirs : "/usr/local/share:/usr/share")
                .Split (':', StringSplitOptions.RemoveEmptyEntries).Prepend (home).ToArray ();
            var bases = data.Select (d => System.IO.Path.Combine (d, "icons")).ToList ();
            if (folder.Length > 0)
                bases.Insert (0, folder);

            // Every PNG before any SVG, which costs more to draw.
            return In (name + ".png") ?? In (name + ".svg");

            string? In (string file)
            {
                foreach (var root in bases) {
                    foreach (var theme in folder == root ? Themes.Prepend (string.Empty) : Themes) {
                        foreach (var size in Sizes) {
                            foreach (var kind in Kinds) {
                                var path = System.IO.Path.Combine (root, theme, size, kind, file);
                                if (File.Exists (path))
                                    return path;
                            }
                        }
                    }
                }

                var loose = data.Select (d => System.IO.Path.Combine (d, "pixmaps", file));
                if (folder.Length > 0)
                    loose = loose.Prepend (System.IO.Path.Combine (folder, file));
                return loose.FirstOrDefault (File.Exists);
            }
        }
    }
}
