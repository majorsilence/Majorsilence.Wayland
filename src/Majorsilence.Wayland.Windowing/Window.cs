using System.Drawing;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing.Input;

namespace Majorsilence.Wayland.Windowing
{
    /// <summary>
    /// A surface on screen: a <see cref="Toplevel"/>, a <see cref="Popup"/> or a <see cref="LayerSurface"/>. Sizes and coordinates are
    /// logical, relative to the top-left of the content area.
    /// </summary>
    public abstract class Window : IDisposable
    {
        private readonly List<Popup> _popups = new ();
        private readonly List<Output> _entered = new ();
        private readonly WlCallback.DoneHandler _onFrameDone;
        private BufferPool? _buffers;
        private WpViewport? _viewport;
        private WpFractionalScaleV1? _fractional;
        private WlCallback? _frameCallback;
        private double _fractionalScale;
        private int _preferredScale;
        private double _reportedScale = 1;
        private Size _size = new (640, 480);
        private bool _dirty;
        private bool _urgent;
        private bool _rendering;
        private CursorShape _cursor = CursorShape.Default;
        private CursorImage? _cursorImage;

        private protected Window (WindowSystem system)
        {
            System = system;
            _onFrameDone = _ => _frameCallback = null;
        }

        /// <summary>Draws the content. Without a handler the window stays transparent.</summary>
        public event Action<Frame>? Render;

        /// <summary>Raised when the content size changes, by request or because the compositor chose one.</summary>
        public event Action<Size>? Resized;

        /// <summary>Raised when <see cref="Scale"/> changes.</summary>
        public event Action<double>? ScaleChanged;

        /// <summary>Raised when keyboard focus arrives (true) or leaves (false).</summary>
        public event Action<bool>? FocusChanged;

        /// <summary>The pointer moved onto or over the content.</summary>
        public event Action<PointerMove>? PointerMoved;

        /// <summary>The pointer left the content.</summary>
        public event Action? PointerLeft;

        /// <summary>A pointer button was pressed or released over the content.</summary>
        public event Action<PointerButtonInput>? PointerButton;

        /// <summary>A wheel or touchpad scroll.</summary>
        public event Action<ScrollInput>? Scroll;

        /// <summary>A key was pressed, or is repeating.</summary>
        public event Action<KeyInput>? KeyDown;

        /// <summary>A key was released.</summary>
        public event Action<KeyInput>? KeyUp;

        /// <summary>A touch point changed.</summary>
        public event Action<TouchInput>? Touch;

        /// <summary>An input method composed text: insert it.</summary>
        public event Action<string>? TextCommitted;

        /// <summary>The text being composed changed; empty when there is none. Show it at the cursor.</summary>
        public event Action<Preedit>? PreeditChanged;

        /// <summary>
        /// A drag from another application moved over the content. Set <see cref="Drag.Accept"/> to say what
        /// would happen to a drop.
        /// </summary>
        public event Action<Drag>? DragOver;

        /// <summary>The drag left the content, or was cancelled, without being dropped.</summary>
        public event Action? DragLeave;

        /// <summary>
        /// The data was dropped. Read it here. <see cref="Drag.Accept"/> starts as what was agreed; set
        /// <see cref="DragActions.None"/> if the drop failed.
        /// </summary>
        public event Action<Drag>? Dropped;

        /// <summary>The windowing system the window belongs to.</summary>
        public WindowSystem System { get; }

        /// <summary>The content size in logical units.</summary>
        public Size Size {
            get => _size;
            set {
                value = Constrain (new Size (Math.Max (1, value.Width), Math.Max (1, value.Height)));
                if (value == _size || !AcceptsSize (value))
                    return;

                _size = value;
                OnSizeRequested ();
                Resized?.Invoke (value);
                Invalidate ();
            }
        }

        /// <summary>Physical pixels per logical unit.</summary>
        public double Scale {
            get {
                if (_fractionalScale > 0 && _viewport is not null)
                    return _fractionalScale;
                if (_preferredScale > 0)
                    return _preferredScale;

                var largest = 0;
                foreach (var output in _entered)
                    largest = Math.Max (largest, output.IntegerScale);
                if (largest > 0)
                    return largest;

                // Not on any output yet: assume the first, so the first frame is usually right.
                return System.Outputs.Count > 0 ? System.Outputs[0].IntegerScale : 1;
            }
        }

