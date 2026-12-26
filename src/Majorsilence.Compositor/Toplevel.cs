using System.Runtime.InteropServices;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>An <c>xdg_toplevel</c>: an application's window.</summary>
    internal sealed class Toplevel : ShellWindow
    {
        private static int _made;
        private readonly Compositor _compositor;
        private readonly XdgToplevel _resource;
        private SKPointI _position;
        private SKSizeI _minimum, _maximum;
        // Set while a resize is in progress.
        private SKSizeI? _resizing;
        // A resize from the left or top keeps the opposite side still, whatever size the client settles on.
        private int? _anchorRight, _anchorBottom;
        // Set when the client has asked about decorations, and whether it then chose to draw its own.
        private ZxdgToplevelDecorationV1? _decoration;
        private bool _ownDecorations;
        private bool _maximized;
        private bool _fullscreen;
        private SKBitmap? _icon;

        public Toplevel (Compositor compositor, ShellSurface shellSurface, XdgToplevel resource) : base (shellSurface)
        {
            _compositor = compositor;
            _resource = resource;
            _position = compositor.NextPosition ();
            resource.SetTitle += title => {
                Title = title;
                compositor.ScheduleFrame ();
            };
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

        /// <summary>Which window this is, for as long as it lives; later ones have higher numbers.</summary>
        public int Id { get; } = Interlocked.Increment (ref _made);

        public string Title { get; private set; } = string.Empty;

        /// <summary>True while the compositor draws this window's title bar.</summary>
        public bool Decorated => _decoration is not null && !_ownDecorations && !_fullscreen;

        public bool IsFullscreen => _fullscreen;

        /// <summary>The window has asked to be looked at, and has not been since.</summary>
        public bool Urgent { get; set; }

        /// <summary>Takes the picture to show on the title bar, and owns it.</summary>
        public void SetIcon (SKBitmap? icon)
        {
            _icon?.Dispose ();
            _icon = icon;
            _compositor.ScheduleFrame ();
        }

        private int BarHeight => Decorated ? TitleBar.Height : 0;

        public string AppId { get; private set; } = string.Empty;

        public override SKPointI Position {
            get {
                if (_fullscreen)
                    return default;
                var area = _compositor.WorkArea;
                if (_maximized)
                    return new SKPointI (area.Left, area.Top + BarHeight);

                // Never with the title bar under a panel or off the top of the screen, out of reach.
                return new SKPointI (
                    _anchorRight is { } right ? right - ShellSurface.Geometry.Width : _position.X,
                    Math.Max (area.Top + BarHeight, _anchorBottom is { } bottom ? bottom - ShellSurface.Geometry.Height : _position.Y));
            }
        }

        // The window's contents, as they lie on the output.
        private SKRectI Contents {
            get {
                var position = Position;
                return SKRectI.Create (position.X, position.Y, ShellSurface.Geometry.Width, ShellSurface.Geometry.Height);
            }
        }

        /// <summary>What of the frame around the window is at a point of the output.</summary>
        public (FramePart Part, XdgToplevelResizeEdge Edges) FrameAt (double x, double y)
            => Decorated ? TitleBar.At (Contents, x, y, resizable: !_maximized) : default;

        public override void Draw (SKCanvas canvas)
        {
            if (Decorated)
                TitleBar.Draw (canvas, Contents, Title, _compositor.Toplevels.Count > 0 && _compositor.Toplevels[^1] == this, Urgent, _icon);
            base.Draw (canvas);
        }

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
            if (ShellSurface.IsConfigured)
                Configure ();
            _compositor.ScheduleFrame ();
        }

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

        /// <summary>Panels came or went: a maximized window takes the room there now is.</summary>
        public void WorkAreaChanged ()
        {
            if (_maximized && ShellSurface.IsConfigured)
                Configure ();
        }

        public override void Map () => _compositor.Map (this);

        protected override void ConfigureRole ()
        {
            Span<uint> states = stackalloc uint[4];
            var count = 0;
            if (_compositor.Toplevels.Count > 0 && _compositor.Toplevels[^1] == this) {
                states[count++] = (uint) XdgToplevelState.Activated;
                Urgent = false;
            }
            if (_maximized)
                states[count++] = (uint) XdgToplevelState.Maximized;
            if (_fullscreen)
                states[count++] = (uint) XdgToplevelState.Fullscreen;
            if (_resizing is not null)
                states[count++] = (uint) XdgToplevelState.Resizing;

            Span<uint> capabilities = [(uint) XdgToplevelWmCapabilities.Maximize, (uint) XdgToplevelWmCapabilities.Fullscreen];
            _resource.WmCapabilities (MemoryMarshal.AsBytes (capabilities));

            if (_decoration is { IsDestroyed: false } decoration)
                decoration.Configure (_ownDecorations ? ZxdgToplevelDecorationV1Mode.ClientSide : ZxdgToplevelDecorationV1Mode.ServerSide);

            // No size means the client chooses its own.
            _resource.Configure (
                _fullscreen ? _compositor.Output.Width : _maximized ? _compositor.WorkArea.Width : _resizing?.Width ?? 0,
                _fullscreen ? _compositor.Output.Height : _maximized ? _compositor.WorkArea.Height - BarHeight : _resizing?.Height ?? 0,
                MemoryMarshal.AsBytes (states[..count]));
        }

        protected override void Forget ()
        {
            SetIcon (null);
            _compositor.Unmap (this);
        }

        // Every request of this kind is answered with a configure, whether or not anything changes.
        private void Change (ref bool state, bool value)
        {
            state = value;
            Configure ();
            _compositor.ScheduleFrame ();
        }
    }
}
