using System.Buffers.Binary;
using System.Drawing;

namespace Majorsilence.Wayland.Windowing.Input
{
    // Reads the XCursor themes installed on the system, for compositors without cursor-shape.
    internal sealed class XCursorTheme
    {
        private const uint ImageType = 0xfffd0002;

        private static readonly char[] separators = { ',', ';' };

        private readonly string[] _directories;
        private readonly string _theme;

        public XCursorTheme (string[] directories, string theme)
        {
            _directories = directories;
            _theme = theme;
        }

        public static XCursorTheme FromEnvironment ()
        {
            var path = Environment.GetEnvironmentVariable ("XCURSOR_PATH");
            var home = Environment.GetEnvironmentVariable ("HOME") ?? string.Empty;
            var directories = string.IsNullOrEmpty (path)
                ? new[] { $"{home}/.local/share/icons", $"{home}/.icons", "/usr/share/icons", "/usr/share/pixmaps" }
                : path.Split (':', StringSplitOptions.RemoveEmptyEntries);
            var theme = Environment.GetEnvironmentVariable ("XCURSOR_THEME");
            return new XCursorTheme (directories, string.IsNullOrEmpty (theme) ? "default" : theme);
        }

        /// <summary>The frame of the shape nearest <paramref name="size"/>, or null if no theme has it.</summary>
        public CursorImage? Load (CursorShape shape, int size)
        {
            foreach (var name in Names (shape)) {
                // The configured theme, then the usual fallbacks.
                foreach (var theme in new[] { _theme, "default", "Adwaita" }) {
                    var file = Find (theme, name, new HashSet<string> ());
                    if (file is null)
                        continue;

                    try {
                        if (Parse (File.ReadAllBytes (file), size) is { } image)
                            return image;
                    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                        // An unreadable theme is not worth failing over.
                    }
                }
            }

            return null;
        }

        // Animated cursors have several frames per size; the first one is used.
        internal static CursorImage? Parse (ReadOnlySpan<byte> data, int size)
        {
            if (data.Length < 16 || !data.StartsWith ("Xcur"u8))
                return null;

            var header = Read (data, 4);
            var count = Read (data, 12);
            if (header < 16 || header > data.Length || count > (data.Length - header) / 12)
                return null;

            var best = -1;
            var bestDistance = long.MaxValue;
            for (var i = 0; i < count; i++) {
                var entry = (int) header + i * 12;
                if (Read (data, entry) != ImageType)
                    continue;

                var distance = Math.Abs ((long) Read (data, entry + 4) - size);
                var position = Read (data, entry + 8);
                if (distance < bestDistance && position <= data.Length - 36) {
                    best = (int) position;
                    bestDistance = distance;
                }
            }

            if (best < 0)
                return null;

            var width = Read (data, best + 16);
            var height = Read (data, best + 20);
            var hotX = Read (data, best + 24);
            var hotY = Read (data, best + 28);
            if (width is 0 or > 1024 || height is 0 or > 1024 || hotX > width || hotY > height)
                return null;

            var length = (int) (width * height * 4);
            if (best + 36 > data.Length - length)
                return null;

            return new CursorImage (data.Slice (best + 36, length), new Size ((int) width, (int) height), new Point ((int) hotX, (int) hotY));
        }

        private static uint Read (ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt32LittleEndian (data.Slice (offset));

        private string? Find (string theme, string name, HashSet<string> visited)
        {
            if (!visited.Add (theme))
                return null;

            var inherits = new List<string> ();
            foreach (var directory in _directories) {
                var file = Path.Combine (directory, theme, "cursors", name);
                if (File.Exists (file))
                    return file;

                var index = Path.Combine (directory, theme, "index.theme");
                if (!File.Exists (index))
                    continue;

                foreach (var line in File.ReadLines (index)) {
                    var equals = line.IndexOf ('=', StringComparison.Ordinal);
                    if (equals > 0 && line.AsSpan (0, equals).Trim ().SequenceEqual ("Inherits"))
                        inherits.AddRange (line.Substring (equals + 1).Split (separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                }
            }

            foreach (var parent in inherits)
                if (Find (parent, name, visited) is { } found)
                    return found;

            return null;
        }

        // The CSS name first, then the names older X themes use.
        private static string[] Names (CursorShape shape) => shape switch {
            CursorShape.Hand => ["pointer", "hand2", "hand1"],
            CursorShape.Text => ["text", "xterm"],
            CursorShape.Wait => ["wait", "watch"],
            CursorShape.Progress => ["progress", "left_ptr_watch"],
            CursorShape.Crosshair => ["crosshair", "cross"],
            CursorShape.Help => ["help", "question_arrow"],
            CursorShape.Move => ["move", "fleur"],
            CursorShape.NotAllowed => ["not-allowed", "crossed_circle"],
            CursorShape.Grab => ["grab", "openhand"],
            CursorShape.Grabbing => ["grabbing", "closedhand"],
            CursorShape.ResizeNorth => ["n-resize", "top_side"],
            CursorShape.ResizeSouth => ["s-resize", "bottom_side"],
            CursorShape.ResizeEast => ["e-resize", "right_side"],
            CursorShape.ResizeWest => ["w-resize", "left_side"],
            CursorShape.ResizeNorthEast => ["ne-resize", "top_right_corner"],
            CursorShape.ResizeNorthWest => ["nw-resize", "top_left_corner"],
            CursorShape.ResizeSouthEast => ["se-resize", "bottom_right_corner"],
            CursorShape.ResizeSouthWest => ["sw-resize", "bottom_left_corner"],
            CursorShape.ResizeHorizontal => ["ew-resize", "sb_h_double_arrow"],
            CursorShape.ResizeVertical => ["ns-resize", "sb_v_double_arrow"],
            CursorShape.ResizeRisingDiagonal => ["nesw-resize", "fd_double_arrow"],
            CursorShape.ResizeFallingDiagonal => ["nwse-resize", "bd_double_arrow"],
            CursorShape.ResizeColumn => ["col-resize", "sb_h_double_arrow"],
            CursorShape.ResizeRow => ["row-resize", "sb_v_double_arrow"],
            _ => ["default", "left_ptr"]
        };
    }
}
