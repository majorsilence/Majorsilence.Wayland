using System.Drawing;
using Majorsilence.Wayland.Protocols;

namespace Majorsilence.Wayland.Windowing.Input
{
    // Buffers for the cursors we draw ourselves: theme cursors and custom images.
    internal sealed class CursorManager : IDisposable
    {
        // An application making a new image per mouse move must not accumulate buffers.
        private const int MaxCached = 64;

        private readonly WindowSystem _system;
        private readonly XCursorTheme _theme = XCursorTheme.FromEnvironment ();
        private readonly Dictionary<(CursorShape, int), CursorImage?> _themed = new ();
        private readonly Dictionary<CursorImage, ShmBuffer> _buffers = new ();

        public CursorManager (WindowSystem system) => _system = system;

        public int BaseSize { get; } = int.TryParse (Environment.GetEnvironmentVariable ("XCURSOR_SIZE"), out var size) && size is > 0 and <= 256 ? size : 24;

        public CursorImage? Themed (CursorShape shape, int size)
        {
            if (!_themed.TryGetValue ((shape, size), out var image))
                _themed[(shape, size)] = image = _theme.Load (shape, size);
            return image;
        }

        public unsafe ShmBuffer Buffer (CursorImage image)
        {
            if (_buffers.TryGetValue (image, out var buffer))
                return buffer;

            // Safe even for the one on screen: the surface gets a new buffer in the same commit.
            if (_buffers.Count >= MaxCached)
                Clear ();

            buffer = new ShmBuffer (_system.Shm, image.Size.Width, image.Size.Height, static () => { });
            image.Pixels.CopyTo (buffer.Memory.AsSpan ());
            _buffers[image] = buffer;
            return buffer;
        }

        public void Dispose () => Clear ();

        private void Clear ()
        {
            foreach (var buffer in _buffers.Values)
                buffer.Dispose ();
            _buffers.Clear ();
        }
    }
}
