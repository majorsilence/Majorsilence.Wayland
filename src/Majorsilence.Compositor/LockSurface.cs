using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>An <c>ext_session_lock_surface_v1</c>: what covers the output while the session is locked.</summary>
    internal sealed class LockSurface : ISurfaceRole, IShown
    {
        private readonly Compositor _compositor;
        private readonly Compositor.SessionLock _owner;
        private readonly ExtSessionLockSurfaceV1 _resource;
        private readonly Queue<(uint Serial, SKSizeI Size)> _sent = new ();
        private SKSizeI? _acknowledged;

        public LockSurface (Compositor compositor, Compositor.SessionLock owner, ExtSessionLockSurfaceV1 resource, Surface surface, Output output)
        {
            _compositor = compositor;
            _owner = owner;
            _resource = resource;
            Surface = surface;
            Output = output;

            resource.AckConfigure += serial => {
                if (_sent.All (s => s.Serial != serial)) {
                    resource.PostError ((uint) ExtSessionLockSurfaceV1Error.InvalidSerial, "No configure had that serial.");
                    return;
                }

                while (_sent.TryDequeue (out var sent)) {
                    _acknowledged = sent.Size;
                    if (sent.Serial == serial)
                        break;
                }
            };
            resource.Destroyed += () => {
                surface.Role = null;
                Gone ();
            };
        }

        public Surface Surface { get; }

        /// <summary>The screen it covers.</summary>
        public Output Output { get; }

        public bool IsMapped { get; private set; }

        public SKPointI Position => Output.Location;

        public SKPointI Origin => Position;

        public List<Popup> Children { get; } = new ();

        public void Draw (SKCanvas canvas) => Surface.Draw (canvas, Origin.X, Origin.Y);

        /// <summary>Tells the client the size to be: the output's.</summary>
        public void Configure ()
        {
            var serial = _compositor.Server.NextSerial ();
            var size = new SKSizeI (Output.Width, Output.Height);
            _sent.Enqueue ((serial, size));
            _resource.Configure (serial, (uint) size.Width, (uint) size.Height);
        }

        public void Committed (bool attached)
        {
            // Its screen has gone, and it with it.
            if (!_owner.Surfaces.Contains (this))
                return;

            if (_acknowledged is not { } size) {
                _resource.PostError ((uint) ExtSessionLockSurfaceV1Error.CommitBeforeFirstAck, "Committed before a configure was acknowledged.");
            } else if (Surface.Content is null) {
                _resource.PostError ((uint) ExtSessionLockSurfaceV1Error.NullBuffer, "A lock surface must keep its buffer.");
            } else if (new SKSizeI (Surface.Size.Width, Surface.Size.Height) != size) {
                _resource.PostError ((uint) ExtSessionLockSurfaceV1Error.DimensionsMismatch, "The buffer is not the size asked for.");
            } else if (!IsMapped) {
                IsMapped = true;
                Surface.EnterOutput ();
                _compositor.Seat.Refresh ();
                _compositor.ScheduleFrame ();
            }
        }

        /// <summary>The surface or its role is no more. The session stays as locked as it was.</summary>
        public void Gone ()
        {
            if (!_owner.Surfaces.Remove (this))
                return;

            IsMapped = false;
            _compositor.Seat.Refresh ();
            _compositor.ScheduleFrame ();
        }
    }
}