        /// <summary>True between <see cref="Show"/> and <see cref="Hide"/>.</summary>
        public bool IsVisible => Surface is not null;

        /// <summary>True once the compositor has configured the window, so it can be drawn.</summary>
        public bool IsConfigured { get; private protected set; }

        /// <summary>True while the window has keyboard focus.</summary>
        public bool HasFocus { get; private set; }

        /// <summary>The cursor shown while the pointer is over the content.</summary>
        public CursorShape Cursor {
            get => _cursor;
            set {
                _cursor = value;
                _cursorImage = null;
                System.CursorChanged (this);
            }
        }

        /// <summary>
        /// A custom cursor, replacing <see cref="Cursor"/> until that is set again. Pass the same instance
        /// each time to reuse its buffer.
        /// </summary>
        public CursorImage? CursorImage {
            get => _cursorImage;
            set {
                _cursorImage = value;
                System.CursorChanged (this);
            }
        }

        /// <summary>
        /// Says that text is being edited, so that an input method can compose into it, with the editing cursor
        /// at <paramref name="cursor"/> (logical units in the content) for it to put its suggestions by. Call
        /// again when editing moves to another field. Composed text arrives by <see cref="TextCommitted"/> and
        /// <see cref="PreeditChanged"/>; ordinary typing still comes as key events.
        /// </summary>
        public void StartTextInput (TextPurpose purpose, Rectangle cursor)
        {
            TextInputRequest = (purpose, cursor);
            foreach (var seat in System.Seats)
                seat.TextInput?.Start (this);
        }

        /// <summary>Reports that the editing cursor moved. Cheap when it has not.</summary>
        public void MoveTextCursor (Rectangle cursor)
        {
            if (TextInputRequest is not { } request)
                return;

            TextInputRequest = (request.Purpose, cursor);
            foreach (var seat in System.Seats)
                seat.TextInput?.Move (this);
        }

        /// <summary>Says that no text is being edited.</summary>
        public void StopTextInput ()
        {
            if (TextInputRequest is null)
                return;

            TextInputRequest = null;
            foreach (var seat in System.Seats)
                seat.TextInput?.Start (this);
        }

        internal (TextPurpose Purpose, Rectangle Cursor)? TextInputRequest { get; private set; }

        /// <summary>The popups currently shown on this window, oldest first.</summary>
        public IReadOnlyList<Popup> Popups => _popups;

        internal WlSurface? Surface { get; private set; }

        internal XdgSurface? XdgSurface { get; private set; }

        // Where the content sits inside the surface; non-zero when we draw decorations around it.
        internal virtual Insets Insets => default;

        internal Size FrameSize => new (_size.Width + Insets.Left + Insets.Right, _size.Height + Insets.Top + Insets.Bottom);

        /// <summary>Puts the window on screen. It is drawn once the compositor configures it.</summary>
        public void Show ()
        {
            ObjectDisposedException.ThrowIf (IsDisposed, this);
            if (IsVisible)
                return;

            // Before anything is created, so that a refusal leaves the window hidden.
            ValidateShow ();
            Surface = System.Compositor.CreateSurface ();
            System.Register (Surface, this);
            Surface.Enter += output => {
                if (output is not null && System.FindOutput (output) is { } found) {
                    _entered.Add (found);
                    CheckScale ();
                }
            };
            Surface.Leave += output => {
                _entered.RemoveAll (o => o.Proxy == output);
                CheckScale ();
            };
            Surface.PreferredBufferScale += factor => {
                _preferredScale = factor;
                CheckScale ();
            };

            if (System.Viewporter is { } viewporter) {
                _viewport = viewporter.GetViewport (Surface);
                if (System.FractionalScaleManager is { } manager) {
                    _fractional = manager.GetFractionalScale (Surface);
                    _fractional.PreferredScale += scale120 => {
                        _fractionalScale = scale120 / 120.0;
                        CheckScale ();
                    };
                }
            }

            _buffers = new BufferPool (System.Shm, () => System.Loop.Wake ());
            CreateShellSurface (Surface);

            // Committing without a buffer asks for the first configure.
            if (CommitsFirst)
                Surface.Commit ();
        }

