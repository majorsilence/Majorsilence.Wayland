using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// A <c>zwlr_layer_surface_v1</c>: part of the desktop rather than a window, such as a wallpaper or a
    /// panel. It is fixed to edges of the screen, below or above the windows, on every workspace.
    /// </summary>
    internal sealed class LayerSurface : ISurfaceRole, IShown
    {
        private const uint AllAnchors = 15;

        private readonly Compositor _compositor;
        private readonly ZwlrLayerSurfaceV1 _resource;
        private readonly Queue<uint> _serials = new ();
        private State _pending;
        private bool _configured;
        // Nothing is said until the client's first commit has stated what it wants.
        private bool _committed;
        private bool _acknowledged;
        private SKSizeI _sent;

        public LayerSurface (Compositor compositor, ZwlrLayerSurfaceV1 resource, Surface surface, ZwlrLayerShellV1Layer layer)
        {
            _compositor = compositor;
            _resource = resource;
            Surface = surface;
            _pending.Layer = layer;
            Current = _pending;

            resource.SetSize += (width, height) => _pending.Size = new SKSizeI ((int) Math.Min (width, 16384), (int) Math.Min (height, 16384));
            resource.SetAnchor += anchor => {
                if ((uint) anchor > AllAnchors)
                    resource.PostError ((uint) ZwlrLayerSurfaceV1Error.InvalidAnchor, "There is no such anchor.");
                else
                    _pending.Anchor = anchor;
            };
            resource.SetExclusiveZone += zone => _pending.ExclusiveZone = zone;
            resource.SetMargin += (top, right, bottom, left) => _pending.Margin = (top, right, bottom, left);
            resource.SetKeyboardInteractivity += keyboard => _pending.Keyboard = keyboard;
            resource.SetLayer += value => _pending.Layer = value;
            resource.GetPopup += popup => compositor.Adopt (popup, this);
            resource.AckConfigure += serial => {
                if (!_serials.Contains (serial))
                    return;

                while (_serials.Dequeue () != serial) { }
                _acknowledged = true;
            };
            resource.Destroyed += () => {
                Unmap ();
                surface.Role = null;
                compositor.Remove (this);
            };
        }

        public Surface Surface { get; }

        /// <summary>What the last commit asked for.</summary>
        public State Current { get; private set; }

        /// <summary>Where the compositor has put it.</summary>
        public SKRectI Box { get; private set; }

        public bool IsMapped { get; private set; }

        public SKPointI Position => new (Box.Left, Box.Top);

        public SKPointI Origin => Position;

        public List<Popup> Children { get; } = new ();

        /// <summary>The screen it was asked for on; null leaves it to us.</summary>
        public Output? Asked { get; init; }

        /// <summary>The screen it is on.</summary>
        public Output Output => Asked ?? _compositor.PrimaryOutput;

        /// <summary>What the client called it, such as "panel".</summary>
        public string Name { get; init; } = string.Empty;

        private long _appeared;

        public void Draw (SKCanvas canvas)
        {
            // Only the desktop's own menus, whose shape is known to be a card filling the surface.
            if (!_compositor.Effects || Name is not ("launcher" or "session")) {
                Surface.Draw (canvas, Box.Left, Box.Top);
                return;
            }

            var box = SKRect.Create (Box.Left, Box.Top, Box.Width, Box.Height);
            var (restore, moving) = Effect.Arrive (canvas, _appeared, box, grow: 0, drop: 10);
            Effect.Shadow (canvas, box, 14, near: true);
            Surface.Draw (canvas, Box.Left, Box.Top);
            canvas.RestoreToCount (restore);
            if (moving)
                _compositor.ScheduleFrame ();
        }

        /// <summary>The screen it was for has gone: it is taken down, and the client told.</summary>
        public void Close ()
        {
            _closed = true;
            Unmap ();
            _resource.Closed ();
        }

        private bool _closed;

        public void Committed (bool attached)
        {
            if (_closed)
                return;

            var changed = !_pending.Equals (Current);
            _committed = true;
            Current = _pending;
            var (width, height) = (Current.Size.Width, Current.Size.Height);
            if ((width == 0 && !Current.Anchored (ZwlrLayerSurfaceV1Anchor.Left, ZwlrLayerSurfaceV1Anchor.Right))
                || (height == 0 && !Current.Anchored (ZwlrLayerSurfaceV1Anchor.Top, ZwlrLayerSurfaceV1Anchor.Bottom))) {
                _resource.PostError ((uint) ZwlrLayerSurfaceV1Error.InvalidSize, "A size of zero needs anchors at both ends.");
                return;
            }

            if (Surface.Content is null) {
                if (IsMapped) {
                    // Unmapped by the client: the handshake starts again.
                    (_committed, _configured, _acknowledged) = (false, false, false);
                    Unmap ();
                    _serials.Clear ();
                } else {
                    _compositor.Arrange ();
                }
            } else if (!_acknowledged) {
                _resource.PostError ((uint) ZwlrLayerSurfaceV1Error.InvalidSurfaceState, "A buffer was committed before a configure was acknowledged.");
            } else if (!IsMapped) {
                IsMapped = true;
                _appeared = System.Diagnostics.Stopwatch.GetTimestamp ();
                Surface.EnterOutput ();
                _compositor.Arrange ();
                _compositor.Seat.Refresh ();
            } else if (changed) {
                _compositor.Arrange ();
                _compositor.Seat.Refresh ();
            }
        }

        /// <summary>Puts it in its place, telling the client if the size it should be has changed.</summary>
        public void Place (SKRectI box)
        {
            Box = box;
            var size = new SKSizeI (box.Width, box.Height);
            if (!_committed || (_configured && size == _sent))
                return;

            var serial = _compositor.Server.NextSerial ();
            _serials.Enqueue (serial);
            (_configured, _sent) = (true, size);
            _resource.Configure (serial, (uint) size.Width, (uint) size.Height);
        }

        /// <summary>The surface itself has been destroyed.</summary>
        public void Gone ()
        {
            (_committed, IsMapped) = (false, false);
            while (Children.Count > 0)
                Children[^1].Dismiss ();
            _compositor.Remove (this);
        }

        private void Unmap ()
        {
            if (!IsMapped)
                return;

            IsMapped = false;
            while (Children.Count > 0)
                Children[^1].Dismiss ();
            Surface.LeaveOutput ();
            _compositor.Arrange ();
            _compositor.Seat.Refresh ();
        }

        public struct State
        {
            public ZwlrLayerShellV1Layer Layer;
            public ZwlrLayerSurfaceV1Anchor Anchor;
            public ZwlrLayerSurfaceV1KeyboardInteractivity Keyboard;
            public SKSizeI Size;
            public int ExclusiveZone;
            public (int Top, int Right, int Bottom, int Left) Margin;

            public readonly bool Anchored (ZwlrLayerSurfaceV1Anchor one, ZwlrLayerSurfaceV1Anchor other)
                => (Anchor & (one | other)) == (one | other);
        }
    }
}
