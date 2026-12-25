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
            resource.SetMaximized += () => Change (ref _maximized, true);
            resource.UnsetMaximized += () => Change (ref _maximized, false);
            resource.SetFullscreen += _ => Change (ref _fullscreen, true);
            resource.UnsetFullscreen += () => Change (ref _fullscreen, false);
        }

        public string Title { get; private set; } = string.Empty;

        public string AppId { get; private set; } = string.Empty;

        public override SKPointI Position => _maximized || _fullscreen ? default : _position;

        public void MoveTo (SKPointI position)
        {
            _position = position;
            _compositor.ScheduleFrame ();
        }

        public override void Map () => _compositor.Map (this);

        protected override void ConfigureRole ()
        {
            Span<uint> states = stackalloc uint[3];
            var count = 0;
            if (_compositor.Toplevels.Count > 0 && _compositor.Toplevels[^1] == this)
                states[count++] = (uint) XdgToplevelState.Activated;
            if (_maximized)
                states[count++] = (uint) XdgToplevelState.Maximized;
            if (_fullscreen)
                states[count++] = (uint) XdgToplevelState.Fullscreen;

            Span<uint> capabilities = [(uint) XdgToplevelWmCapabilities.Maximize, (uint) XdgToplevelWmCapabilities.Fullscreen];
            _resource.WmCapabilities (MemoryMarshal.AsBytes (capabilities));

            // No size means the client chooses its own.
            var sized = _maximized || _fullscreen;
            _resource.Configure (
                sized ? _compositor.Output.Width : 0, sized ? _compositor.Output.Height : 0,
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
