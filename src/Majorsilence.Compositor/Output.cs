using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    /// <summary>The one screen. Its size is in logical units.</summary>
    internal sealed class Output (int width, int height, int scale)
    {
        private int _width = width, _height = height;
        private readonly List<WlOutput> _resources = new ();
        // Those listening through xdg-output, with the wl_output each asked about.
        private readonly List<(ZxdgOutputV1 Extended, WlOutput Output)> _extended = new ();

        public int Width => _width;

        public int Height => _height;

        public int Scale => scale;

        private string _name = "HEADLESS-1";
        private int _refresh = 60;

        /// <summary>Says which monitor this is, before any client has asked.</summary>
        public void Describe (string name, int refresh) => (_name, _refresh) = (name, refresh);

        /// <summary>
        /// Another size, or another monitor. Those already listening hear of the size; the connector's name
        /// is given once, so they keep the one they heard.
        /// </summary>
        public void Resize (int width, int height)
        {
            (_width, _height) = (width, height);
            foreach (var (extended, _) in _extended)
                SendLogicalSize (extended);
            foreach (var resource in _resources) {
                SendMode (resource);
                resource.Done ();
            }
        }

        public IEnumerable<WlOutput> ResourcesOf (WaylandClient client) => _resources.Where (r => r.Client == client);

        public void Bind (WlOutput resource)
        {
            _resources.Add (resource);
            resource.Destroyed += () => _resources.Remove (resource);
            resource.Geometry (0, 0, 0, 0, WlOutputSubpixel.Unknown, "Majorsilence", _name, WlOutputTransform.Normal);
            SendMode (resource);
            resource.Scale (scale);
            resource.Name (_name);
            resource.Done ();
        }

        /// <summary>
        /// Describes the output in logical units (<c>xdg-output</c>), which screenshot and panel programs ask for.
        /// </summary>
        public void Extend (ZxdgOutputV1 extended, WlOutput resource)
        {
            _extended.Add ((extended, resource));
            extended.Destroyed += () => _extended.RemoveAll (e => e.Extended == extended);
            extended.LogicalPosition (0, 0);
            SendLogicalSize (extended);
            if (extended.Version >= 2) {
                extended.Name (_name);
                extended.Description (_name);
            }

            // Newer clients take the wl_output's "done" for this one too.
            if (extended.Version < 3)
                extended.Done ();
            else
                resource.Done ();
        }

        private void SendLogicalSize (ZxdgOutputV1 extended)
        {
            extended.LogicalSize (_width, _height);
            if (extended.Version < 3)
                extended.Done ();
        }

        private void SendMode (WlOutput resource)
            => resource.Mode (WlOutputMode.Current | WlOutputMode.Preferred, _width * scale, _height * scale, _refresh * 1000);
    }
}
