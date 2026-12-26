using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// The pixels of a surface: in memory, on the GPU, or both. When the compositor draws on the GPU, what
    /// came from memory is uploaded the first time it is drawn, and what came from the GPU stays there.
    /// </summary>
    internal sealed class SurfaceContent : IDisposable
    {
        private SKBitmap? _memory;
        private SKImage? _texture;

        public int Width => _memory?.Width ?? _texture?.Width ?? 0;

        public int Height => _memory?.Height ?? _texture?.Height ?? 0;

        /// <summary>
        /// Memory of this shape to copy new pixels into. <see cref="Written"/> must be called afterwards.
        /// </summary>
        public SKBitmap Memory (SKImageInfo info)
        {
            if (_memory is null || _memory.Info != info) {
                _memory?.Dispose ();
                _memory = new SKBitmap (info);
            }

            return _memory;
        }

        public void Written ()
        {
            _memory!.NotifyPixelsChanged ();
            _texture?.Dispose ();
            _texture = null;
        }

        /// <summary>Takes a picture that is already on the GPU, and owns it.</summary>
        public void Adopt (SKImage texture)
        {
            _memory?.Dispose ();
            _memory = null;
            _texture?.Dispose ();
            _texture = texture;
        }

        public void Draw (SKCanvas canvas, SKRect from, SKRect where, SKSamplingOptions sampling, IGpuRenderer? renderer)
        {
            if (renderer is not null) {
                _texture ??= renderer.Upload (_memory!);
                // Too big for the card: the window is missing from the picture, and no worse.
                if (_texture is not null)
                    canvas.DrawImage (_texture, from, where, sampling);
                return;
            }

            using var image = SKImage.FromPixels (_memory!.PeekPixels ());
            canvas.DrawImage (image, from, where, sampling);
        }

        public void Dispose ()
        {
            _memory?.Dispose ();
            _texture?.Dispose ();
            (_memory, _texture) = (null, null);
        }
    }
}
