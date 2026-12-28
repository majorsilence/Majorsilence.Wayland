using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;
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
