using SkiaSharp;

namespace Majorsilence.Shell
{
    /// <summary>The pictures there are to choose a wallpaper from.</summary>
    internal static class Wallpapers
    {
        // More than will be looked through.
        private const int Most = 60;
        private static readonly string[] Kinds = [".jpg", ".jpeg", ".png", ".webp", ".bmp"];

        /// <summary>The person's own pictures first, then those the system brought.</summary>
        public static IReadOnlyList<string> Folders ()
        {
            var home = Environment.GetFolderPath (Environment.SpecialFolder.UserProfile);
            var pictures = Environment.GetFolderPath (Environment.SpecialFolder.MyPictures);
            if (pictures.Length == 0 || pictures == home)
                pictures = Path.Combine (home, "Pictures");
            return [Path.Combine (pictures, "Wallpapers"), pictures, Path.Combine (home, ".local", "share", "backgrounds"), "/usr/share/backgrounds"];
        }

        /// <summary>The picture files in the folders, and in the folders just inside the system's.</summary>
        public static IReadOnlyList<string> Find (IReadOnlyList<string> folders)
        {
            var found = new List<string> ();
            foreach (var folder in folders) {
                try {
                    if (!Directory.Exists (folder))
                        continue;

                    // The person's pictures folder may hold anything, so only what lies in it is looked at.
                    var deeper = folder.StartsWith ("/usr/", StringComparison.Ordinal);
                    var options = new EnumerationOptions { RecurseSubdirectories = deeper, MaxRecursionDepth = 2, IgnoreInaccessible = true };
                    found.AddRange (Directory.EnumerateFiles (folder, "*", options)
                        .Where (f => Kinds.Contains (Path.GetExtension (f).ToLowerInvariant ()))
                        .Order (StringComparer.CurrentCulture));
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    Console.Error.WriteLine ($"{folder} could not be looked in: {ex.Message}");
                }
            }

            return found.Distinct (StringComparer.Ordinal).Take (Most).ToArray ();
        }

        /// <summary>A small PNG of the middle of a picture, or null if it cannot be read.</summary>
        public static byte[]? Thumbnail (string path, int width, int height)
        {
            using var whole = SKBitmap.Decode (path);
            if (whole is null)
                return null;

            using var small = new SKBitmap (width, height);
            using (var canvas = new SKCanvas (small)) {
                var scale = Math.Max ((float) width / whole.Width, (float) height / whole.Height);
                var (across, down) = (whole.Width * scale, whole.Height * scale);
                using var image = SKImage.FromBitmap (whole);
                canvas.DrawImage (image, SKRect.Create ((width - across) / 2, (height - down) / 2, across, down),
                    new SKSamplingOptions (SKFilterMode.Linear, SKMipmapMode.Linear));
            }

            using var png = small.Encode (SKEncodedImageFormat.Png, 100);
            return png.ToArray ();
        }
    }
}
