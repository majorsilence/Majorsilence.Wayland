using System.Diagnostics;
using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// A compositor with one output that exists only in memory. It belongs to one thread, which calls
    /// <see cref="Dispatch"/>.
    /// </summary>
    internal sealed class Compositor : IDisposable
    {
        private const int FrameMilliseconds = 16;
        private const int CascadeStep = 32;

        private readonly WaylandTimer _frame;
        private readonly long _started = Stopwatch.GetTimestamp ();
        private readonly List<Surface> _surfaces = new ();
        private readonly Dictionary<WlSurface, Surface> _bySurface = new ();
        private bool _frameScheduled;
        private int _placed;

        public Compositor (int width = 1280, int height = 720, int scale = 1)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero (width);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero (height);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero (scale);
            Output = new Output (width, height, scale);
            Picture = new SKBitmap (new SKImageInfo (checked (width * scale), checked (height * scale), SKColorType.Bgra8888, SKAlphaType.Premul));
            Server = WaylandServer.Create ();
            Server.InitializeSharedMemory ();
            _frame = Server.CreateTimer (Present);
            Server.CreateGlobal<WlCompositor> (6, BindCompositor);
            Server.CreateGlobal<WlOutput> (4, BindOutput);
            Server.CreateGlobal<XdgWmBase> (6, resource => _ = new Shell (this, resource));
            Present ();
        }

        public WaylandServer Server { get; }

        public Output Output { get; }

        /// <summary>What is on the output, as of the last frame.</summary>
        public SKBitmap Picture { get; }

        /// <summary>The windows on screen, bottom first.</summary>
        public List<Toplevel> Toplevels { get; } = new ();

        /// <summary>The popups on screen, in the order they appeared.</summary>
        public List<Popup> Popups { get; } = new ();

        public void Dispatch (int timeoutMilliseconds = -1) => Server.Dispatch (timeoutMilliseconds);

        public Surface? Find (WlSurface resource) => _bySurface.GetValueOrDefault (resource);

        /// <summary>Asks for a frame: something on screen changed, or a client is waiting to draw.</summary>
        public void ScheduleFrame ()
        {
            if (_frameScheduled)
                return;

            _frameScheduled = true;
            _frame.Start (TimeSpan.FromMilliseconds (FrameMilliseconds));
        }

        /// <summary>Where the next new window goes.</summary>
        public SKPointI NextPosition ()
        {
            var step = CascadeStep * (_placed++ % 8);
            return new SKPointI (step, step);
        }

        // The newest window is the active one; the others are told they no longer are.
        public void Map (Toplevel window)
        {
            var previous = Toplevels.Count > 0 ? Toplevels[^1] : null;
            Toplevels.Add (window);
            previous?.Configure ();
            window.Configure ();
            window.Surface.EnterOutput ();
            ScheduleFrame ();
        }

        public void Unmap (Toplevel window)
        {
            var wasActive = Toplevels.Count > 0 && Toplevels[^1] == window;
            if (!Toplevels.Remove (window))
                return;

            if (wasActive && Toplevels.Count > 0)
                Toplevels[^1].Configure ();
            ScheduleFrame ();
        }

        public void Dispose ()
        {
            Server.Dispose ();
            foreach (var surface in _surfaces.ToArray ())
                surface.Dispose ();
            Picture.Dispose ();
        }

        private void BindCompositor (WlCompositor compositor)
        {
            compositor.CreateSurface += resource => {
                var surface = new Surface (this, resource);
                _surfaces.Add (surface);
                _bySurface[resource] = surface;
                resource.Destroyed += () => {
                    _surfaces.Remove (surface);
                    _bySurface.Remove (resource);
                    // A window must not outlive its surface, in whatever order the client lets them go.
                    (surface.Role as ShellSurface)?.Detach ();
                    surface.Dispose ();
                    ScheduleFrame ();
                };
            };
        }

        private void BindOutput (WlOutput resource)
        {
            Output.Bind (resource);
            foreach (var surface in _surfaces)
                if (surface.IsOnOutput && surface.Resource.Client == resource.Client)
                    surface.Resource.Enter (resource);
        }

        private void Present ()
        {
            _frameScheduled = false;
            using (var canvas = new SKCanvas (Picture)) {
                canvas.Clear (new SKColor (0x33, 0x41, 0x55));
                canvas.Scale (Output.Scale);
                foreach (var window in Toplevels)
                    window.Draw (canvas);
                // Above every window, each above the one it came from.
                foreach (var popup in Popups)
                    popup.Draw (canvas);
            }

            // Every client that asked is told to draw its next frame.
            var time = (uint) Stopwatch.GetElapsedTime (_started).TotalMilliseconds;
            foreach (var surface in _surfaces)
                surface.FrameDone (time);
        }
    }
}