        /// <summary>Takes the window off screen. It can be shown again.</summary>
        public void Hide ()
        {
            if (!IsVisible)
                return;

            // Popups must go first, newest first.
            while (_popups.Count > 0)
                _popups[^1].Hide ();

            System.Unregister (this, Surface!);
            DestroyShellSurface ();
            _fractional?.Destroy ();
            _viewport?.Destroy ();
            Surface!.Destroy ();
            _buffers!.Dispose ();
            _frameCallback = null;

            (_fractional, _viewport, XdgSurface, Surface, _buffers) = (null, null, null, null, null);
            IsConfigured = false;
            _entered.Clear ();
            (_fractionalScale, _preferredScale) = (0, 0);
            SetFocus (false);
            OnHidden ();
        }

        /// <summary>Asks for the content to be drawn again, on the next turn of the loop.</summary>
        public void Invalidate () => _dirty = true;

        /// <summary>
        /// Draws and sends the frame before returning, for code about to keep the UI thread busy. Does
        /// nothing before the first configure.
        /// </summary>
        public void PresentNow ()
        {
            _urgent = true;
            _dirty = true;
            RenderIfNeeded ();
            System.Connection.Flush ();
        }

        /// <summary>True after <see cref="Dispose"/>.</summary>
        public bool IsDisposed { get; private set; }

        /// <inheritdoc/>
        public void Dispose ()
        {
            if (IsDisposed)
                return;

            Hide ();
            IsDisposed = true;
            OnDisposed ();
            GC.SuppressFinalize (this);
        }

        internal void RenderIfNeeded ()
        {
            if (!_dirty || _rendering || !IsConfigured || Surface is not { } surface)
                return;
            // Wait for the compositor to ask for the next frame, so a busy UI does not outrun the screen.
            if (_frameCallback is not null && !_urgent)
                return;

            var scale = Scale;
            var frame = FrameSize;
            var width = Math.Max (1, (int) Math.Round (frame.Width * scale, MidpointRounding.AwayFromZero));
            var height = Math.Max (1, (int) Math.Round (frame.Height * scale, MidpointRounding.AwayFromZero));
            var buffer = _buffers!.Acquire (width, height);
            if (buffer is null)
                return;   // still dirty; a release wakes the loop

            _dirty = false;
            _urgent = false;
            _rendering = true;
            try {
                Paint (buffer, scale);
            } finally {
                _rendering = false;
            }

            // The handler may have hidden the window.
            if (Surface != surface)
                return;

            if (_viewport is not null && _fractionalScale > 0) {
                _viewport.SetDestination (frame.Width, frame.Height);
                if (surface.Version >= 3)
                    surface.SetBufferScale (1);
            } else if (surface.Version >= 3) {
                surface.SetBufferScale ((int) scale);
            }

            XdgSurface?.SetWindowGeometry (0, 0, frame.Width, frame.Height);
            surface.Attach (buffer.Proxy, 0, 0);
            if (surface.Version >= 4)
                surface.DamageBuffer (0, 0, width, height);
            else
                surface.Damage (0, 0, frame.Width, frame.Height);

            if (_frameCallback is null) {
                _frameCallback = surface.Frame ();
                _frameCallback.Done += _onFrameDone;
            }

            buffer.Busy = true;
            surface.Commit ();
        }

        internal void Add (Popup popup) => _popups.Add (popup);

        internal void Remove (Popup popup) => _popups.Remove (popup);

        internal void OutputRemoved (Output output)
        {
            if (_entered.Remove (output))
                CheckScale ();
        }

        internal void SetFocus (bool focused)
        {
            if (HasFocus == focused)
                return;

            HasFocus = focused;
            FocusChanged?.Invoke (focused);
        }

        // ── Input routing, in surface coordinates ───────────────────────────────

        internal virtual void OnPointerMove (Seat seat, double x, double y, Modifiers modifiers)
            => PointerMoved?.Invoke (new PointerMove (x - Insets.Left, y - Insets.Top, modifiers, seat.PressedButtons));

