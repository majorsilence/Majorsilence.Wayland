using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>A surface drawn as part of another, such as a video or a title bar.</summary>
    internal sealed class Subsurface : ISurfaceRole
    {
        private readonly Compositor _compositor;
        private readonly Surface _surface;
        private SKPointI _pendingPosition;
        private bool _synchronized = true;

        public Subsurface (Compositor compositor, WlSubsurface resource, Surface surface, Surface parent)
        {
            _compositor = compositor;
            _surface = surface;
            Parent = parent;
            parent.PendingStack.Add (surface);

            resource.SetPosition += (x, y) => _pendingPosition = new SKPointI (x, y);
            resource.PlaceAbove += sibling => Place (resource, sibling, 1);
            resource.PlaceBelow += sibling => Place (resource, sibling, 0);
            resource.SetSync += () => _synchronized = true;
            resource.SetDesync += () => {
                _synchronized = false;
                if (!IsSynchronized)
                    surface.ApplyHeld ();
            };
            resource.Destroyed += Remove;
        }

        /// <summary>Null once the two have been parted.</summary>
        public Surface? Parent { get; private set; }

        /// <summary>Relative to the parent.</summary>
        public SKPointI Position { get; private set; }

        /// <summary>A subsurface of a synchronized one is synchronized too.</summary>
        public bool IsSynchronized => _synchronized || Parent?.Role is Subsurface { IsSynchronized: true };

        public void Committed (bool attached)
        {
            if (Parent is { IsOnOutput: true } && _surface.Content is not null && !_surface.IsOnOutput)
                _surface.EnterOutput ();
        }

        /// <summary>The parent's state took effect, and with it anything waiting here.</summary>
        public void ParentApplied ()
        {
            Position = _pendingPosition;
            _surface.ApplyHeld ();
        }

        /// <summary>Parts it from its parent. It is no longer shown.</summary>
        public void Remove ()
        {
            if (Parent is not { } parent)
                return;

            parent.PendingStack.Remove (_surface);
            parent.Stack.Remove (_surface);
            Parent = null;
            _surface.LeaveOutput ();
            // The surface keeps the role, and may be given a parent again.
            _surface.Role = null;
            _compositor.ScheduleFrame ();
        }

        private void Place (WlSubsurface resource, WlSurface sibling, int after)
        {
            var other = _compositor.Find (sibling);
            var order = Parent?.PendingStack;
            if (order is null || other is null || other == _surface || !order.Contains (other)) {
                resource.PostError ((uint) WlSubsurfaceError.BadSurface, "That is not a sibling or the parent.");
                return;
            }

            order.Remove (_surface);
            order.Insert (order.IndexOf (other) + after, _surface);
        }
    }
}
