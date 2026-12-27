using SkiaSharp;

namespace Majorsilence.Shell
{
    /// <summary>What an application is called and looks like, from what its window says it is.</summary>
    internal sealed class AppIcons (IReadOnlyList<string> folders)
    {
        /// <param name="Name">The application's name, or empty if it is not known.</param>
        public sealed record App (string Name, SKBitmap? Icon);

        private readonly Dictionary<string, App> _known = new (StringComparer.Ordinal);

        public App Find (string appId)
        {
            if (!_known.TryGetValue (appId, out var app))
                _known[appId] = app = Look (appId);
            return app;
        }

        // Its desktop file is the one named after it; failing that, one that claims its windows, or whose name
        // ends as it does: "org.gnome.Nautilus.desktop" for a window that says "nautilus".
        private App Look (string appId)
        {
            if (appId.Length == 0 || appId.Contains ('/', StringComparison.Ordinal))
                return new App (string.Empty, null);

            (int Rank, string Name, string Icon)? best = null;
            foreach (var folder in folders) {
                if (!Directory.Exists (folder))
                    continue;

                foreach (var file in Directory.EnumerateFiles (folder, "*.desktop")) {
                    var id = Path.GetFileNameWithoutExtension (file);
                    var (name, icon, claims) = Read (file);
                    var rank = id.Equals (appId, StringComparison.OrdinalIgnoreCase) ? 0
                        : claims.Equals (appId, StringComparison.OrdinalIgnoreCase) ? 1
                        : id.EndsWith ("." + appId, StringComparison.OrdinalIgnoreCase) || id.EndsWith ("_" + appId, StringComparison.OrdinalIgnoreCase) ? 2
                        : -1;
                    if (rank >= 0 && icon.Length > 0 && !(best?.Rank <= rank))
                        best = (rank, name, icon);
                }
            }

            var (title, picture) = best is { } found ? (found.Name, found.Icon) : (string.Empty, appId);
            return new App (title, IconTheme.Find (picture, string.Empty) is { } path ? IconPictures.Load (path) : null);
        }

        private static (string Name, string Icon, string Claims) Read (string file)
        {
            var (name, icon, claims, inside) = (string.Empty, string.Empty, string.Empty, false);
            try {
                foreach (var line in File.ReadLines (file)) {
                    if (line.StartsWith ('['))
                        inside = line.TrimEnd () == "[Desktop Entry]";
                    else if (inside && line.StartsWith ("Name=", StringComparison.Ordinal))
                        name = line[5..].Trim ();
                    else if (inside && line.StartsWith ("Icon=", StringComparison.Ordinal))
                        icon = line[5..].Trim ();
                    else if (inside && line.StartsWith ("StartupWMClass=", StringComparison.Ordinal))
                        claims = line[15..].Trim ();
                }
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // A broken link or the like: one application fewer.
            }

            return (name, icon, claims);
        }
    }
}
