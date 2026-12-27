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
        // Snapped to a half or quarter of the screen, and the size to go back to when let out of it.
        private SnapZone _zone;
        private SKSizeI? _restore;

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

        /// <summary>Which window this is, for as long as it lives; later ones have higher numbers.</summary>
        public int Id { get; } = Interlocked.Increment (ref _made);

        public string Title { get; private set; } = string.Empty;

        /// <summary>True while the compositor draws this window's title bar.</summary>
        public bool Decorated => _decoration is not null && !_ownDecorations && !_fullscreen;

        public bool IsFullscreen => _fullscreen;

        /// <summary>Which part of the screen it is snapped to, if any.</summary>
        public SnapZone Zone => _zone;

        /// <summary>Held in place by the compositor, by maximizing or snapping.</summary>
        public bool IsTiled => _maximized || _zone != SnapZone.None;

        /// <summary>Put away: see <see cref="Compositor.Minimize"/>.</summary>
        public bool Minimized { get; set; }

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

        private Toplevel? _parent;

        /// <summary>The window this one is a dialog of.</summary>
        public Toplevel? Parent {
            get => _parent;
            set {
                // Never a circle.
                for (var above = value; above is not null; above = above.Parent)
                    if (above == this)
                        return;

                _parent = value;
                _compositor.ScheduleFrame ();
            }
        }

        /// <summary>Its parent is waiting for it.</summary>
        public bool Modal { get; set; }

        public XdgDialogV1? Dialog { get; set; }

        /// <summary>A new dialog opens over the middle of what it belongs to.</summary>
        public void CentreOnParent ()
        {
            if (Parent is not { } parent || IsTiled || _fullscreen)
                return;

            var (over, size) = (parent.Bounds, ShellSurface.Geometry);
            MoveTo (new SKPointI (Math.Max (0, over.MidX - size.Width / 2), Math.Max (0, over.MidY - (size.Height - BarHeight) / 2)));
        }

        public override SKPointI Position {
            get {
                if (_fullscreen)
                    return default;
                var area = _compositor.WorkArea;
                if (_zone != SnapZone.None) {
                    var tile = _compositor.TileOf (_zone);
                    return new SKPointI (tile.Left, tile.Top + BarHeight);
                }

                if (_maximized)
                    return new SKPointI (area.Left, area.Top + BarHeight);

                // Never with the title bar under a panel or off the top of the screen, out of reach.
                var x = _anchorRight is { } right ? right - ShellSurface.Geometry.Width : _position.X;
                return new SKPointI (
                    // Likewise out from under a panel down the left side.
                    area.Left > 0 ? Math.Max (area.Left, x) : x,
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

        /// <summary>Where it is on the output, title bar and all.</summary>
        public SKRectI Bounds {
            get {
                var contents = Contents;
                return new SKRectI (contents.Left, contents.Top - BarHeight, contents.Right, contents.Bottom);
            }
        }

        /// <summary>What of the frame around the window is at a point of the output.</summary>
        public (FramePart Part, XdgToplevelResizeEdge Edges) FrameAt (double x, double y)
            => Decorated ? TitleBar.At (Contents, x, y, resizable: !_maximized) : default;

        /// <summary>When it appeared, if that is to be shown.</summary>
        public long Appeared { get; set; }

        public override void Draw (SKCanvas canvas)
        {
            var active = _compositor.Active == this;
            var bounds = SKRect.Create (Bounds.Left, Bounds.Top, Bounds.Width, Bounds.Height);
            var (restore, moving) = Effect.Arrive (canvas, Appeared, bounds, grow: 0.05f, drop: 0);
            // A window of our framing that floats; one that fills its place keeps its corners.
            var floating = _compositor.Effects && Decorated && !IsTiled;
            if (floating) {
                Effect.Shadow (canvas, bounds, Compositor.WindowRadius, near: active);
                canvas.Save ();
                using var corners = new SKRoundRect (bounds, Compositor.WindowRadius);
                canvas.ClipRoundRect (corners, antialias: true);
            }

            if (Decorated)
                TitleBar.Draw (canvas, Contents, Title, active, Urgent, _icon, _compositor.Seat.HoveredOn (this));
            base.Draw (canvas);
            if (floating) {
                canvas.Restore ();
                // A hairline, so that dark windows do not run into one another.
                using var edge = new SKPaint { Color = new SKColor (0xff, 0xff, 0xff, 0x24), IsAntialias = true, IsStroke = true, StrokeWidth = 1 };
                canvas.DrawRoundRect (bounds, Compositor.WindowRadius, Compositor.WindowRadius, edge);
            }

            // Which of the windows on screen has the keyboard. Alone, or filling the screen, there is no question.
            if (active && _compositor.Effects && !_maximized && !_fullscreen && _compositor.Toplevels.Any (w => w != this && !w.Minimized)) {
                using var mark = new SKPaint { Color = new SKColor (0x6f, 0xd3, 0xc1), IsAntialias = true, IsStroke = true, StrokeWidth = 2 };
                var radius = IsTiled ? 0 : Compositor.WindowRadius;
                canvas.DrawRoundRect (SKRect.Inflate (bounds, -1, -1), radius, radius, mark);
            }

            canvas.RestoreToCount (restore);
            if (moving)
                _compositor.ScheduleFrame ();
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

        public void ToggleMaximized ()
        {
            // From a snapped place, the whole screen.
            if (_maximized)
                Change (ref _maximized, false);
            else
                Maximize ();
        }

        public void Maximize ()
        {
            Remember ();
            _zone = SnapZone.None;
            Change (ref _maximized, true);
        }

        /// <summary>Gives it a half or quarter of the screen; <see cref="SnapZone.None"/> lets it out again.</summary>
        public void Snap (SnapZone zone)
        {
            if (zone != SnapZone.None)
                Remember ();
            _maximized = false;
            _anchorRight = _anchorBottom = null;
            _zone = zone;
            Configure ();
            _compositor.ScheduleFrame ();
        }

        /// <summary>The size it has, or goes back to, when nothing holds it.</summary>
        public SKSizeI FloatingSize => _restore ?? new SKSizeI (ShellSurface.Geometry.Width, ShellSurface.Geometry.Height);

        // Its size as it floats, before the first time it is put somewhere.
        private void Remember ()
        {
            if (!IsTiled)
                _restore = new SKSizeI (ShellSurface.Geometry.Width, ShellSurface.Geometry.Height);
        }

        public void MoveTo (SKPointI position)
        {
            _anchorRight = _anchorBottom = null;
            _position = position;
            _compositor.ScheduleFrame ();
        }

        public void ResizeTo (int width, int height, XdgToplevelResizeEdge edges, SKRectI start)
        {
            // Sized by hand, it is no longer snapped, and this is now its size.
            _zone = SnapZone.None;
            _restore = null;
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
            if (IsTiled || _fullscreen)
                Configure ();
        }

        /// <summary>Panels came or went: a maximized window takes the room there now is.</summary>
        public void WorkAreaChanged ()
        {
            if (IsTiled && ShellSurface.IsConfigured)
                Configure ();
        }

        public override void Map () => _compositor.Map (this);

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
            if (_zone != SnapZone.None) {
                var place = _compositor.TileOf (_zone);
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
