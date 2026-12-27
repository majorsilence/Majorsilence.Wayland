using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;
using Majorsilence.Compositor.XWayland;

namespace Majorsilence.Compositor
{
    // What the X server's windows need of the compositor.
    internal sealed partial class Compositor
    {
        /// <summary>The connection Xwayland draws over, which alone may say which X window a surface is.</summary>
        public WaylandClient? XWaylandClient { get; set; }

        /// <summary>Menus, tooltips and the like of X11 programs, oldest first.</summary>
        public List<X11Popup> XPopups { get; } = new ();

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
