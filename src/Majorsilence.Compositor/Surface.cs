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
        // Who asked to hear when this content is seen: for the next commit, held back, and committed.
        private readonly List<WpPresentationFeedback> _pendingFeedback = new (), _heldFeedback = new (), _feedback = new ();
        private WlBuffer? _pendingBuffer;
        private bool _pendingAttach;
        private SKPointI _offset;
        private int _pendingScale = 1;
        private Region? _pendingInput;
        private Region? _input;
        // Committed but waiting for the parent: the newest content, if any was attached.
        private bool _held;
        private bool _heldAttach;
        private SurfaceContent? _heldContent;
        // What the client says differs from what it last committed, in its own units and in the buffer's pixels.
        private readonly List<SKRectI> _damage = new (), _bufferDamage = new ();
        private SurfaceContent? _spare;

        // What wp_viewport says of how the buffer is shown: a part of it, at a size of its own.
        private SKRect? _pendingSource, _source;
        private SKSizeI? _pendingDestination, _destination;

        public Surface (Compositor compositor, WlSurface resource)
        {
            _compositor = compositor;
            Resource = resource;
            Stack.Add (this);
            PendingStack.Add (this);
            resource.Attach += (buffer, x, y) => {
                // Newer clients say where with a request of its own.
                if (resource.Version < 5)
                    _offset = new SKPointI (x, y);
                _pendingBuffer = buffer;
                _pendingAttach = true;
            };
            resource.Damage += (x, y, width, height) => Differs (_damage, x, y, width, height);
            resource.DamageBuffer += (x, y, width, height) => Differs (_bufferDamage, x, y, width, height);
            resource.Offset += (x, y) => _offset = new SKPointI (x, y);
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

        /// <summary>How far the client has moved the surface since this was last asked, for those that follow it.</summary>
        public SKPointI TakeOffset ()
        {
            var offset = _offset;
            _offset = default;
            return offset;
        }

        public WlSurface Resource { get; }

        public ISurfaceRole? Role { get; set; }

        /// <summary>Raised when a commit takes effect, for state that other protocols keep with the surface.</summary>
        public event Action? Applied;

        /// <summary>The committed pixels, or null when the surface has no content.</summary>
        public SurfaceContent? Content { get; private set; }

        public int BufferScale { get; private set; } = 1;

        /// <summary>How many of the surface's own units make a logical one: 1, but for a sharp X11 program's.</summary>
        public double Units => Resource.Client == _compositor.XWaylandClient ? _compositor.XUnits : 1;

        /// <summary>
        /// Pixels to a logical unit, for what it draws: the finest of the screens it is on. Before it is on any,
        /// that of the one new windows open on.
        /// </summary>
        public double Scale => _outputs.Count > 0 ? _outputs.Max (o => o.Scale) : _compositor.OutputAt (_compositor.Seat.PointerPosition).Scale;

        /// <summary>The whole buffer scale to ask of it.</summary>
        public int PreferredScale => Units == 1 ? (int) Math.Ceiling (Scale) : 1;

        /// <summary>Tells the client the scale to draw at.</summary>
        public void TellScale ()
        {
            if (IsOnOutput)
                Resource.PreferredBufferScale (PreferredScale);
            if (FractionalScale is { IsDestroyed: false } fractional)
                fractional.PreferredScale ((uint) Math.Round (Scale * 120));
        }

        /// <summary>The size in logical units.</summary>
        public SKSizeI Size {
            get {
                if (Content is null)
                    return default;

                var size = _destination
                    ?? (_source is { } source ? new SKSizeI ((int) source.Width, (int) source.Height)
                        : new SKSizeI (Content.Width / BufferScale, Content.Height / BufferScale));
                var units = Units;
                return units == 1 ? size : new SKSizeI (Logical (size.Width), Logical (size.Height));

                int Logical (int own) => Math.Max (1, (int) Math.Round (own / units, MidpointRounding.AwayFromZero));
            }
        }

        public WpViewport? Viewport { get; set; }

        public WpFractionalScaleV1? FractionalScale { get; set; }

        /// <summary>The part of the buffer to show, from the next commit; null for all of it.</summary>
        public void SetSource (SKRect? source) => _pendingSource = source;

        /// <summary>The size to show it at, from the next commit; null for its own.</summary>
        public void SetDestination (SKSizeI? destination) => _pendingDestination = destination;

        public bool HasBuffer => Content is not null || (_pendingAttach && _pendingBuffer is not null);

        private List<Output> _outputs = new ();

        /// <summary>The screens it is on, as the client has been told.</summary>
        public IReadOnlyList<Output> Outputs => _outputs;

        public bool IsOnOutput { get; private set; }

        /// <summary>This surface and its subsurfaces, bottom first.</summary>
        public List<Surface> Stack { get; } = new ();

        /// <summary>The order the next commit puts them in.</summary>
        public List<Surface> PendingStack { get; } = new ();

        /// <summary>The surface at the top of the tree this one is in.</summary>
        public Surface Root => Role is Subsurface { Parent: { } parent } ? parent.Root : this;

        /// <summary>Whether a point of the surface is one it takes the pointer at.</summary>
        public bool TakesInput (int x, int y)
            => x >= 0 && y >= 0 && x < Size.Width && y < Size.Height && (_input?.Contains ((int) (x * Units), (int) (y * Units)) ?? true);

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
            FollowOutputs ();
            EnterChildren ();
        }

        /// <summary>Tells the client which screens it has come onto and gone off since it was last told.</summary>
        public void FollowOutputs ()
        {
            if (!IsOnOutput)
                return;

            var now = _compositor.OutputsUnder (this);
            if (now.SequenceEqual (_outputs))
                return;

            var before = _outputs;
            _outputs = now;
            foreach (var output in now.Except (before))
                foreach (var resource in output.ResourcesOf (Resource.Client))
                    Resource.Enter (resource);
            // After entering the next, so that it is never on none in between.
            Leave (before.Except (now));
            TellScale ();
        }

        private void Leave (IEnumerable<Output> outputs)
        {
            if (Resource.IsDestroyed || Resource.Client.IsDisconnected)
                return;

            foreach (var output in outputs)
                foreach (var resource in output.ResourcesOf (Resource.Client))
                    Resource.Leave (resource);
        }

        public void LeaveOutput ()
        {
            IsOnOutput = false;
            Leave (_outputs);
            _outputs = new ();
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
                    DrawContent (canvas, x, y);
                } else if (surface.Role is Subsurface child) {
                    surface.Draw (canvas, x + child.Position.X, y + child.Position.Y);
                }
            }
        }

        /// <summary>Its own pixels hide whatever is under them.</summary>
        public bool IsOpaque => Content is { IsOpaque: true };

        private void DrawContent (SKCanvas canvas, int x, int y)
        {
            var size = Size;
            var from = _source is { } source
                ? new SKRect (source.Left * BufferScale, source.Top * BufferScale, source.Right * BufferScale, source.Bottom * BufferScale)
                : SKRect.Create (Content!.Width, Content.Height);
            var output = _compositor.Drawn;
            var scale = (float) output.Scale;
            var to = SKRect.Create (x, y, size.Width, size.Height);
            var (across, down) = (size.Width * scale / from.Width, size.Height * scale / from.Height);
            // A buffer made for this scale goes onto the screen pixel for pixel: a fraction of a pixel out,
            // and all its text would be blurred.
            // A sharp X11 program's buffer is made of the screen's pixels, whatever its logical size rounds to.
            var exact = Units == output.Scale && Units != 1 && _destination is null
                || MathF.Abs (size.Width * scale - from.Width) <= 1 && MathF.Abs (size.Height * scale - from.Height) <= 1;
            if (exact)
                to = SKRect.Create (Whole (x, output.Location.X), Whole (y, output.Location.Y), from.Width / scale, from.Height / scale);
            var sharp = !_compositor.DrawingSmall && (exact || (across == MathF.Floor (across) && down == MathF.Floor (down)));
            Content!.Draw (canvas, from, to, sharp ? SKSamplingOptions.Default : new SKSamplingOptions (SKFilterMode.Linear), _compositor.Renderer);

            // Where the nearest whole pixel begins, counted from the screen's own edge.
            float Whole (int at, int edge) => MathF.Round ((at - edge) * scale, MidpointRounding.AwayFromZero) / scale + edge;
        }

        /// <summary>The client wants to hear when what it commits next is on the screen.</summary>
        public void Feedback (WpPresentationFeedback feedback) => _pendingFeedback.Add (feedback);

        /// <summary>What is committed is on its way to the screen: whoever asked about it is now waiting.</summary>
        public void TakeFeedback (List<WpPresentationFeedback> into)
        {
            into.AddRange (_feedback);
            _feedback.Clear ();
        }

        private static void Discard (List<WpPresentationFeedback> feedback)
        {
            foreach (var one in feedback)
                if (!one.IsDestroyed && !one.Client.IsDisconnected)
                    one.Discarded ();
            feedback.Clear ();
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
            var before = Looks;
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
            (_source, _destination) = (_pendingSource, _pendingDestination);
            if (Content is not null && _source is null && _destination is null && (Content.Width % BufferScale != 0 || Content.Height % BufferScale != 0)) {
                Resource.PostError ((uint) WlSurfaceError.InvalidSize, "The buffer size is not a multiple of the buffer scale.");
                return;
            }

            if (Content is not null && _source is { } shown) {
                if (shown.Right * BufferScale > Content.Width || shown.Bottom * BufferScale > Content.Height) {
                    Viewport?.PostError ((uint) WpViewportError.OutOfBuffer, "The source rectangle is not within the buffer.");
                    return;
                }

                if (_destination is null && (shown.Width != MathF.Floor (shown.Width) || shown.Height != MathF.Floor (shown.Height))) {
                    Viewport?.PostError ((uint) WpViewportError.BadSize, "Without a destination, the source must be a whole size.");
                    return;
                }
            }

            _input = _pendingInput;
            // What was never shown, and now never will be: a commit without a new picture replaces nothing.
            if (attached)
                Discard (_feedback);
            _feedback.AddRange (_heldFeedback);
            _heldFeedback.Clear ();
            _callbacks.AddRange (_heldCallbacks);
            _heldCallbacks.Clear ();
            var restacked = !Stack.SequenceEqual (PendingStack);
            Stack.Clear ();
            Stack.AddRange (PendingStack);
            Applied?.Invoke ();
            Role?.Committed (attached);

            foreach (var surface in Stack)
                if (surface != this && surface.Role is Subsurface child)
                    child.ParentApplied ();
            if (IsOnOutput)
                EnterChildren ();
            if (restacked || Looks != before)
                _compositor.ScheduleFrame ();
            else if (attached && Content is not null)
                _compositor.ContentChanged (this, Changed ());
            else
                _compositor.Wake ();
            _damage.Clear ();
            _bufferDamage.Clear ();
        }

        // Everything about how it is shown, but for its pixels.
        private (bool, SKSizeI, SKRect?, SKSizeI?, int, SKPointI, SKRectI?) Looks
            => (Content is not null, Size, _source, _destination, BufferScale, _compositor.OriginOf (this), (Root.Role as IWindowRole)?.Window is Toplevel window ? window.Bounds : null);

        private static void Differs (List<SKRectI> parts, int x, int y, int width, int height)
        {
            // Many ask for as much as the numbers will hold, to mean all of it.
            var part = new SKRectI (Math.Clamp (x, 0, MaxSize), Math.Clamp (y, 0, MaxSize),
                (int) Math.Clamp ((long) x + width, 0, MaxSize), (int) Math.Clamp ((long) y + height, 0, MaxSize));
            if (part.Width <= 0 || part.Height <= 0)
                return;

            // A bound on what a client can make us keep.
            if (parts.Count == 16) {
                foreach (var other in parts)
                    part.Union (other);
                parts.Clear ();
            }

            parts.Add (part);
        }

        // What differs in the picture just committed, in logical units from the top left.
        private List<SKRect> Changed ()
        {
            var size = Size;
            var whole = SKRect.Create (size.Width, size.Height);
            // Some clients say nothing, and mean all of it.
            if (_source is not null || _damage.Count + _bufferDamage.Count == 0)
                return [whole];

            var (across, down) = ((float) size.Width / Content!.Width, (float) size.Height / Content.Height);
            // Stretched, a pixel is smoothed into its neighbours.
            var (wide, high) = (across * BufferScale > 1 ? across : 0, down * BufferScale > 1 ? down : 0);
            var units = (float) Units;
            var parts = new List<SKRect> ();
            foreach (var part in _bufferDamage)
                parts.Add (SKRect.Intersect (whole, new SKRect (part.Left * across - wide, part.Top * down - high, part.Right * across + wide, part.Bottom * down + high)));
            foreach (var part in _damage)
                parts.Add (SKRect.Intersect (whole, new SKRect (part.Left / units - wide, part.Top / units - high, part.Right / units + wide, part.Bottom / units + high)));
            return parts;
        }

        public void Dispose ()
        {
            Discard (_pendingFeedback);
            Discard (_heldFeedback);
            Discard (_feedback);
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
                if (!Take (buffer, out var taken))
                    return;
                _heldAttach |= taken;
            }

            _heldCallbacks.AddRange (_pendingCallbacks);
            _pendingCallbacks.Clear ();
            // A held picture that another replaces is never seen.
            if (_held && buffer is not null)
                Discard (_heldFeedback);
            _heldFeedback.AddRange (_pendingFeedback);
            _pendingFeedback.Clear ();
            _held = true;
            if (Role is not Subsurface { IsSynchronized: true })
                ApplyHeld ();
        }

        // Whether nothing shows through any of them.
        private static bool AllOpaque (ReadOnlySpan<uint> pixels)
        {
            const uint Alpha = 0xff000000;
            var vectors = MemoryMarshal.Cast<uint, Vector<uint>> (pixels);
            var all = new Vector<uint> (Alpha);
            foreach (var vector in vectors)
                all &= vector;
            var rest = Alpha;
            foreach (var pixel in pixels[(vectors.Length * Vector<uint>.Count)..])
                rest &= pixel;
            return all == new Vector<uint> (Alpha) && rest == Alpha;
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

        // Where the next buffer goes, reusing the memory of an earlier one.
        private SurfaceContent Holder ()
        {
            if (_heldContent is null)
                (_heldContent, _spare) = (_spare ?? new SurfaceContent (), null);
            return _heldContent;
        }

        // What cannot be taken leaves the surface showing what it showed before.
        private unsafe bool TakeFromGpu (IGpuBuffer imported)
        {
            if (_compositor.Renderer is { } renderer) {
                // Copied on the card, so that the client can have its buffer back.
                if (renderer.Copy (imported) is { } texture) {
                    Holder ().Adopt (texture);
                    return true;
                }

                Console.Error.WriteLine ("A buffer could not be copied on the GPU.");
                return false;
            }

            var opaque = DrmFormat.IsOpaque (imported.Format);
            var holder = Holder ();
            var memory = holder.Memory (new SKImageInfo (imported.Width, imported.Height, SKColorType.Bgra8888,
                opaque ? SKAlphaType.Opaque : SKAlphaType.Premul));
            if (!imported.Read (memory))
                Console.Error.WriteLine ("A buffer could not be read from the GPU.");
            // Not left to the driver: see the same for shared memory below.
            if (opaque)
                MakeOpaque (new Span<uint> ((void*) memory.GetPixels (), memory.Width * memory.Height));
            holder.Written (opaque);
            return true;
        }

        // Copies a newly attached buffer. False if the client is being disconnected over it; taken is false
        // if there is nothing new to show.
        private unsafe bool Take (WlBuffer? buffer, out bool taken)
        {
            taken = true;
            if (buffer is null) {
                _heldContent?.Dispose ();
                _heldContent = null;
                return true;
            }

            if (_compositor.GpuBufferOf (buffer) is { } imported) {
                taken = TakeFromGpu (imported);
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
                var holder = Holder ();
                var memory = holder.Memory (info);

                var row = access.Width * 4;
                var target = (byte*) memory.GetPixels ();
                // Most windows are, whatever format they come in, and then hide what is under them.
                var opaque = true;
                for (var y = 0; y < access.Height; y++) {
                    var copy = new Span<byte> (target + y * memory.RowBytes, row);
                    access.Pixels.Slice (y * access.Stride, row).CopyTo (copy);
                    // The fourth byte of XRGB means nothing, and is often zero. Skia would take it for alpha
                    // and leave a hole in the picture.
                    if (alpha == SKAlphaType.Opaque)
                        MakeOpaque (MemoryMarshal.Cast<byte, uint> (copy));
                    else
                        opaque = opaque && AllOpaque (MemoryMarshal.Cast<byte, uint> (copy));
                }

                holder.Written (opaque);
            }

            buffer.Release ();
            return true;
        }
    }
}
