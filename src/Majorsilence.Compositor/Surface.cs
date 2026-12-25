using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>What a surface is for. A surface gets one of these and keeps it.</summary>
    internal interface ISurfaceRole
    {
        /// <summary>The client committed; the surface's state is the new one.</summary>
        void Committed (bool attached);
    }

    /// <summary>
    /// A <c>wl_surface</c>. Requests change pending state, which a commit makes current. The pixels are
    /// copied at commit, so the client gets its buffer back at once.
    /// </summary>
    internal sealed class Surface : IDisposable
    {
        // Far beyond any screen, and small enough that a client cannot ask for gigabytes.
        private const int MaxSize = 16384;

        private readonly Compositor _compositor;
        private readonly List<WlCallback> _pendingCallbacks = new ();
        private readonly List<WlCallback> _callbacks = new ();
        private WlBuffer? _pendingBuffer;
        private bool _attached;
        private int _pendingScale = 1;
        private Region? _pendingInput;
        private Region? _input;

        public Surface (Compositor compositor, WlSurface resource)
        {
            _compositor = compositor;
            Resource = resource;
            resource.Attach += (buffer, _, _) => {
                _pendingBuffer = buffer;
                _attached = true;
            };
            resource.Frame += _pendingCallbacks.Add;
            resource.SetBufferScale += scale => {
                if (scale < 1)
                    resource.PostError ((uint) WlSurfaceError.InvalidScale, "The buffer scale must be positive.");
                else
                    _pendingScale = scale;
            };
            resource.SetInputRegion += region => _pendingInput = region is null ? null : compositor.Find (region)?.Copy ();
            resource.Commit += Commit;
        }

        public WlSurface Resource { get; }

        public ISurfaceRole? Role { get; set; }

        /// <summary>The committed pixels, or null when the surface has no content.</summary>
        public SKBitmap? Content { get; private set; }

        public int BufferScale { get; private set; } = 1;

        /// <summary>The size in logical units.</summary>
        public SKSizeI Size => Content is null ? default : new SKSizeI (Content.Width / BufferScale, Content.Height / BufferScale);

        public bool HasBuffer => Content is not null || (_attached && _pendingBuffer is not null);

        public bool IsOnOutput { get; private set; }

        /// <summary>Whether a point of the surface is one it takes the pointer at.</summary>
        public bool TakesInput (int x, int y)
            => x >= 0 && y >= 0 && x < Size.Width && y < Size.Height && (_input?.Contains (x, y) ?? true);

        public void EnterOutput ()
        {
            IsOnOutput = true;
            foreach (var output in _compositor.Output.ResourcesOf (Resource.Client)) {
                Resource.Enter (output);
                Resource.PreferredBufferScale (_compositor.Output.Scale);
            }
        }

        public void LeaveOutput () => IsOnOutput = false;

        public void Draw (SKCanvas canvas, int x, int y)
        {
            if (Content is null)
                return;

            var size = Size;
            using var image = SKImage.FromPixels (Content.PeekPixels ());
            canvas.DrawImage (image, SKRect.Create (x, y, size.Width, size.Height));
        }

        public void FrameDone (uint time)
        {
            foreach (var callback in _callbacks)
                callback.Done (time);
            _callbacks.Clear ();
        }

        public void Dispose ()
        {
            Content?.Dispose ();
            Content = null;
        }

        private void Commit ()
        {
            var attached = _attached;
            var buffer = _pendingBuffer;
            _attached = false;
            _pendingBuffer = null;
            BufferScale = _pendingScale;
            _input = _pendingInput;

            if (attached && !Take (buffer))
                return;

            if (Content is not null && (Content.Width % BufferScale != 0 || Content.Height % BufferScale != 0)) {
                Resource.PostError ((uint) WlSurfaceError.InvalidSize, "The buffer size is not a multiple of the buffer scale.");
                return;
            }

            _callbacks.AddRange (_pendingCallbacks);
            _pendingCallbacks.Clear ();
            Role?.Committed (attached);
            _compositor.ScheduleFrame ();
        }

        // Copies a newly attached buffer. False if the client is being disconnected over it.
        private unsafe bool Take (WlBuffer? buffer)
        {
            if (buffer is null) {
                Dispose ();
                return true;
            }

            if (!buffer.TryAccessSharedMemory (out var access))
                return false;

            using (access) {
                if (access.Width > MaxSize || access.Height > MaxSize) {
                    buffer.Client.PostNoMemory ();
                    return false;
                }

                var alpha = access.Format == WlShmFormat.Xrgb8888 ? SKAlphaType.Opaque : SKAlphaType.Premul;
                var info = new SKImageInfo (access.Width, access.Height, SKColorType.Bgra8888, alpha);
                if (Content is null || Content.Info != info) {
                    Content?.Dispose ();
                    Content = new SKBitmap (info);
                }

                var row = access.Width * 4;
                var target = (byte*) Content.GetPixels ();
                for (var y = 0; y < access.Height; y++)
                    access.Pixels.Slice (y * access.Stride, row).CopyTo (new Span<byte> (target + y * Content.RowBytes, row));
                Content.NotifyPixelsChanged ();
            }

            buffer.Release ();
            return true;
        }
    }
}
