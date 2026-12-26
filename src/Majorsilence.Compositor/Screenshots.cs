using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>The pictures the screenshot key takes, and where they are put.</summary>
    internal static class Screenshots
    {
        /// <summary>
        /// The <c>Screenshots</c> folder in the person's pictures, wherever <c>user-dirs.dirs</c> says those are.
        /// </summary>
        /// <param name="home">The home folder.</param>
        /// <param name="directories">The lines of <c>~/.config/user-dirs.dirs</c>.</param>
        public static string Folder (string home, IEnumerable<string> directories)
        {
            const string key = "XDG_PICTURES_DIR=";
            var chosen = directories.Select (l => l.Trim ()).LastOrDefault (l => l.StartsWith (key, StringComparison.Ordinal));
            var pictures = chosen?[key.Length..].Trim ('"').Replace ("$HOME", home, StringComparison.Ordinal);
            // The home folder itself is how it is said that there is no such folder.
            if (string.IsNullOrEmpty (pictures) || pictures.TrimEnd ('/') == home.TrimEnd ('/'))
                pictures = Path.Combine (home, "Pictures");
            return Path.Combine (pictures, "Screenshots");
        }

        /// <summary>
        /// Writes <paramref name="picture"/>, which it then owns, to a new file in <paramref name="folder"/>.
        /// The work of it is done elsewhere, so that the screen does not wait.
        /// </summary>
        /// <returns>The file's path, or null if it could not be written.</returns>
        public static Task<string?> Save (SKBitmap picture, string folder, DateTime now)
            => Task.Run (() => {
                using (picture) {
                    try {
                        Directory.CreateDirectory (folder);
                        var name = "Screenshot from " + now.ToString ("yyyy-MM-dd HH-mm-ss", CultureInfo.InvariantCulture);
                        for (var i = 1; ; i++) {
                            var path = Path.Combine (folder, i == 1 ? name + ".png" : $"{name} ({i}).png");
                            if (File.Exists (path))
                                continue;

                            using var file = new FileStream (path, FileMode.CreateNew);
                            return picture.Encode (file, SKEncodedImageFormat.Png, 100) ? path : null;
                        }
                    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                        Console.Error.WriteLine ($"The screenshot could not be saved: {ex.Message}");
                        return null;
                    }
                }
            });

        /// <summary>Says where it went, through whatever shows notifications.</summary>
        public static void Announce (string path) => Notify ("Screenshot saved", path);

        /// <summary>Puts up a notification, or writes it out where nothing can.</summary>
        public static void Notify (string summary, string body)
        {
            try {
                Process.Start (new ProcessStartInfo ("notify-send", ["--app-name=Majorsilence", summary, body]))?.Dispose ();
            } catch (Win32Exception) {
                Console.WriteLine ($"{summary}: {body}");
            }
        }
    }
}
