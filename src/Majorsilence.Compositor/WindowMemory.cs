using System.Globalization;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>Where an application's window was when it was last closed.</summary>
    internal readonly record struct WindowPlace (SKPointI Position, SKSizeI Size, bool Maximized);

    /// <summary>Those places, by application, kept in a file from one session to the next.</summary>
    internal sealed class WindowMemory
    {
        // More applications than anyone uses; the longest unused are forgotten.
        private const int Most = 200;

        private readonly string? _path;
        // The one closed longest ago first.
        private readonly List<(string App, WindowPlace Place)> _places = new ();

        /// <param name="path">The file, or null to remember only while running.</param>
        public WindowMemory (string? path)
        {
            _path = path;
            try {
                if (path is null || !File.Exists (path))
                    return;

                foreach (var line in File.ReadLines (path)) {
                    var fields = line.Split ('\t');
                    if (fields.Length == 6 && Number (fields[1], out var x) && Number (fields[2], out var y)
                        && Number (fields[3], out var width) && Number (fields[4], out var height) && width > 0 && height > 0)
                        _places.Add ((fields[0], new WindowPlace (new SKPointI (x, y), new SKSizeI (width, height), fields[5] == "1")));
                }
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Console.Error.WriteLine ($"Where windows were could not be read: {ex.Message}");
            }

            static bool Number (string text, out int value) => int.TryParse (text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }

        public WindowPlace? Find (string app)
        {
            var at = _places.FindIndex (p => p.App == app);
            return at < 0 ? null : _places[at].Place;
        }

        public void Keep (string app, WindowPlace place)
        {
            // Nothing that would not fit on its line.
            if (app.Length == 0 || app.AsSpan ().IndexOfAny ('\t', '\n', '\r') >= 0)
                return;

            _places.RemoveAll (p => p.App == app);
            _places.Add ((app, place));
            if (_places.Count > Most)
                _places.RemoveAt (0);
            Save ();
        }

        private void Save ()
        {
            if (_path is null)
                return;

            try {
                Directory.CreateDirectory (Path.GetDirectoryName (_path)!);
                File.WriteAllLines (_path + ".new", _places.Select (p => string.Create (CultureInfo.InvariantCulture,
                    $"{p.App}\t{p.Place.Position.X}\t{p.Place.Position.Y}\t{p.Place.Size.Width}\t{p.Place.Size.Height}\t{(p.Place.Maximized ? 1 : 0)}")));
                File.Move (_path + ".new", _path, overwrite: true);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Console.Error.WriteLine ($"Where windows were could not be kept: {ex.Message}");
            }
        }
    }
}
