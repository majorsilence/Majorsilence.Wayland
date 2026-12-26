using System.Buffers.Binary;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>A cursor's picture, and the pixel of it that points.</summary>
    internal sealed record CursorPicture (SKBitmap Pixels, SKPointI Hotspot);

    /// <summary>
    /// The system's cursor theme, in the Xcursor format, for the clients that ask for a shape by name and for
    /// the compositor's own pointer. Of an animated cursor the first frame is used.
    /// </summary>
    internal sealed class CursorTheme : IDisposable
    {
        // No cursor is anywhere near this; it bounds what a damaged file can make us allocate.
        private const int MaxSide = 512;

        private readonly List<string> _directories;
        private readonly string _theme;
        private readonly Dictionary<(string, int), CursorPicture?> _loaded = new ();

        public CursorTheme (IEnumerable<string>? directories = null, string? theme = null)
        {
            var home = Environment.GetFolderPath (Environment.SpecialFolder.UserProfile);
            _directories = (directories ?? [Path.Combine (home, ".local/share/icons"), Path.Combine (home, ".icons"), "/usr/share/icons"]).ToList ();
            _theme = theme ?? (Environment.GetEnvironmentVariable ("XCURSOR_THEME") is { Length: > 0 } chosen ? chosen : "default");
        }

        /// <summary>
        /// The picture for a shape named as CSS names it, at the size nearest <paramref name="size"/> pixels,
        /// or null if the theme has none.
        /// </summary>
        public CursorPicture? Find (string shape, int size)
        {
            if (!_loaded.TryGetValue ((shape, size), out var picture)) {
                // Older themes use the X server's names.
                string[] names = shape switch {
                    "default" => [shape, "left_ptr"],
                    "pointer" => [shape, "hand2"],
                    "text" => [shape, "xterm"],
                    _ => [shape]
                };
                picture = names.Select (name => Search (_theme, name, size, new HashSet<string> ())).FirstOrDefault (p => p is not null);
                _loaded[(shape, size)] = picture;
            }

            return picture;
        }

        public void Dispose ()
        {
            foreach (var picture in _loaded.Values)
                picture?.Pixels.Dispose ();
            _loaded.Clear ();
        }

        // A theme may name others to take what it lacks from.
        private CursorPicture? Search (string theme, string name, int size, HashSet<string> seen)
        {
            if (!seen.Add (theme))
                return null;

            var inherited = new List<string> ();
            foreach (var directory in _directories) {
                try {
                    var file = Path.Combine (directory, theme, "cursors", name);
                    if (File.Exists (file) && Read (File.ReadAllBytes (file), size) is { } picture)
                        return picture;

                    var index = Path.Combine (directory, theme, "index.theme");
                    if (File.Exists (index))
                        inherited.AddRange (File.ReadLines (index)
                            .Where (line => line.StartsWith ("Inherits", StringComparison.Ordinal))
                            .SelectMany (line => line[(line.IndexOf ('=') + 1)..].Split ([',', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)));
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    // As if the theme did not have it.
                }
            }

            return inherited.Select (parent => Search (parent, name, size, seen)).FirstOrDefault (p => p is not null);
        }

        // "Xcur", header size, version, count; a table of (type, size, position); then the images.
        private static unsafe CursorPicture? Read (ReadOnlySpan<byte> file, int size)
        {
            const uint Magic = 0x72756358, Image = 0xfffd0002;
            if (file.Length < 16 || Word (file, 0) != Magic)
                return null;

            var (best, distance) = (-1L, long.MaxValue);
            var header = Word (file, 4);
            var count = Word (file, 12);
            for (var i = 0L; i < count; i++) {
                var entry = header + 12 * i;
                if (entry + 12 > file.Length)
                    break;
                if (Word (file, entry) == Image && Math.Abs (Word (file, entry + 4) - (long) size) < distance)
                    (best, distance) = (Word (file, entry + 8), Math.Abs (Word (file, entry + 4) - (long) size));
            }

            if (best < 0 || best + 36 > file.Length)
                return null;

            var (width, height) = (Word (file, best + 16), Word (file, best + 20));
            var start = best + Word (file, best);
            if (width is 0 or > MaxSide || height is 0 or > MaxSide || start + 4L * width * height > file.Length)
                return null;

            // Premultiplied ARGB, which in this byte order is BGRA.
            var pixels = new SKBitmap (new SKImageInfo ((int) width, (int) height, SKColorType.Bgra8888, SKAlphaType.Premul));
            var row = (int) width * 4;
            for (var y = 0; y < height; y++)
                file.Slice ((int) start + y * row, row).CopyTo (new Span<byte> ((byte*) pixels.GetPixels () + y * pixels.RowBytes, row));
            return new CursorPicture (pixels, new SKPointI ((int) Math.Min (Word (file, best + 24), width), (int) Math.Min (Word (file, best + 28), height)));
        }

        private static uint Word (ReadOnlySpan<byte> file, long at) => BinaryPrimitives.ReadUInt32LittleEndian (file[(int) at..]);
    }
}
