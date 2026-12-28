using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>An <c>xdg_popup</c>: a menu or the like, placed against its parent.</summary>
    internal sealed class Popup : ShellWindow
    {
        private readonly Compositor _compositor;
        private readonly XdgPopup _resource;
        private readonly ShellSurface _shell;
        private SKRectI _area;
        private bool _dismissed;
        // As they stood when it was made, for a parent named later.
        private readonly Positioner _rules;

        public Popup (Compositor compositor, ShellSurface shellSurface, XdgPopup resource, IShown? parent, Positioner positioner)
        {
            _shell = shellSurface;
            _compositor = compositor;
            _resource = resource;
            Parent = parent;
            _rules = positioner;
            if (parent is not null)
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

        public override Surface Surface => _shell.Surface;

        public override SKRectI Geometry => _shell.Geometry;

        public override bool IsConfigured => _shell.IsConfigured;

        public override void Configure ()
        {
            base.Configure ();
            _shell.SendConfigure ();
        }

        public IShown? Parent { get; private set; }

        public void Adopt (IShown parent)
        {
            Parent = parent;
            _area = Place (_rules);
        }

        /// <summary>Whether it takes input for itself, as a menu does.</summary>
        public bool Grabbed { get; private set; }

        /// <summary>Where it is, relative to its parent's window geometry.</summary>
        public SKRectI Area => _area;

        public override SKPointI Position => new ((Parent?.Position.X ?? 0) + _area.Left, (Parent?.Position.Y ?? 0) + _area.Top);

        public override void Map ()
        {
            if (_dismissed || Parent is null)
                return;

            var parentShown = Parent switch {
                Toplevel window => _compositor.Toplevels.Contains (window),
                Popup popup => _compositor.Popups.Contains (popup),
                LayerSurface layer => layer.IsMapped,
                _ => false
            };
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
            Parent?.Children.Remove (this);
            if (_compositor.Popups.Remove (this)) {
                _compositor.Seat.Refresh ();
                _compositor.ScheduleFrame ();
            }
        }

        private SKRectI Place (Positioner positioner)
        {
            var origin = Parent!.Position;
            // The screen its parent is on, as the parent sees it.
            var output = _compositor.OutputAt (origin).Bounds;
            output.Offset (-origin.X, -origin.Y);
            return positioner.Place (output);
        }
    }
}
