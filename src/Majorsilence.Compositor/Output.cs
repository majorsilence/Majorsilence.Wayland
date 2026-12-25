using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    /// <summary>The one screen. Its size is in logical units.</summary>
    internal sealed class Output (int width, int height, int scale)
    {
        private readonly List<WlOutput> _resources = new ();

        public int Width => width;

        public int Height => height;

        public int Scale => scale;

        private string _name = "HEADLESS-1";
        private int _refresh = 60;

        /// <summary>Says which monitor this is, before any client has asked.</summary>
        public void Describe (string name, int refresh) => (_name, _refresh) = (name, refresh);

        public IEnumerable<WlOutput> ResourcesOf (WaylandClient client) => _resources.Where (r => r.Client == client);

        public void Bind (WlOutput resource)
        {
            _resources.Add (resource);
            resource.Destroyed += () => _resources.Remove (resource);
            resource.Geometry (0, 0, 0, 0, WlOutputSubpixel.Unknown, "Majorsilence", _name, WlOutputTransform.Normal);
            resource.Mode (WlOutputMode.Current | WlOutputMode.Preferred, width * scale, height * scale, _refresh * 1000);
            resource.Scale (scale);
            resource.Name (_name);
            resource.Done ();
        }
    }
}
