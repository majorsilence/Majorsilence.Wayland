using SkiaSharp;

namespace Majorsilence.Compositor.XWayland
{
    /// <summary>A window of an X11 program, managed like any other.</summary>
    internal sealed class X11Window : Toplevel
    {
        private readonly XSurface _x;
        private SKRectI _sent;
        // Fills the screen because it took the screen's size for itself, not because it asked to.
        private bool _filled;

        public X11Window (Compositor compositor, XSurface x, bool fullscreen, bool maximized) : base (compositor)
        {
            _x = x;
            // What the program set before the window was shown.
            // Where it asked to be, if it asked for anywhere in particular, which says what screen it might fill.
            if (x.Box.Left > 0 || x.Box.Top > 0)
                MoveTo (Logical (x.Box.Location));
            _filled = !fullscreen && Covers (x.Box);
            _fullscreen = fullscreen || _filled;
            _maximized = maximized;
            Refresh ();
        }

        public uint XId => _x.Id;

        public override Surface Surface => _x.Surface!;

        public override SKRectI Geometry => SKRectI.Create (Surface.Size.Width, Surface.Size.Height);

        public override bool IsConfigured => true;

        public override bool Decorated => _x.WantsFrame && !IsFullscreen;

        // A dialog may not say whose it is.
        public override bool CanTile => base.CanTile && !_x.IsDialog;

        /// <summary>Takes up what the program has since said of the window.</summary>
        public void Refresh ()
        {
            Title = _x.Title;
            AppId = _x.Class;
            _minimum = Logical (_x.Minimum);
            _maximum = Logical (_x.Maximum);
        }

        public override void Close () => _x.Manager.Close (_x);

        // Its own word: the connection to us is the X server's.
        public override int ProcessId => _x.Manager.ProcessOf (_x);

        public override void Disconnect () => _x.Manager.Kill (_x);

        /// <summary>The program asks to fill the screen, or to stop.</summary>
        public void SetFullscreen (bool value)
        {
            _filled = false;
            if (value != _fullscreen)
                Change (ref _fullscreen, value);
        }

        public void SetMaximized (bool value)
        {
            if (value)
                Maximize ();
            else if (_maximized)
                Change (ref _maximized, false);
        }

        /// <summary>The program asks for a size, or a place, of its own.</summary>
        public void Requested (SKRectI box, bool moves)
        {
            if (Covers (box) && !IsFullscreen) {
                _filled = true;
                Change (ref _fullscreen, true);
                return;
            }

            // Back to a window of its own size.
            if (_filled && !Covers (box)) {
                _filled = false;
                _fullscreen = false;
            }

            if (!IsTiled && !IsFullscreen) {
                if (moves)
                    MoveTo (Logical (box.Location));
                _restore = null;
                _resizing = null;
                // The size it named, to the pixel; only the place is ours.
                Send (SKRectI.Create (_compositor.ToX (Position.X), _compositor.ToX (Position.Y), box.Width, box.Height), always: true);
            } else {
                // Held where it is, and told so.
                Send (_sent, always: true);
            }
        }

        // How games, under Wine above all, go full screen without a word: no frame, and the screen's size.
        private bool Covers (SKRectI box)
            => !_x.WantsFrame && box.Width >= _compositor.XSizeOf (Home).Width && box.Height >= _compositor.XSizeOf (Home).Height;

        protected override void ConfigureRole ()
        {
            var (area, position) = (Home.WorkArea, Position);
            var size = Logical (_x.Box.Size);
            if (IsFullscreen)
                size = new SKSizeI (Home.Width, Home.Height);
            else if (Held is { } place)
                size = new SKSizeI (place.Width, place.Height - BarHeight);
            else if (_maximized)
                size = new SKSizeI (area.Width, area.Height - BarHeight);
            else if (_resizing is { } resizing)
                size = resizing;
            else if (_restore is { } restore)
                size = restore;

            if (_compositor.Active == this)
                Urgent = false;
            _x.Manager.State (_x, _fullscreen, _maximized);
            Send (Units (position, size), always: false);
        }

        /// <summary>Tells the program where its window now is, if that has changed: its menus go by it.</summary>
        public void Follow ()
        {
            var position = Position;
            var (x, y) = (_compositor.ToX (position.X), _compositor.ToX (position.Y));
            if (x != _sent.Left || y != _sent.Top)
                Send (SKRectI.Create (x, y, _sent.Width, _sent.Height), always: false);
        }

        /// <summary>An X unit is now another size: the window keeps its own, in logical units.</summary>
        public void Rescaled (double before)
        {
            var box = _x.Box;
            var size = new SKSizeI ((int) Math.Round (box.Width / before), (int) Math.Round (box.Height / before));
            Refresh ();
            // One that is held in place is told its place again; one that floats, the size it had.
            if (IsTiled || IsFullscreen)
                ConfigureRole ();
            else
                Send (Units (Position, size), always: true);
        }

        // Where a window of this place and size is for the X server. A size that has not changed stays to the
        // pixel as the program has it, or it would be asked to resize by the rounding.
        private SKRectI Units (SKPointI position, SKSizeI size)
        {
            var units = IsFullscreen ? _compositor.XSizeOf (Home)
                : size == Logical (_x.Box.Size) ? _x.Box.Size
                : new SKSizeI (_compositor.ToX (size.Width), _compositor.ToX (size.Height));
            return SKRectI.Create (_compositor.ToX (position.X), _compositor.ToX (position.Y), units.Width, units.Height);
        }

        private SKPointI Logical (SKPointI units) => new (_compositor.FromX (units.X), _compositor.FromX (units.Y));

        private SKSizeI Logical (SKSizeI units) => new (_compositor.FromX (units.Width), _compositor.FromX (units.Height));

        private void Send (SKRectI box, bool always)
        {
            if (box == _sent && !always)
                return;

            _sent = box;
            _x.Manager.Place (_x, box);
        }
    }

    /// <summary>A menu, tooltip or the like of an X11 program, which says itself where it goes.</summary>
    internal sealed class X11Popup (Compositor compositor, XSurface x) : IShown
    {
        public Surface Surface => x.Surface!;

        public SKPointI Position => new (compositor.FromX (x.Box.Left), compositor.FromX (x.Box.Top));

        public SKPointI Origin => Position;

        public List<Popup> Children { get; } = new ();

        public void Draw (SKCanvas canvas) => Surface.Draw (canvas, Origin.X, Origin.Y);
    }
}
