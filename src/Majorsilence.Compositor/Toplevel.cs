using System.Runtime.InteropServices;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>An <c>xdg_toplevel</c>: an application's window.</summary>
    internal sealed class Toplevel : ShellWindow
    {
        private readonly Compositor _compositor;
        private readonly XdgToplevel _resource;
        private SKPointI _position;
        private SKSizeI _minimum, _maximum;
        // Set while a resize is in progress.
        private SKSizeI? _resizing;
        // A resize from the left or top keeps the opposite side still, whatever size the client settles on.
        private int? _anchorRight, _anchorBottom;
        private bool _maximized;
        private bool _fullscreen;

        public Toplevel (Compositor compositor, ShellSurface shellSurface, XdgToplevel resource) : base (shellSurface)
        {
            _compositor = compositor;
            _resource = resource;
            _position = compositor.NextPosition ();
            resource.SetTitle += title => Title = title;
            resource.SetAppId += appId => AppId = appId;
            resource.Move += (_, serial) => {
                if (!_maximized && !_fullscreen)
                    compositor.Seat.BeginMove (this, serial);
            };
            resource.Resize += (_, serial, edges) => {
                if (!_maximized && !_fullscreen)
                    compositor.Seat.BeginResize (this, edges, serial);
            };
            resource.SetMinSize += (width, height) => _minimum = new SKSizeI (width, height);
            resource.SetMaxSize += (width, height) => _maximum = new SKSizeI (width, height);
            resource.SetMaximized += () => Change (ref _maximized, true);
            resource.UnsetMaximized += () => Change (ref _maximized, false);
            resource.SetFullscreen += _ => Change (ref _fullscreen, true);
            resource.UnsetFullscreen += () => Change (ref _fullscreen, false);
        }

        public string Title { get; private set; } = string.Empty;

        public string AppId { get; private set; } = string.Empty;

        public override SKPointI Position => _maximized || _fullscreen ? default : new SKPointI (
            _anchorRight is { } right ? right - ShellSurface.Geometry.Width : _position.X,
            _anchorBottom is { } bottom ? bottom - ShellSurface.Geometry.Height : _position.Y);

        /// <summary>Asks the application to close the window; it may ask its user first, or not at all.</summary>
        public void Close () => _resource.Close ();

        public void ToggleMaximized () => Change (ref _maximized, !_maximized);

        public void MoveTo (SKPointI position)
        {
            _anchorRight = _anchorBottom = null;
            _position = position;
            _compositor.ScheduleFrame ();
        }

        public void ResizeTo (int width, int height, XdgToplevelResizeEdge edges, SKRectI start)
        {
            _position = new SKPointI (start.Left, start.Top);
            _anchorRight = ((uint) edges & (uint) XdgToplevelResizeEdge.Left) != 0 ? start.Right : null;
            _anchorBottom = ((uint) edges & (uint) XdgToplevelResizeEdge.Top) != 0 ? start.Bottom : null;

            var size = new SKSizeI (Limit (width, _minimum.Width, _maximum.Width), Limit (height, _minimum.Height, _maximum.Height));
            if (size != _resizing) {
                _resizing = size;
                Configure ();
            }

            _compositor.ScheduleFrame ();

            static int Limit (int value, int minimum, int maximum)
                => Math.Max (Math.Max (1, minimum), maximum > 0 ? Math.Min (value, maximum) : value);
        }

        public void EndResize ()
        {
            if (_resizing is null)
                return;

            _resizing = null;
            Configure ();
        }

        /// <summary>A maximized window takes the new size; any other stays where enough of it can be reached.</summary>
        public void OutputResized ()
        {
            const int reach = 64;
            _anchorRight = _anchorBottom = null;
            _position = new SKPointI (
                Math.Min (_position.X, Math.Max (0, _compositor.Output.Width - reach)),
                Math.Min (_position.Y, Math.Max (0, _compositor.Output.Height - reach)));
            if (_maximized || _fullscreen)
                Configure ();
        }

        public override void Map () => _compositor.Map (this);

        protected override void ConfigureRole ()
        {
            Span<uint> states = stackalloc uint[4];
            var count = 0;
            if (_compositor.Toplevels.Count > 0 && _compositor.Toplevels[^1] == this)
                states[count++] = (uint) XdgToplevelState.Activated;
            if (_maximized)
                states[count++] = (uint) XdgToplevelState.Maximized;
            if (_fullscreen)
                states[count++] = (uint) XdgToplevelState.Fullscreen;
            if (_resizing is not null)
                states[count++] = (uint) XdgToplevelState.Resizing;

            Span<uint> capabilities = [(uint) XdgToplevelWmCapabilities.Maximize, (uint) XdgToplevelWmCapabilities.Fullscreen];
            _resource.WmCapabilities (MemoryMarshal.AsBytes (capabilities));

            // No size means the client chooses its own.
            var sized = _maximized || _fullscreen;
            _resource.Configure (
                sized ? _compositor.Output.Width : _resizing?.Width ?? 0, sized ? _compositor.Output.Height : _resizing?.Height ?? 0,
                MemoryMarshal.AsBytes (states[..count]));
        }

        protected override void Forget () => _compositor.Unmap (this);

        // Every request of this kind is answered with a configure, whether or not anything changes.
        private void Change (ref bool state, bool value)
        {
            state = value;
            Configure ();
            _compositor.ScheduleFrame ();
        }
    }
}
