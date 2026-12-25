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

        public IEnumerable<WlOutput> ResourcesOf (WaylandClient client) => _resources.Where (r => r.Client == client);

        public void Bind (WlOutput resource)
        {
            _resources.Add (resource);
            resource.Destroyed += () => _resources.Remove (resource);
            resource.Geometry (0, 0, 0, 0, WlOutputSubpixel.Unknown, "Majorsilence", "Headless", WlOutputTransform.Normal);
            resource.Mode (WlOutputMode.Current | WlOutputMode.Preferred, width * scale, height * scale, 60000);
            resource.Scale (scale);
            resource.Name ("HEADLESS-1");
            resource.Done ();
        }
    }
}