        internal virtual void OnPointerLeave (Seat seat) => PointerLeft?.Invoke ();

        internal virtual void OnPointerButton (Seat seat, double x, double y, PointerButtonCode button, bool pressed, Modifiers modifiers, uint serial)
            => PointerButton?.Invoke (new PointerButtonInput (x - Insets.Left, y - Insets.Top, button, pressed, modifiers, serial));

        internal virtual void OnScroll (double x, double y, double deltaX, double deltaY, Modifiers modifiers)
            => Scroll?.Invoke (new ScrollInput (x - Insets.Left, y - Insets.Top, deltaX, deltaY, modifiers));

        internal void OnTextCommitted (string text) => TextCommitted?.Invoke (text);

        internal void OnPreedit (Preedit preedit) => PreeditChanged?.Invoke (preedit);

        internal void OnDragOver (Drag drag) => DragOver?.Invoke (drag);

        internal void OnDragLeave () => DragLeave?.Invoke ();

        internal void OnDrop (Drag drag)
        {
            if (Dropped is { } handler)
                handler (drag);
            else
                drag.Accept = DragActions.None;
        }

        internal void OnKey (in KeyInput input, bool pressed)
        {
            if (pressed)
                KeyDown?.Invoke (input);
            else
                KeyUp?.Invoke (input);
        }

        internal void OnTouch (in TouchInput input)
            => Touch?.Invoke (input with { X = input.X - Insets.Left, Y = input.Y - Insets.Top });

        // ── For the kinds of window ─────────────────────────────────────────────

        // Toplevels and popups are xdg surfaces; layer surfaces replace these two.
        private protected virtual void CreateShellSurface (WlSurface surface)
        {
            XdgSurface = System.WmBase.GetXdgSurface (surface);
            XdgSurface.Configure += serial => {
                OnConfigure ();
                XdgSurface!.AckConfigure (serial);
                Configured ();
            };
            CreateRole (XdgSurface);
        }

        private protected virtual bool CommitsFirst => true;

        private protected virtual void DestroyShellSurface ()
        {
            DestroyRole ();
            XdgSurface!.Destroy ();
        }

        private protected virtual void CreateRole (XdgSurface surface) { }

        private protected virtual void DestroyRole () { }

        // A configure should be answered promptly, even if a frame callback is outstanding.
        private protected void Configured ()
        {
            IsConfigured = true;
            _urgent = true;
            _dirty = true;
        }

        private protected virtual void ValidateShow () { }

        private protected virtual bool AcceptsSize (Size size) => true;

        // What of a requested size is for us to decide.
        private protected virtual Size Constrain (Size requested) => requested;

        private protected virtual void OnConfigure () { }

        private protected virtual void OnSizeRequested () { }

        private protected virtual void OnHidden () { }

        private protected virtual void OnDisposed () { }

        private protected virtual void PaintDecorations (nint pixels, int width, int height, int stride, double scale) { }

        // A size the compositor chose.
        private protected void ApplySize (Size size)
        {
            if (size == _size)
                return;

            _size = size;
            Resized?.Invoke (size);
        }

        private unsafe void Paint (ShmBuffer buffer, double scale)
        {
            var insets = Insets;
            var left = (int) Math.Round (insets.Left * scale);
            var top = (int) Math.Round (insets.Top * scale);
            var right = (int) Math.Round (insets.Right * scale);
            var bottom = (int) Math.Round (insets.Bottom * scale);

            if (insets != default)
                PaintDecorations (buffer.Memory.Address, buffer.Width, buffer.Height, buffer.Stride, scale);

            var width = Math.Max (1, buffer.Width - left - right);
            var height = Math.Max (1, buffer.Height - top - bottom);
            var origin = buffer.Memory.Address + top * buffer.Stride + left * 4;
            Render?.Invoke (new Frame (origin, width, height, buffer.Stride, scale));
        }

        private void CheckScale ()
        {
            var scale = Scale;
            if (scale == _reportedScale)
                return;

            _reportedScale = scale;
            ScaleChanged?.Invoke (scale);
            Invalidate ();
        }
    }

    internal readonly record struct Insets (int Left, int Top, int Right, int Bottom);
}
