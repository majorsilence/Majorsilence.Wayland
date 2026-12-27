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
            _filled = !fullscreen && Covers (x.Box);
            _fullscreen = fullscreen || _filled;
            _maximized = maximized;
            // Where it asked to be, if it asked for anywhere in particular.
            if (x.Box.Left > 0 || x.Box.Top > 0)
                MoveTo (x.Box.Location);
            Refresh ();
        }

        public uint XId => _x.Id;

        public override Surface Surface => _x.Surface!;

        public override SKRectI Geometry => SKRectI.Create (Surface.Size.Width, Surface.Size.Height);

        public override bool IsConfigured => true;

        public override bool Decorated => _x.WantsFrame && !IsFullscreen;

        /// <summary>Takes up what the program has since said of the window.</summary>
        public void Refresh ()
        {
            Title = _x.Title;
            AppId = _x.Class;
            _minimum = _x.Minimum;
            _maximum = _x.Maximum;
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
                    MoveTo (box.Location);
                _restore = null;
                _resizing = null;
                Send (new SKRectI (Position.X, Position.Y, Position.X + box.Width, Position.Y + box.Height), always: true);
            } else {
                // Held where it is, and told so.
                Send (_sent, always: true);
            }
        }

        // How games, under Wine above all, go full screen without a word: no frame, and the screen's size.
        private bool Covers (SKRectI box)
            => !_x.WantsFrame && box.Width >= _compositor.Output.Width && box.Height >= _compositor.Output.Height;

        protected override void ConfigureRole ()
        {
            var (area, position) = (_compositor.WorkArea, Position);
            var size = _x.Box.Size;
            if (IsFullscreen)
                size = new SKSizeI (_compositor.Output.Width, _compositor.Output.Height);
            else if (Zone != SnapZone.None) {
                var place = _compositor.TileOf (Zone);
                size = new SKSizeI (place.Width, place.Height - BarHeight);
            } else if (_maximized)
                size = new SKSizeI (area.Width, area.Height - BarHeight);
            else if (_resizing is { } resizing)
                size = resizing;
            else if (_restore is { } restore)
                size = restore;

            if (_compositor.Active == this)
                Urgent = false;
            _x.Manager.State (_x, _fullscreen, _maximized);
            Send (SKRectI.Create (position.X, position.Y, size.Width, size.Height), always: false);
        }

        /// <summary>Tells the program where its window now is, if that has changed: its menus go by it.</summary>
        public void Follow ()
        {
            var position = Position;
            if (position != _sent.Location)
                Send (SKRectI.Create (position.X, position.Y, _sent.Width, _sent.Height), always: false);
        }

        private void Send (SKRectI box, bool always)
        {
            if (box == _sent && !always)
                return;

            _sent = box;
            _x.Manager.Place (_x, box);
        }
    }

    /// <summary>A menu, tooltip or the like of an X11 program, which says itself where it goes.</summary>
    internal sealed class X11Popup (XSurface x) : IShown
    {
        public Surface Surface => x.Surface!;

        public SKPointI Position => x.Box.Location;

        public SKPointI Origin => Position;

        public List<Popup> Children { get; } = new ();

        public void Draw (SKCanvas canvas) => Surface.Draw (canvas, Origin.X, Origin.Y);
    }
}
