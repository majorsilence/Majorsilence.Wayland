using System.Runtime.InteropServices;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>An <c>xdg_toplevel</c>.</summary>
    internal sealed class XdgWindow : Toplevel
    {
        private readonly ShellSurface _shell;
        private readonly XdgToplevel _resource;
        // Set when the client has asked about decorations, and whether it then chose to draw its own.
        private ZxdgToplevelDecorationV1? _decoration;
        private bool _ownDecorations;

        public XdgWindow (Compositor compositor, ShellSurface shellSurface, XdgToplevel resource) : base (compositor)
        {
            _shell = shellSurface;
            _resource = resource;
            resource.SetTitle += title => {
                Title = title;
                compositor.ScheduleFrame ();
            };
            resource.SetAppId += appId => AppId = appId;
            resource.SetParent += parent => Parent = parent is null ? null : compositor.Find (parent);
            resource.Move += (_, serial) => {
                // A maximized or snapped window can be dragged out of its place.
                if (!_fullscreen)
                    compositor.Seat.BeginMove (this, serial);
            };
            resource.Resize += (_, serial, edges) => {
                if (!_maximized && !_fullscreen)
                    compositor.Seat.BeginResize (this, edges, serial);
            };
            resource.SetMinSize += (width, height) => _minimum = new SKSizeI (width, height);
            resource.SetMaxSize += (width, height) => _maximum = new SKSizeI (width, height);
            resource.SetMinimized += () => compositor.Minimize (this);
            resource.SetMaximized += Maximize;
            resource.UnsetMaximized += () => Change (ref _maximized, false);
            resource.SetFullscreen += _ => Change (ref _fullscreen, true);
            resource.UnsetFullscreen += () => Change (ref _fullscreen, false);
        }

        public override Surface Surface => _shell.Surface;

        public override SKRectI Geometry => _shell.Geometry;

        public override bool IsConfigured => _shell.IsConfigured;

        public override bool Decorated => _decoration is not null && !_ownDecorations && !_fullscreen;

        public override void Configure ()
        {
            // Before the first, so that the size asked for is the one it had.
            if (!IsConfigured)
                Recall ();
            base.Configure ();
            _shell.SendConfigure ();
        }

        public override void Close () => _resource.Close ();

        public override int ProcessId => _resource.Client.ProcessId;

        /// <summary>The client wants to hear about decorations.</summary>
        public void Decorate (ZxdgToplevelDecorationV1 decoration)
        {
            if (_decoration is not null) {
                decoration.PostError ((uint) ZxdgToplevelDecorationV1Error.AlreadyConstructed, "The window already has a decoration object.");
                return;
            }

            _decoration = decoration;
            // Ours, unless it says it would rather draw its own.
            decoration.SetMode += mode => Choose (mode == ZxdgToplevelDecorationV1Mode.ClientSide);
            decoration.UnsetMode += () => Choose (false);
            decoration.Destroyed += () => {
                _decoration = null;
                Choose (false);
            };
        }

        private void Choose (bool ownDecorations)
        {
            _ownDecorations = ownDecorations;
            // Before the first commit, the first configure will say.
            if (IsConfigured)
                Configure ();
            _compositor.ScheduleFrame ();
        }

        protected override void ConfigureRole ()
        {
            Span<uint> states = stackalloc uint[8];
            var count = 0;
            if (_compositor.Active == this) {
                states[count++] = (uint) XdgToplevelState.Activated;
                Urgent = false;
            }
            if (_maximized)
                states[count++] = (uint) XdgToplevelState.Maximized;
            if (_fullscreen)
                states[count++] = (uint) XdgToplevelState.Fullscreen;
            if (_resizing is not null)
                states[count++] = (uint) XdgToplevelState.Resizing;
            SKSizeI? tile = null;
            if (Zone != SnapZone.None) {
                var place = _compositor.TileOf (Zone);
                tile = new SKSizeI (place.Width, place.Height - BarHeight);
                // Told that its sides are against others, a client squares its corners and drops its shadow.
                if (_resource.Version >= 2)
                    foreach (var side in (ReadOnlySpan<XdgToplevelState>) [XdgToplevelState.TiledLeft, XdgToplevelState.TiledRight, XdgToplevelState.TiledTop, XdgToplevelState.TiledBottom])
                        states[count++] = (uint) side;
            }

            Span<uint> capabilities = [
                (uint) XdgToplevelWmCapabilities.Maximize, (uint) XdgToplevelWmCapabilities.Fullscreen, (uint) XdgToplevelWmCapabilities.Minimize
            ];
            _resource.WmCapabilities (MemoryMarshal.AsBytes (capabilities));

            if (_decoration is { IsDestroyed: false } decoration)
                decoration.Configure (_ownDecorations ? ZxdgToplevelDecorationV1Mode.ClientSide : ZxdgToplevelDecorationV1Mode.ServerSide);

            // No size means the client chooses its own.
            _resource.Configure (
                _fullscreen ? _compositor.Output.Width : tile?.Width ?? (_maximized ? _compositor.WorkArea.Width : _resizing?.Width ?? _restore?.Width ?? 0),
                _fullscreen ? _compositor.Output.Height : tile?.Height ?? (_maximized ? _compositor.WorkArea.Height - BarHeight : _resizing?.Height ?? _restore?.Height ?? 0),
                MemoryMarshal.AsBytes (states[..count]));
        }
    }
}
