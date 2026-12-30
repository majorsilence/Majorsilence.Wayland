using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;
using Majorsilence.Compositor.XWayland;

namespace Majorsilence.Compositor
{
    /// <summary>A drag that an X11 program has begun.</summary>
    internal interface IXDrag
    {
        void PointerMoved ();

        void Pressed ();

        void Released ();
    }

    // What the X server's windows need of the compositor.
    internal sealed partial class Compositor
    {
        /// <summary>The connection Xwayland draws over, which alone may say which X window a surface is.</summary>
        public WaylandClient? XWaylandClient { get; set; }

        /// <summary>Menus, tooltips and the like of X11 programs, oldest first.</summary>
        public List<X11Popup> XPopups { get; } = new ();

        /// <summary>Carries a drag into X11 windows, while the X server is running.</summary>
        public IXDragTarget? XDragTarget { get; set; }

        /// <summary>A drag an X11 program has in hand, which is told as the pointer moves and is pressed.</summary>
        public IXDrag? XDrag { get; set; }

        /// <summary>What is under a point, looking past what X11 programs place themselves: a drag's picture, say.</summary>
        public Surface? SurfaceUnderXDrag (double x, double y)
        {
            foreach (var item in Scene ().Reverse ()) {
                if (item is X11Popup)
                    continue;

                var origin = item.Origin;
                if (item.Surface.At ((int) Math.Floor (x - origin.X), (int) Math.Floor (y - origin.Y)) is { } hit)
                    return hit;
                if (item is Toplevel toplevel && toplevel.FrameAt (x, y).Part != FramePart.None)
                    return null;
            }

            return null;
        }

        private bool _sharpX11 = true;

        /// <summary>X11 programs are given the screen's own pixels, not stretched to its scale.</summary>
        public bool SharpX11 {
            get => _sharpX11;
            set {
                if (value == _sharpX11)
                    return;

                var before = XUnits;
                _sharpX11 = value;
                RescaleX11 (before);
            }
        }

        /// <summary>
        /// How many of the X server's units make one logical one. It has the same for all its screens: X11 programs
        /// are sharp on those with the main one's scale, and stretched on others.
        /// </summary>
        public double XUnits => _sharpX11 ? PrimaryOutput.Scale : 1;

        /// <summary>A screen's size for the X server: in pixels if X11 programs are sharp on it.</summary>
        public SKSizeI XSizeOf (Output output) => output.SizeIn (XUnits);

        /// <summary>The size of all the screens together, for the X server.</summary>
        public SKSizeI XDesktop => new (ToX (_outputs.Max (o => o.Bounds.Right)), ToX (_outputs.Max (o => o.Bounds.Bottom)));

        public int ToX (double logical) => (int) Math.Round (logical * XUnits, MidpointRounding.AwayFromZero);

        public int FromX (int units) => (int) Math.Round (units / XUnits, MidpointRounding.AwayFromZero);

        /// <summary>Raised when <see cref="XUnits"/> has changed, with what it was.</summary>
        public event Action<double>? XRescaled;

        private void RescaleX11 (double before)
        {
            if (before == XUnits)
                return;

            // Said again, as the X server is told in its own units.
            foreach (var output in _outputs)
                output.Resize (output.Width, output.Height, output.Pixels);
            foreach (var surface in _surfaces)
                if (surface.IsOnOutput && surface.Resource.Client == XWaylandClient)
                    surface.Resource.PreferredBufferScale (surface.PreferredScale);
            XRescaled?.Invoke (before);
            Seat.Refresh ();
            ScheduleFrame ();
        }

        /// <summary>A surface of the X server's has given its number.</summary>
        public event Action<Surface, ulong>? SurfaceSerial;

        private void BindXWaylandShell (XwaylandShellV1 shell)
        {
            if (shell.Client != XWaylandClient) {
                shell.PostError ((uint) XwaylandShellV1Error.Role, "This is for the X server.");
                return;
            }

            shell.GetXwaylandSurface += (created, wlSurface) => created.SetSerial += (low, high) => {
                if (Find (wlSurface) is { } surface)
                    SurfaceSerial?.Invoke (surface, low | (ulong) high << 32);
            };
        }
    }
}
