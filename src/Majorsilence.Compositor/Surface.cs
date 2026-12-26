using System.Runtime.InteropServices;
using System.Numerics;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>What a surface is for. A surface gets one of these and keeps it.</summary>
    internal interface ISurfaceRole
    {
        /// <summary>The client's commit has taken effect.</summary>
        void Committed (bool attached);
    }

    /// <summary>
    /// A <c>wl_surface</c>. Requests change pending state, which a commit makes current; a synchronized
    /// subsurface holds it back until its parent's does. Pixels are copied at commit, so the client gets its
    /// buffer back at once.
    /// </summary>
    internal sealed class Surface : IDisposable
    {
        // Far beyond any screen, and small enough that a client cannot ask for gigabytes.
        internal const int MaxSize = 16384;

        private readonly Compositor _compositor;
        private readonly List<WlCallback> _pendingCallbacks = new ();
        private readonly List<WlCallback> _heldCallbacks = new ();
        private readonly List<WlCallback> _callbacks = new ();
        private WlBuffer? _pendingBuffer;
        private bool _pendingAttach;
        private int _pendingScale = 1;
        private Region? _pendingInput;
        private Region? _input;
        // Committed but waiting for the parent: the newest content, if any was attached.
        private bool _held;
        private bool _heldAttach;
        private SKBitmap? _heldContent;
        private SKBitmap? _spare;

        public Surface (Compositor compositor, WlSurface resource)
        {
            _compositor = compositor;
            Resource = resource;
            Stack.Add (this);
            PendingStack.Add (this);
            resource.Attach += (buffer, _, _) => {
                _pendingBuffer = buffer;
                _pendingAttach = true;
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

        public bool HasBuffer => Content is not null || (_pendingAttach && _pendingBuffer is not null);

        public bool IsOnOutput { get; private set; }

        /// <summary>This surface and its subsurfaces, bottom first.</summary>
        public List<Surface> Stack { get; } = new ();

        /// <summary>The order the next commit puts them in.</summary>
        public List<Surface> PendingStack { get; } = new ();

        /// <summary>The surface at the top of the tree this one is in.</summary>
        public Surface Root => Role is Subsurface { Parent: { } parent } ? parent.Root : this;

        /// <summary>Whether a point of the surface is one it takes the pointer at.</summary>
        public bool TakesInput (int x, int y)
            => x >= 0 && y >= 0 && x < Size.Width && y < Size.Height && (_input?.Contains (x, y) ?? true);

        /// <summary>The topmost surface of the tree that takes input at a point relative to this one.</summary>
        public Surface? At (int x, int y)
        {
            if (Content is null)
                return null;

            for (var i = Stack.Count - 1; i >= 0; i--) {
                var surface = Stack[i];
                if (surface == this) {
                    if (TakesInput (x, y))
                        return this;
                } else if (surface.Role is Subsurface child && surface.At (x - child.Position.X, y - child.Position.Y) is { } hit) {
                    return hit;
                }
            }

            return null;
        }

        public void EnterOutput ()
        {
            IsOnOutput = true;
            foreach (var output in _compositor.Output.ResourcesOf (Resource.Client)) {
                Resource.Enter (output);
                Resource.PreferredBufferScale (_compositor.Output.Scale);
            }

            EnterChildren ();
        }

        public void LeaveOutput ()
        {
            IsOnOutput = false;
            foreach (var surface in Stack)
                if (surface != this)
                    surface.LeaveOutput ();
        }

        public void Draw (SKCanvas canvas, int x, int y)
        {
            if (Content is null)
                return;

            foreach (var surface in Stack) {
                if (surface == this) {
                    var size = Size;
                    using var image = SKImage.FromPixels (Content.PeekPixels ());
                    canvas.DrawImage (image, SKRect.Create (x, y, size.Width, size.Height), SKSamplingOptions.Default);
                } else if (surface.Role is Subsurface child) {
                    surface.Draw (canvas, x + child.Position.X, y + child.Position.Y);
                }
            }
        }

        public void FrameDone (uint time)
        {
            foreach (var callback in _callbacks)
                callback.Done (time);
            _callbacks.Clear ();
        }

        /// <summary>Makes what was held back current, as the parent's commit or <c>set_desync</c> does.</summary>
        public void ApplyHeld ()
        {
            if (!_held)
                return;

            _held = false;
            var attached = _heldAttach;
            _heldAttach = false;
            if (attached) {
                // The old picture's memory is kept for the next one.
                _spare?.Dispose ();
                _spare = Content;
                Content = _heldContent;
                _heldContent = null;
            }

            BufferScale = _pendingScale;
            if (Content is not null && (Content.Width % BufferScale != 0 || Content.Height % BufferScale != 0)) {
                Resource.PostError ((uint) WlSurfaceError.InvalidSize, "The buffer size is not a multiple of the buffer scale.");
                return;
            }

            _input = _pendingInput;
            _callbacks.AddRange (_heldCallbacks);
            _heldCallbacks.Clear ();
            Stack.Clear ();
            Stack.AddRange (PendingStack);
            Role?.Committed (attached);

            foreach (var surface in Stack)
                if (surface != this && surface.Role is Subsurface child)
                    child.ParentApplied ();
            if (IsOnOutput)
                EnterChildren ();
            _compositor.ScheduleFrame ();
        }

        public void Dispose ()
        {
            Content?.Dispose ();
            _heldContent?.Dispose ();
            _spare?.Dispose ();
            Content = _heldContent = _spare = null;
        }

        private void EnterChildren ()
        {
            foreach (var surface in Stack)
                if (surface != this && !surface.IsOnOutput && surface.Content is not null)
                    surface.EnterOutput ();
        }

        private void Commit ()
        {
            var buffer = _pendingBuffer;
            if (_pendingAttach) {
                _pendingAttach = false;
                _pendingBuffer = null;
                if (!Take (buffer))
                    return;
                _heldAttach = true;
            }

            _heldCallbacks.AddRange (_pendingCallbacks);
            _pendingCallbacks.Clear ();
            _held = true;
            if (Role is not Subsurface { IsSynchronized: true })
                ApplyHeld ();
        }

        private static void MakeOpaque (Span<uint> pixels)
        {
            const uint Alpha = 0xff000000;
            var vectors = MemoryMarshal.Cast<uint, Vector<uint>> (pixels);
            var mask = new Vector<uint> (Alpha);
            for (var i = 0; i < vectors.Length; i++)
                vectors[i] |= mask;
            for (var i = vectors.Length * Vector<uint>.Count; i < pixels.Length; i++)
                pixels[i] |= Alpha;
        }

        // The bitmap the next buffer is copied into, reusing one of the right shape.
        private SKBitmap Holder (SKImageInfo info)
        {
            if (_heldContent is null && _spare?.Info == info)
                (_heldContent, _spare) = (_spare, null);
            if (_heldContent is null || _heldContent.Info != info) {
                _heldContent?.Dispose ();
                _heldContent = new SKBitmap (info);
            }

            return _heldContent;
        }

        // Copies a newly attached buffer. False if the client is being disconnected over it.
        private unsafe bool Take (WlBuffer? buffer)
        {
            if (buffer is null) {
                _heldContent?.Dispose ();
                _heldContent = null;
                return true;
            }

            if (_compositor.GpuBufferOf (buffer) is { } imported) {
                var described = new SKImageInfo (imported.Width, imported.Height, SKColorType.Bgra8888,
                    DrmFormat.IsOpaque (imported.Format) ? SKAlphaType.Opaque : SKAlphaType.Premul);
                // What cannot be read leaves the surface showing what it showed before.
                var holder = Holder (described);
                if (!imported.Read (holder))
                    Console.Error.WriteLine ("A buffer could not be read from the GPU.");
                    // Not left to the driver: see the same for shared memory below.
                    if (DrmFormat.IsOpaque (imported.Format))
                        MakeOpaque (new Span<uint> ((void*) holder.GetPixels (), holder.Width * holder.Height));
                    holder.NotifyPixelsChanged ();
                buffer.Release ();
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
                Holder (info);

                var row = access.Width * 4;
                var target = (byte*) _heldContent!.GetPixels ();
                for (var y = 0; y < access.Height; y++) {
                    var copy = new Span<byte> (target + y * _heldContent.RowBytes, row);
                    access.Pixels.Slice (y * access.Stride, row).CopyTo (copy);
                    // The fourth byte of XRGB means nothing, and is often zero. Skia would take it for alpha
                    // and leave a hole in the picture.
                    if (alpha == SKAlphaType.Opaque)
                        MakeOpaque (MemoryMarshal.Cast<byte, uint> (copy));
                }

                _heldContent.NotifyPixelsChanged ();
            }

            buffer.Release ();
            return true;
        }
    }
}
