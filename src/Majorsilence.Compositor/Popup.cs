using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>An <c>xdg_popup</c>: a menu or the like, placed against its parent.</summary>
    internal sealed class Popup : ShellWindow
    {
        private readonly Compositor _compositor;
        private readonly XdgPopup _resource;
        private SKRectI _area;
        private bool _dismissed;

        public Popup (Compositor compositor, ShellSurface shellSurface, XdgPopup resource, ShellWindow parent, Positioner positioner)
            : base (shellSurface)
        {
            _compositor = compositor;
            _resource = resource;
            Parent = parent;
            _area = Place (positioner);
            resource.Grab += (_, serial) => {
                // Only in answer to a press, or anything could take the input at any time.
                if (compositor.Seat.IsPress (serial))
                    Grabbed = true;
                else
                    Dismiss ();
            };
            resource.Reposition += (rules, token) => {
                _area = Place (shellSurface.Shell.Find (rules));
                resource.Repositioned (token);
                Configure ();
                compositor.ScheduleFrame ();
            };
            resource.DestroyRequest += () => {
                if (Children.Count > 0)
                    shellSurface.Shell.Error (XdgWmBaseError.NotTheTopmostPopup, "Popups must be destroyed newest first.");
            };
        }

        public ShellWindow Parent { get; }

        /// <summary>Whether it takes input for itself, as a menu does.</summary>
        public bool Grabbed { get; private set; }

        /// <summary>Where it is, relative to its parent's window geometry.</summary>
        public SKRectI Area => _area;

        public override SKPointI Position => new (Parent.Position.X + _area.Left, Parent.Position.Y + _area.Top);

        public override void Map ()
        {
            if (_dismissed)
                return;

            var parentShown = Parent is Toplevel window ? _compositor.Toplevels.Contains (window) : _compositor.Popups.Contains ((Popup) Parent);
            if (!parentShown) {
                Dismiss ();
                return;
            }

            Parent.Children.Add (this);
            _compositor.Popups.Add (this);
            Surface.EnterOutput ();
            _compositor.Seat.Refresh ();
            _compositor.ScheduleFrame ();
        }

        /// <summary>Takes it down and tells the client, which is expected to destroy it.</summary>
        public void Dismiss ()
        {
            _dismissed = true;
            Unmap ();
            _resource.PopupDone ();
        }

        protected override void ConfigureRole ()
            => _resource.Configure (_area.Left, _area.Top, _area.Width, _area.Height);

        protected override void Forget ()
        {
            Parent.Children.Remove (this);
            if (_compositor.Popups.Remove (this)) {
                _compositor.Seat.Refresh ();
                _compositor.ScheduleFrame ();
            }
        }

        private SKRectI Place (Positioner positioner)
        {
            var origin = Parent.Position;
            var output = SKRectI.Create (-origin.X, -origin.Y, _compositor.Output.Width, _compositor.Output.Height);
            return positioner.Place (output);
        }
    }
}
