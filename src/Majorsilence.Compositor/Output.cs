using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// A screen. Its place and size are in logical units; <see cref="Scale"/> says how many pixels one of those
    /// is, and need not be a whole number.
    /// </summary>
    internal sealed class Output (int width, int height, double scale, SKSizeI pixels)
    {
        private int _width = width, _height = height;
        private SKSizeI _pixels = pixels;
        private readonly List<WlOutput> _resources = new ();
        // Those listening through xdg-output, with the wl_output each asked about.
        private readonly List<(ZxdgOutputV1 Extended, WlOutput Output)> _extended = new ();

        /// <summary>Where its top left corner lies among the screens.</summary>
        public SKPointI Location { get; private set; }

        /// <summary>What is on it, as of the last frame; made when first wanted. Drawing on the GPU, that may be never.</summary>
        public SKBitmap? Picture { get; private set; }

        /// <summary>There is something newer to show than <see cref="Picture"/>.</summary>
        public bool Stale { get; set; } = true;

        /// <summary>What of <see cref="Picture"/> is out of date. Only kept up where it is drawn in memory.</summary>
        public Damage Damage { get; set; } = new ();

        /// <summary>The pointer may have moved or changed since the picture was drawn.</summary>
        public bool PointerChanged { get; set; }

        /// <summary>Where the pointer is in the picture, in pixels; empty if it is not.</summary>
        public SKRectI Pointer { get; set; }

        /// <summary>The pixels that an area of the desktop touches, and some more around them.</summary>
        public SKRectI PixelsOf (SKRect area, int margin)
        {
            var scale = (float) Scale;
            return new SKRectI (
                (int) MathF.Floor ((area.Left - Location.X) * scale) - margin, (int) MathF.Floor ((area.Top - Location.Y) * scale) - margin,
                (int) MathF.Ceiling ((area.Right - Location.X) * scale) + margin, (int) MathF.Ceiling ((area.Bottom - Location.Y) * scale) + margin);
        }

        /// <summary>Who is waiting to hear that what was sent to this screen is on it.</summary>
        public List<WpPresentationFeedback> InFlight { get; } = new ();

        /// <summary>A picture to draw on, of its size in pixels.</summary>
        public SKBitmap TakePicture ()
        {
            if (Picture is null || Picture.Width != _pixels.Width || Picture.Height != _pixels.Height) {
                Picture?.Dispose ();
                (Picture, Stale) = (Compositor.NewPicture (_pixels), true);
            }

            return Picture;
        }

        public void DropPicture ()
        {
            Picture?.Dispose ();
            (Picture, Stale) = (null, true);
        }

        /// <summary>What offers it to clients, once it is offered.</summary>
        public WaylandGlobal? Global { get; set; }

        /// <summary>The part of the desktop it shows.</summary>
        public SKRectI Bounds => SKRectI.Create (Location.X, Location.Y, _width, _height);

        /// <summary>What panels leave of it.</summary>
        public SKRectI WorkArea { get; set; }

        public int Width => _width;

        public int Height => _height;

        /// <summary>Frames a second.</summary>
        public int Refresh => _refresh;

        /// <summary>Told to those listening by the <see cref="Resize"/> that must follow a change of it.</summary>
        public double Scale { get; set; } = scale;

        /// <summary>The size in pixels: the monitor's mode, which the logical size times the scale only rounds to.</summary>
        public SKSizeI Pixels => _pixels;

        /// <summary>
        /// How many of a client's units make a logical one. Where that is not 1, the client is told of the screen in
        /// its own units, as though the scale were 1.
        /// </summary>
        public Func<WaylandClient, double> UnitsFor { get; set; } = static _ => 1;

        /// <summary>The size in such units: at the screen's own scale, its very pixels.</summary>
        public SKSizeI SizeIn (double units)
            => units == Scale ? _pixels : new SKSizeI ((int) Math.Round (_width * units), (int) Math.Round (_height * units));

        /// <summary>For clients that only know whole scales: they draw larger, and are shrunk.</summary>
        public int WholeScale => (int) Math.Ceiling (Scale);

        private string _name = "HEADLESS-1";
        private int _refresh = 60;

        /// <summary>Says which monitor this is, before any client has asked.</summary>
        public void Describe (string name, int refresh) => (_name, _refresh) = (name, refresh);

        /// <summary>
        /// Another size, or another monitor. Those already listening hear of the size; the connector's name
        /// is given once, so they keep the one they heard.
        /// </summary>
        public void Resize (int width, int height, SKSizeI pixels)
        {
            (_width, _height, _pixels) = (width, height, pixels);
            Announce ();
        }

        /// <summary>Another place among the screens, which those listening hear of. What is on it is not moved.</summary>
        public void MoveTo (SKPointI location)
        {
            if (location == Location)
                return;

            var area = WorkArea;
            area.Offset (location - Location);
            (Location, WorkArea) = (location, area);
            Announce ();
        }

        /// <summary>Whether this is the screen a client's object stands for.</summary>
        public bool Owns (WlOutput resource) => _resources.Contains (resource);

        public IEnumerable<WlOutput> ResourcesOf (WaylandClient client) => _resources.Where (r => r.Client == client);

        public void Bind (WlOutput resource)
        {
            _resources.Add (resource);
            resource.Destroyed += () => _resources.Remove (resource);
            SendState (resource);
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
            SendLogical (extended);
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

        private void Announce ()
        {
            foreach (var (extended, _) in _extended) {
                SendLogical (extended);
                if (extended.Version < 3)
                    extended.Done ();
            }

            foreach (var resource in _resources) {
                SendState (resource);
                resource.Done ();
            }
        }

        private void SendLogical (ZxdgOutputV1 extended)
        {
            var units = UnitsFor (extended.Client);
            var size = SizeIn (units);
            extended.LogicalPosition ((int) Math.Round (Location.X * units), (int) Math.Round (Location.Y * units));
            extended.LogicalSize (size.Width, size.Height);
        }

        private int ScaleFor (WaylandClient client) => UnitsFor (client) != 1 ? 1 : WholeScale;

        private void SendState (WlOutput resource)
        {
            resource.Geometry (Location.X, Location.Y, 0, 0, WlOutputSubpixel.Unknown, "Majorsilence", _name, WlOutputTransform.Normal);
            resource.Mode (WlOutputMode.Current | WlOutputMode.Preferred, _pixels.Width, _pixels.Height, _refresh * 1000);
            resource.Scale (ScaleFor (resource.Client));
        }
    }
}
