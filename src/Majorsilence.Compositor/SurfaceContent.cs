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

        /// <summary>The pixels are all there.</summary>
        /// <param name="opaque">Nothing shows through any of them.</param>
        public void Written (bool opaque)
        {
            IsOpaque = opaque;
            _memory!.NotifyPixelsChanged ();
            _texture?.Dispose ();
            _texture = null;
        }

        /// <summary>Takes a picture that is already on the GPU, and owns it.</summary>
        public void Adopt (SKImage texture)
        {
            IsOpaque = false;
            _memory?.Dispose ();
            _memory = null;
            _texture?.Dispose ();
            _texture = texture;
        }

        /// <summary>Known to hide what is under it. Not asked of what is only on the GPU.</summary>
        public bool IsOpaque { get; private set; }

        public void Draw (SKCanvas canvas, SKRect from, SKRect where, SKSamplingOptions sampling, IGpuRenderer? renderer)
        {
            if (renderer is not null) {
                _texture ??= renderer.Upload (_memory!);
                // Too big for the card: the window is missing from the picture, and no worse.
                if (_texture is not null)
                    canvas.DrawImage (_texture, from, where, sampling);
                return;
            }

            // Said to be opaque it is copied, and not blended.
            using var image = SKImage.FromPixels (IsOpaque ? _memory!.Info.WithAlphaType (SKAlphaType.Opaque) : _memory!.Info, _memory.GetPixels (), _memory.RowBytes);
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
