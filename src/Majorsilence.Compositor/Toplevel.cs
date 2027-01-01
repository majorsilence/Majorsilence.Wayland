using Majorsilence.Shell;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>An application's window, whichever protocol it speaks.</summary>
    internal abstract class Toplevel : ShellWindow
    {
        private static int _made;
        protected readonly Compositor _compositor;
        private SKPointI _position;
        protected SKSizeI _minimum, _maximum;
        // Set while a resize is in progress.
        protected SKSizeI? _resizing;
        // A resize from the left or top keeps the opposite side still, whatever size the client settles on.
        private int? _anchorRight, _anchorBottom;
        protected bool _maximized;
        protected bool _fullscreen;
        private SKBitmap? _icon;
        // Snapped to a half or quarter of the screen, and the size to go back to when let out of it.
        private SnapZone _zone;
        protected SKSizeI? _restore;

        protected Toplevel (Compositor compositor)
        {
            _compositor = compositor;
            _position = compositor.NextPosition ();
        }

        /// <summary>Which window this is, for as long as it lives; later ones have higher numbers.</summary>
        public int Id { get; } = Interlocked.Increment (ref _made);

        public string Title { get; protected set; } = string.Empty;

        /// <summary>True while the compositor draws this window's title bar.</summary>
        public abstract bool Decorated { get; }

        public bool IsFullscreen => _fullscreen;

        /// <summary>Which part of the screen it is snapped to, if any.</summary>
        public SnapZone Zone => _zone;

        /// <summary>Held in place by the compositor, by maximizing, snapping or tiling.</summary>
        public bool IsTiled => _maximized || _zone != SnapZone.None || Cell is not null;

        public bool IsMaximized => _maximized;

        /// <summary>Its place among the windows automatic tiling lays out, title bar and all; null if it has none.</summary>
        public SKRectI? Cell { get; private set; }

        /// <summary>How much of its column it has, beside what the others there have.</summary>
        public double TileWeight { get; set; } = 1;

        /// <summary>The person has taken it out of the tiling.</summary>
        public bool Floats { get; set; }

        /// <summary>False for what a tile would not suit: dialogs, and windows of one size.</summary>
        public virtual bool CanTile => !Floats && Parent is null
            && !(_maximum.Width > 0 && _maximum.Width <= _minimum.Width) && !(_maximum.Height > 0 && _maximum.Height <= _minimum.Height);

        /// <summary>The part of the screen it is held to, by tiling or snapping, unless it has the whole of it.</summary>
        protected SKRectI? Held => _maximized ? null : Cell ?? (_zone != SnapZone.None ? _compositor.TileOf (_zone, Home) : null);

        /// <summary>Gives it a tile, or with null lets it float again.</summary>
        public void Tile (SKRectI? cell)
        {
            if (cell == Cell)
                return;

            if (Cell is null) {
                // Taken up from wherever it was; maximized, it would hide the rest.
                Remember ();
                (_zone, _maximized) = (SnapZone.None, false);
                _anchorRight = _anchorBottom = null;
            }

            Cell = cell;
            if (IsConfigured)
                Configure ();
            _compositor.ScheduleFrame ();
        }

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

        protected int BarHeight => Decorated ? TitleBar.Height : 0;

        public string AppId { get; protected set; } = string.Empty;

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
                _compositor.Retile ();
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

            var (over, size) = (parent.Bounds, Geometry);
            MoveTo (new SKPointI (Math.Max (0, over.MidX - size.Width / 2), Math.Max (0, over.MidY - (size.Height - BarHeight) / 2)));
        }

        /// <summary>The screen it is on, which it fills when maximized or full screen.</summary>
        public Output Home => _compositor.OutputAt (_position);

        public override SKPointI Position {
            get {
                if (_fullscreen)
                    return Home.Location;
                var area = Home.WorkArea;
                if (Held is { } tile)
                    return new SKPointI (tile.Left, tile.Top + BarHeight);

                if (_maximized)
                    return new SKPointI (area.Left, area.Top + BarHeight);

                // Never with the title bar under a panel or off the top of the screen, out of reach.
                var x = _anchorRight is { } right ? right - Geometry.Width : _position.X;
                return new SKPointI (
                    // Likewise out from under a panel down the left side.
                    area.Left > Home.Location.X ? Math.Max (area.Left, x) : x,
                    Math.Max (area.Top + BarHeight, _anchorBottom is { } bottom ? bottom - Geometry.Height : _position.Y));
            }
        }

        // The window's contents, as they lie on the output.
        private SKRectI Contents {
            get {
                var position = Position;
                return SKRectI.Create (position.X, position.Y, Geometry.Width, Geometry.Height);
            }
        }

        // Set once it has been put where its application was, or found to have no such place.
        private bool _recalled;

        /// <summary>
        /// Puts the first window of an application where the last one was, and for one not yet shown asks for
        /// the size it had. A second window, and a dialog, go where new windows go.
        /// </summary>
        public void Recall ()
        {
            if (_recalled || AppId.Length == 0)
                return;

            _recalled = true;
            if (Parent is not null || _compositor.Memory?.Find (AppId) is not { } place
                || _compositor.AllToplevels.Any (w => w != this && w.AppId == AppId))
                return;

            _maximized |= place.Maximized;
            _restore = place.Size;
            var screen = _compositor.OutputAt (place.Position);
            var reachable = Reachable (place.Position, screen.Bounds);
            MoveTo (new SKPointI (Math.Max (screen.Location.X, reachable.X), Math.Max (screen.Location.Y, reachable.Y)));
        }

        /// <summary>From now on the size is the application's own affair again.</summary>
        public void Settle ()
        {
            if (!IsTiled)
                _restore = null;
        }

        /// <summary>Notes where it is, for the next window of its application.</summary>
        public void RememberPlace ()
        {
            if (Parent is not null || AppId.Length == 0 || _compositor.Memory is not { } memory)
                return;

            var before = memory.Find (AppId);
            if (IsTiled || _fullscreen) {
                // Where it floats is what it was before; only that it was maximized is new.
                if (before is { } floating && _zone == SnapZone.None && Cell is null && !_fullscreen)
                    memory.Keep (AppId, floating with { Maximized = _maximized });
                return;
            }

            if (Geometry.Width > 0 && Geometry.Height > 0)
                memory.Keep (AppId, new WindowPlace (Position, new SKSizeI (Geometry.Width, Geometry.Height), false));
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

        // Drawn by us with round corners and a shadow, rather than filling its place.
        private bool Floating => _compositor.Effects && Decorated && !IsTiled;

        /// <summary>The pixels of a screen where it hides everything under it, as far as that is sure.</summary>
        public IEnumerable<SKRectI> Solid (Output output)
        {
            // While it arrives it is see-through and not in its place.
            if (!Surface.IsOpaque || Effect.Arriving (Appeared))
                return [];

            var size = Surface.Size;
            var all = SKRect.Create (Origin.X, Origin.Y, size.Width, size.Height);
            if (!Floating)
                return [output.PixelsOf (all, margin: -2)];

            // Without the corners: what is as wide as the window, and what is as high.
            var bounds = Bounds;
            var (wide, high) = ((SKRect) bounds, (SKRect) bounds);
            wide.Inflate (0, -Compositor.WindowRadius);
            high.Inflate (-Compositor.WindowRadius, 0);
            wide.Intersect (all);
            high.Intersect (all);
            return [output.PixelsOf (wide, margin: -2), output.PixelsOf (high, margin: -2)];
        }

        public override void Draw (SKCanvas canvas)
        {
            var active = _compositor.Active == this;
            var bounds = SKRect.Create (Bounds.Left, Bounds.Top, Bounds.Width, Bounds.Height);
            var (restore, moving) = Effect.Arrive (canvas, Appeared, bounds, grow: 0.05f, drop: 0);
            var floating = Floating;
            if (floating) {
                canvas.Save ();
                // Not where the window then covers it: most of it, and it is slow to draw. One that is arriving is faded
                // together with its shadow, so that holds for it too.
                if (Surface.IsOpaque) {
                    var covered = (SKRect) Contents;
                    covered.Inflate (-Compositor.WindowRadius - 1, -Compositor.WindowRadius - 1);
                    canvas.ClipRect (covered, SKClipOperation.Difference);
                }

                Effect.Shadow (canvas, bounds, Compositor.WindowRadius, near: active);
                canvas.Restore ();
                // Only the corners are cut round. Were the middle drawn through the same clip it would be as slow as
                // they are, and it is nearly all of the window.
                var middle = SKRect.Inflate (bounds, 0, -Compositor.WindowRadius);
                if (middle.Height > 0) {
                    canvas.Save ();
                    canvas.ClipRect (middle);
                    DrawFramed ();
                    canvas.Restore ();
                }

                canvas.Save ();
                if (middle.Height > 0)
                    canvas.ClipRect (middle, SKClipOperation.Difference);
                using var corners = new SKRoundRect (bounds, Compositor.WindowRadius);
                canvas.ClipRoundRect (corners, antialias: true);
            }

            DrawFramed ();
            if (floating) {
                canvas.Restore ();
                // A hairline, so that dark windows do not run into one another.
                using var edge = new SKPaint { Color = (Palette.Current.Dark ? SKColors.White : SKColors.Black).WithAlpha (0x24), IsAntialias = true, IsStroke = true, StrokeWidth = 1 };
                canvas.DrawRoundRect (bounds, Compositor.WindowRadius, Compositor.WindowRadius, edge);
            }

            // Which of the windows on screen has the keyboard. Alone, or filling the screen, there is no question.
            if (active && _compositor.Effects && !_maximized && !_fullscreen && _compositor.Toplevels.Any (w => w != this && !w.Minimized)) {
                using var mark = new SKPaint { Color = Palette.Current.Mark.ToSk (), IsAntialias = true, IsStroke = true, StrokeWidth = 2 };
                var radius = IsTiled ? 0 : Compositor.WindowRadius;
                canvas.DrawRoundRect (SKRect.Inflate (bounds, -1, -1), radius, radius, mark);
            }

            canvas.RestoreToCount (restore);
            if (moving)
                // With its shadow, which reaches some way beyond it.
                _compositor.AreaChanged (SKRect.Inflate (bounds, 48, 48));

            void DrawFramed ()
            {
                if (Decorated)
                    TitleBar.Draw (canvas, Contents, Title, active, Urgent, _icon, _compositor.Seat.HoveredOn (this));
                base.Draw (canvas);
            }
        }

        /// <summary>Asks the application to close the window; it may ask its user first, or not at all.</summary>
        public abstract void Close ();

        /// <summary>The process the window belongs to; 0 if it does not say.</summary>
        public abstract int ProcessId { get; }

        /// <summary>Takes its connection away, for one that is being ended and may not go by itself.</summary>
        public virtual void Disconnect ()
        {
        }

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
        public SKSizeI FloatingSize => _restore ?? new SKSizeI (Geometry.Width, Geometry.Height);

        // Its size as it floats, before the first time it is put somewhere.
        private void Remember ()
        {
            if (!IsTiled)
                _restore = new SKSizeI (Geometry.Width, Geometry.Height);
        }

        public void MoveTo (SKPointI position)
        {
            _anchorRight = _anchorBottom = null;
            _position = position;
            _compositor.ScheduleFrame ();
        }

        public void ResizeTo (int width, int height, XdgToplevelResizeEdge edges, SKRectI start)
        {
            // A tile is sized with its neighbours: see Compositor.SizeTile.
            if (Cell is not null)
                return;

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

        /// <summary>
        /// Its screen has moved among the others or changed size, or it is given another: it goes along, and stays
        /// where enough of it can be reached. <see cref="OutputChanged"/> follows, once panels are in place.
        /// </summary>
        public void MoveWith (Output screen, SKPointI by)
        {
            _anchorRight = _anchorBottom = null;
            _position = Reachable (_position + by, screen.Bounds);
        }

        /// <summary>A maximized window takes the size its screen now has.</summary>
        /// <param name="moved">It came from a screen that has gone: one that floats is brought wholly onto this one.</param>
        public void OutputChanged (bool moved)
        {
            if (moved) {
                var (area, size) = (Home.WorkArea, FloatingSize);
                _position = new SKPointI (
                    Math.Clamp (_position.X, area.Left, Math.Max (area.Left, area.Right - size.Width)),
                    Math.Clamp (_position.Y, area.Top + BarHeight, Math.Max (area.Top + BarHeight, area.Bottom - size.Height)));
            }

            if ((IsTiled || _fullscreen) && IsConfigured)
                Configure ();
        }

        // Brought back, if need be, from too far right or down to be got hold of.
        private static SKPointI Reachable (SKPointI position, SKRectI screen)
        {
            const int reach = 64;
            return new SKPointI (
                Math.Min (position.X, Math.Max (screen.Left, screen.Right - reach)),
                Math.Min (position.Y, Math.Max (screen.Top, screen.Bottom - reach)));
        }

        /// <summary>Panels came or went: a maximized window takes the room there now is.</summary>
        public void WorkAreaChanged ()
        {
            // One with a tile hears of it when the tiles have been laid out again.
            if ((_maximized || _zone != SnapZone.None) && IsConfigured)
                Configure ();
        }

        public override void Map () => _compositor.Map (this);

        protected override void Forget ()
        {
            SetIcon (null);
            _compositor.Unmap (this);
        }

        // Every request of this kind is answered with a configure, whether or not anything changes.
        protected void Change (ref bool state, bool value)
        {
            state = value;
            Configure ();
            _compositor.ScheduleFrame ();
        }
    }
}
