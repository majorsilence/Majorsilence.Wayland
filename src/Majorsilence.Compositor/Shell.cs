using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>One client's <c>xdg_wm_base</c>, which turns surfaces into windows and popups.</summary>
    internal sealed class Shell
    {
        private readonly Compositor _compositor;
        private readonly XdgWmBase _resource;
        private readonly Dictionary<XdgSurface, ShellSurface> _surfaces = new ();
        private readonly Dictionary<XdgPositioner, Positioner> _positioners = new ();

        public Shell (Compositor compositor, XdgWmBase resource)
        {
            _compositor = compositor;
            _resource = resource;
            resource.CreatePositioner += created => {
                _positioners[created] = new Positioner (created);
                created.Destroyed += () => _positioners.Remove (created);
            };
            resource.GetXdgSurface += Create;
            resource.DestroyRequest += () => {
                if (_surfaces.Count > 0)
                    resource.PostError ((uint) XdgWmBaseError.DefunctSurfaces, "xdg_surfaces still exist.");
            };
        }

        public void Error (XdgWmBaseError error, string message) => _resource.PostError ((uint) error, message);

        public ShellSurface? Find (XdgSurface resource) => _surfaces.GetValueOrDefault (resource);

        public Positioner Find (XdgPositioner resource) => _positioners[resource];

        private void Create (XdgSurface created, WlSurface wlSurface)
        {
            var surface = _compositor.Find (wlSurface)!;
            if (surface.Role is not null) {
                Error (XdgWmBaseError.Role, "The surface already has a role.");
                return;
            }

            if (surface.HasBuffer) {
                Error (XdgWmBaseError.InvalidSurfaceState, "The surface already has a buffer.");
                return;
            }

            var shellSurface = new ShellSurface (_compositor, this, created, surface);
            _surfaces[created] = shellSurface;
            surface.Role = shellSurface;
            created.Destroyed += () => {
                _surfaces.Remove (created);
                shellSurface.Removed ();
            };
        }
    }

    /// <summary>Something with a place on screen, which popups can hang from.</summary>
    internal interface IShown
    {
        Surface Surface { get; }

        SKPointI Position { get; }

        /// <summary>Where the top left of its surface is on the output.</summary>
        SKPointI Origin { get; }

        /// <summary>Its popups that are on screen.</summary>
        List<Popup> Children { get; }

        void Draw (SKCanvas canvas);
    }

    /// <summary>A surface role that is a window, or a popup of one.</summary>
    internal interface IWindowRole : ISurfaceRole
    {
        ShellWindow? Window { get; }
    }

    /// <summary>A window or a popup.</summary>
    internal abstract class ShellWindow : IShown
    {
        public abstract Surface Surface { get; }

        /// <summary>The part of the surface that is the window, without shadows and the like.</summary>
        public abstract SKRectI Geometry { get; }

        /// <summary>True once the client can be told how to be.</summary>
        public abstract bool IsConfigured { get; }

        /// <summary>Where the top left of its window geometry is on the output.</summary>
        public abstract SKPointI Position { get; }

        /// <summary>Where the top left of its surface is on the output.</summary>
        public SKPointI Origin => new (Position.X - Geometry.Left, Position.Y - Geometry.Top);

        /// <summary>Its popups that are on screen.</summary>
        public List<Popup> Children { get; } = new ();

        public virtual void Draw (SKCanvas canvas)
        {
            Surface.Draw (canvas, Origin.X, Origin.Y);
        }

        /// <summary>Tells the client the size and state it is to be in.</summary>
        public virtual void Configure () => ConfigureRole ();

        /// <summary>Takes it off screen, with everything that hangs from it.</summary>
        public void Unmap ()
        {
            while (Children.Count > 0)
                Children[^1].Dismiss ();
            Surface.LeaveOutput ();
            Forget ();
        }

        public abstract void Map ();

        protected abstract void ConfigureRole ();

        protected abstract void Forget ();
    }

    /// <summary>An <c>xdg_surface</c>: the configure handshake, shared by both roles.</summary>
    internal sealed class ShellSurface : IWindowRole
    {
        private readonly Compositor _compositor;
        private readonly XdgSurface _resource;
        private readonly Queue<uint> _serials = new ();
        private ShellWindow? _window;
        private SKRectI? _pendingGeometry;
        private SKRectI? _geometry;
        private bool _configureSent;
        private bool _acknowledged;
        private bool _mapped;

        public ShellSurface (Compositor compositor, Shell shell, XdgSurface resource, Surface surface)
        {
            _compositor = compositor;
            _resource = resource;
            Shell = shell;
            Surface = surface;

            resource.GetToplevel += created => {
                if (Claim (created.Destroy))
                    {
                        var window = new XdgWindow (_compositor, this, created);
                        Attach (window, created);
                        _compositor.Register (created, window);
                    }
            };
            resource.GetPopup += (created, parent, positioner) => {
                if (!Claim (created.Destroy))
                    return;

                ShellWindow? owner = null;
                if (parent is not null && (owner = shell.Find (parent)?._window) is null) {
                    shell.Error (XdgWmBaseError.InvalidPopupParent, "A popup needs a parent window.");
                    return;
                }

                var rules = shell.Find (positioner);
                if (!rules.IsComplete) {
                    shell.Error (XdgWmBaseError.InvalidPositioner, "The positioner lacks a size or an anchor rectangle.");
                    return;
                }

                var popup = new Popup (_compositor, this, created, owner, rules);
                Attach (popup, created);
                // Without one, another protocol is expected to name it.
                if (owner is null)
                    _compositor.AwaitParent (created, popup.Adopt);
            };
            resource.SetWindowGeometry += (x, y, width, height) => {
                if (width <= 0 || height <= 0)
                    resource.PostError ((uint) XdgSurfaceError.InvalidSize, "The window geometry is empty.");
                else
                    _pendingGeometry = SKRectI.Create (x, y, width, height);
            };
            resource.AckConfigure += serial => {
                // Acknowledging one also acknowledges those before it.
                if (!_serials.Contains (serial)) {
                    resource.PostError ((uint) XdgSurfaceError.InvalidSerial, "No configure with that serial is outstanding.");
                    return;
                }

                while (_serials.Dequeue () != serial) { }
                _acknowledged = true;
            };
            resource.DestroyRequest += () => {
                if (_window is not null)
                    resource.PostError ((uint) XdgSurfaceError.DefunctRoleObject, "The role object must be destroyed first.");
            };
        }

        /// <summary>True once the handshake is under way.</summary>
        public bool IsConfigured => _configureSent;

        public Shell Shell { get; }

        public Surface Surface { get; }

        /// <summary>The window or popup it has become.</summary>
        public ShellWindow? Window => _window;

        /// <summary>The part of the surface that is the window, without shadows and the like.</summary>
        public SKRectI Geometry => _geometry ?? SKRectI.Create (Surface.Size.Width, Surface.Size.Height);

        public void SendConfigure ()
        {
            var serial = _compositor.Server.NextSerial ();
            _serials.Enqueue (serial);
            _configureSent = true;
            _resource.Configure (serial);
        }

        public void Committed (bool attached)
        {
            _geometry = _pendingGeometry ?? _geometry;
            if (_window is null)
                return;

            if (_window is Popup { Parent: null }) {
                _resource.PostError ((uint) XdgSurfaceError.NotConstructed, "The popup has no parent.");
                return;
            }

            if (Surface.Content is null) {
                if (_mapped) {
                    // Unmapped by the client: the handshake starts again.
                    Reset ();
                    _window.Unmap ();
                } else if (!_configureSent) {
                    _window.Configure ();
                }
            } else if (!_acknowledged) {
                _resource.PostError ((uint) XdgSurfaceError.UnconfiguredBuffer, "A buffer was committed before a configure was acknowledged.");
            } else if (!_mapped) {
                _mapped = true;
                _window.Map ();
            }
        }

        /// <summary>The role object has gone.</summary>
        public void Detach ()
        {
            _window?.Unmap ();
            _window = null;
            Reset ();
        }

        // The xdg_surface itself has gone.
        public void Removed ()
        {
            Detach ();
            Surface.Role = null;
        }

        private bool Claim (Action refuse)
        {
            if (_window is null)
                return true;

            _resource.PostError ((uint) XdgSurfaceError.AlreadyConstructed, "The xdg_surface already has a role object.");
            refuse ();
            return false;
        }

        private void Attach (ShellWindow window, Wayland.Server.WaylandResource role)
        {
            _window = window;
            role.Destroyed += Detach;
        }

        private void Reset ()
        {
            _mapped = false;
            _configureSent = false;
            _acknowledged = false;
            _serials.Clear ();
        }
    }
}
