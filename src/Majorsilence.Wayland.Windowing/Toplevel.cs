using System.Drawing;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing.Input;

namespace Majorsilence.Wayland.Windowing
{
    /// <summary>A window's states as the compositor last reported them.</summary>
    [Flags]
    public enum ToplevelStates
    {
        /// <summary>None of the below.</summary>
        None = 0,
        /// <summary>Maximized.</summary>
        Maximized = 1,
        /// <summary>Full screen.</summary>
        Fullscreen = 2,
        /// <summary>The user is resizing it.</summary>
        Resizing = 4,
        /// <summary>It is the active window.</summary>
        Activated = 8,
        /// <summary>At least one edge is tiled against something.</summary>
        Tiled = 16,
        /// <summary>Not visible to the user.</summary>
        Suspended = 32
    }

    /// <summary>The edge or corner an interactive resize drags.</summary>
    public enum ResizeEdge
    {
        /// <summary>Top.</summary>
        Top = 1,
        /// <summary>Bottom.</summary>
        Bottom = 2,
        /// <summary>Left.</summary>
        Left = 4,
        /// <summary>Top left.</summary>
        TopLeft = 5,
        /// <summary>Bottom left.</summary>
        BottomLeft = 6,
        /// <summary>Right.</summary>
        Right = 8,
        /// <summary>Top right.</summary>
        TopRight = 9,
        /// <summary>Bottom right.</summary>
        BottomRight = 10
    }

    /// <summary>
    /// A top-level window. Wayland gives applications no say in, or knowledge of, where it is on screen.
    /// </summary>
    public sealed class Toplevel : Window
    {
        private XdgToplevel? _toplevel;

        internal XdgToplevel? XdgToplevel => _toplevel;
        private ZxdgToplevelDecorationV1? _decoration;
        private bool _serverDecorated;
        private DecorationMode _decorations = DecorationMode.Automatic;
        private string _title = string.Empty;
        private string _appId = string.Empty;
        private Size _minimum;
        private Size _maximum;
        private bool _resizable = true;
        private Toplevel? _parent;
        private Size _pendingSize;
        private ToplevelStates _pendingStates;
        private Size _restoreSize;
        private bool _wantMaximized;
        private bool _wantFullscreen;
        private bool _modal;
        private XdgDialogV1? _dialog;
        private IReadOnlyList<IconImage> _icon = [];
        private FramePart _hover = FramePart.Content;
        private bool _pointerInContent;

        internal Toplevel (WindowSystem system) : base (system) { }

        /// <summary>The user asked to close the window. Nothing happens unless a handler does it.</summary>
        public event Action? CloseRequested;

        /// <summary>Raised when <see cref="States"/> changes.</summary>
        public event Action<ToplevelStates>? StatesChanged;

        /// <summary>The states from the last configure.</summary>
        public ToplevelStates States { get; private set; }

        /// <summary>The title shown by the compositor.</summary>
        public string Title {
            get => _title;
            set {
                _title = value ?? string.Empty;
                _toplevel?.SetTitle (_title);
            }
        }

        /// <summary>Identifies the application, matching its <c>.desktop</c> file name; it picks the icon.</summary>
        public string AppId {
            get => _appId;
            set {
                _appId = value ?? string.Empty;
                if (_appId.Length > 0)
                    _toplevel?.SetAppId (_appId);
            }
        }

        /// <summary>The smallest content size the user may resize to; empty for no limit.</summary>
        public Size MinimumSize {
            get => _minimum;
            set {
                _minimum = value;
                ApplyLimits ();
            }
        }

        /// <summary>The largest content size the user may resize to; empty for no limit.</summary>
        public Size MaximumSize {
            get => _maximum;
            set {
                _maximum = value;
                ApplyLimits ();
            }
        }

        /// <summary>Whether the user may resize the window.</summary>
        public bool Resizable {
            get => _resizable;
            set {
                _resizable = value;
                ApplyLimits ();
                Invalidate ();
            }
        }

        /// <summary>The window this one stays above, such as a dialog's owner.</summary>
        public Toplevel? Parent {
            get => _parent;
            set {
                _parent = value;
                _toplevel?.SetParent (value?._toplevel);
            }
        }

        /// <summary>
        /// Tells the compositor this window must be dealt with before its <see cref="Parent"/>, where it can be
        /// told (<c>xdg-dialog</c>). Keeping input from the parent is still up to the application.
        /// </summary>
        public bool Modal {
            get => _modal;
            set {
                _modal = value;
                ApplyModal ();
            }
        }

        /// <summary>
        /// The window's icon, in as many sizes as are to hand; empty for the application's usual one. Compositors
        /// without <c>xdg-toplevel-icon</c>, GNOME among them, take the icon from the <c>.desktop</c> file
        /// matching <see cref="AppId"/> instead.
        /// </summary>
        public IReadOnlyList<IconImage> Icon {
            get => _icon;
            set {
                ArgumentNullException.ThrowIfNull (value);
                var had = _icon.Count > 0;
                _icon = value;
                if (had || value.Count > 0)
                    ApplyIcon ();
            }
        }

        /// <summary>
        /// Asks for the window to be raised and given focus (<c>xdg-activation</c>). The compositor decides:
        /// generally it agrees when the request follows the user's input to this application, and otherwise may
        /// only draw attention to the window.
        /// </summary>
        public void Activate ()
        {
            if (Surface is not { } surface || System.Activation is not { } activation)
                return;

            var token = activation.GetActivationToken ();
            if (System.InputSeat is { } seat) {
                token.SetSerial (seat.LastSerial, seat.Proxy);
                if (seat.KeyboardFocus?.Surface is { } from)
                    token.SetSurface (from);
            }

            token.Done += value => {
                token.Destroy ();
                // Still the same showing of the window?
                if (Surface == surface)
                    activation.Activate (value, surface);
            };
            token.Commit ();
        }

        /// <summary>Who draws the title bar and border. Set before <see cref="Window.Show"/>.</summary>
        public DecorationMode Decorations {
            get => _decorations;
            set {
                if (IsVisible)
                    throw new InvalidOperationException ("Decorations cannot change while the window is shown.");
                _decorations = value;
            }
        }

        /// <summary>True when this library is drawing the title bar and border.</summary>
        public bool HasClientDecorations
            => _decorations != DecorationMode.None && !_serverDecorated && !States.HasFlag (ToplevelStates.Fullscreen);

        internal override Insets Insets => HasClientDecorations ? BasicDecorations.Insets : default;

        /// <summary>Maximizes the window.</summary>
        public void Maximize ()
        {
            _wantMaximized = true;
            _toplevel?.SetMaximized ();
        }

        /// <summary>Restores a maximized window.</summary>
        public void Unmaximize ()
        {
            _wantMaximized = false;
            _toplevel?.UnsetMaximized ();
        }

        /// <summary>Fills a screen.</summary>
        public void Fullscreen ()
        {
            _wantFullscreen = true;
            _toplevel?.SetFullscreen (null);
        }

        /// <summary>Leaves full screen.</summary>
        public void Unfullscreen ()
        {
            _wantFullscreen = false;
            _toplevel?.UnsetFullscreen ();
        }

        /// <summary>Minimizes the window. Wayland offers no way to restore it or to learn that it was.</summary>
        public void Minimize () => _toplevel?.SetMinimized ();

        /// <summary>Lets the user drag the window. Call while handling a button press.</summary>
        public void BeginMove ()
        {
            if (_toplevel is not null && System.InputSeat is { } seat)
                _toplevel.Move (seat.Proxy, seat.LastPressSerial);
        }

        /// <summary>Lets the user resize the window. Call while handling a button press.</summary>
        public void BeginResize (ResizeEdge edge)
        {
            if (_toplevel is not null && System.InputSeat is { } seat)
                _toplevel.Resize (seat.Proxy, seat.LastPressSerial, (XdgToplevelResizeEdge) edge);
        }

        /// <summary>
        /// Names the window to other processes, such as a desktop portal that should put a dialog over it
        /// (<c>xdg-foreign</c>). <paramref name="named"/> receives the handle on the window system's thread.
        /// Keep the result until the handle is no longer needed. Null if the window is hidden or the
        /// compositor cannot do this.
        /// </summary>
        public IDisposable? Export (Action<string> named)
        {
            ArgumentNullException.ThrowIfNull (named);
            if (Surface is not { } surface || System.Exporter is not { } exporter)
                return null;

            var exported = exporter.ExportToplevel (surface);
            exported.HandleEvent += handle => named (handle);
            return new Exported (exported);
        }

        private sealed class Exported (ZxdgExportedV2 proxy) : IDisposable
        {
            public void Dispose () => proxy.Destroy ();
        }

        private protected override void CreateRole (XdgSurface surface)
        {
            _toplevel = surface.GetToplevel ();
            _toplevel.Configure += OnToplevelConfigure;
            _toplevel.Close += () => CloseRequested?.Invoke ();

            if (_title.Length > 0)
                _toplevel.SetTitle (_title);
            if (_appId.Length > 0)
                _toplevel.SetAppId (_appId);
            if (_parent?._toplevel is { } parent)
                _toplevel.SetParent (parent);

            _serverDecorated = false;
            if (_decorations != DecorationMode.Client && System.DecorationManager is { } manager) {
                _decoration = manager.GetToplevelDecoration (_toplevel);
                _decoration.Configure += mode => _serverDecorated = mode == ZxdgToplevelDecorationV1Mode.ServerSide;
                // With None, asking for client side stops the compositor adding its own.
                _decoration.SetMode (_decorations == DecorationMode.None
                    ? ZxdgToplevelDecorationV1Mode.ClientSide
                    : ZxdgToplevelDecorationV1Mode.ServerSide);
            }

            ApplyLimits ();
            ApplyModal ();
            if (_icon.Count > 0)
                ApplyIcon ();
            if (System.StartupActivationToken is { Length: > 0 } startup && System.Activation is { } activator) {
                System.StartupActivationToken = null;
                activator.Activate (startup, Surface!);
            }

            if (_wantMaximized)
                _toplevel.SetMaximized ();
            if (_wantFullscreen)
                _toplevel.SetFullscreen (null);
        }

        private protected override void DestroyRole ()
        {
            _dialog?.Destroy ();
            _decoration?.Destroy ();
            _toplevel?.Destroy ();
            (_dialog, _decoration, _toplevel) = (null, null, null);
        }

        private void ApplyModal ()
        {
            if (_toplevel is null || System.DialogManager is not { } manager)
                return;

            if (_modal) {
                _dialog ??= manager.GetXdgDialog (_toplevel);
                _dialog.SetModal ();
            } else {
                _dialog?.UnsetModal ();
            }
        }

        private void ApplyIcon ()
        {
            if (_toplevel is null || System.IconManager is not { } manager)
                return;

            if (_icon.Count == 0) {
                manager.SetIcon (_toplevel, null);
            } else {
                var icon = manager.CreateIcon ();
                var buffers = new List<ShmBuffer> (_icon.Count);
                foreach (var image in _icon) {
                    var buffer = new ShmBuffer (System.Shm, image.Size, image.Size, static () => { });
                    image.Pixels.CopyTo (buffer.Memory.AsSpan ());
                    icon.AddBuffer (buffer.Proxy, 1);
                    buffers.Add (buffer);
                }

                manager.SetIcon (_toplevel, icon);
                // The icon stays set; its buffers may go only after the object that referred to them.
                icon.Destroy ();
                foreach (var buffer in buffers)
                    buffer.Dispose ();
            }

            // Takes effect with the next commit.
            Invalidate ();
        }

        private protected override void OnHidden ()
        {
            States = ToplevelStates.None;
            _pendingStates = ToplevelStates.None;
            _pendingSize = Size.Empty;
        }

        private protected override void OnSizeRequested () => ApplyLimits ();

        // A maximized or full screen window must keep the compositor's size, so a size set then is what
        // the window returns to instead.
        private protected override bool AcceptsSize (Size size)
        {
            if (!IsConfigured || (States & (ToplevelStates.Maximized | ToplevelStates.Fullscreen)) == 0)
                return true;

            _restoreSize = size;
            return false;
        }

        private protected override void OnDisposed () => System.Forget (this);

        private void OnToplevelConfigure (int width, int height, ReadOnlySpan<byte> states)
        {
            _pendingSize = new Size (width, height);
            var result = ToplevelStates.None;
            for (var i = 0; i + 4 <= states.Length; i += 4) {
                result |= (XdgToplevelState) BitConverter.ToUInt32 (states.Slice (i)) switch {
                    XdgToplevelState.Maximized => ToplevelStates.Maximized,
                    XdgToplevelState.Fullscreen => ToplevelStates.Fullscreen,
                    XdgToplevelState.Resizing => ToplevelStates.Resizing,
                    XdgToplevelState.Activated => ToplevelStates.Activated,
                    XdgToplevelState.TiledLeft or XdgToplevelState.TiledRight
                        or XdgToplevelState.TiledTop or XdgToplevelState.TiledBottom => ToplevelStates.Tiled,
                    XdgToplevelState.Suspended => ToplevelStates.Suspended,
                    _ => ToplevelStates.None
                };
            }

            _pendingStates = result;
        }

        // xdg_toplevel.configure only proposes; xdg_surface.configure is where it takes effect.
        private protected override void OnConfigure ()
        {
            const ToplevelStates constrained = ToplevelStates.Maximized | ToplevelStates.Fullscreen | ToplevelStates.Tiled;
            var previous = States;
            if ((previous & constrained) == 0 && (_pendingStates & constrained) != 0)
                _restoreSize = Size;

            States = _pendingStates;

            // The proposed size is for the whole window, decorations included. Zero means "you choose".
            var insets = Insets;
            var chosen = Size;
            if (_pendingSize.Width > 0)
                chosen.Width = Math.Max (1, _pendingSize.Width - insets.Left - insets.Right);
            else if ((previous & constrained) != 0 && (States & constrained) == 0 && !_restoreSize.IsEmpty)
                chosen.Width = _restoreSize.Width;
            if (_pendingSize.Height > 0)
                chosen.Height = Math.Max (1, _pendingSize.Height - insets.Top - insets.Bottom);
            else if ((previous & constrained) != 0 && (States & constrained) == 0 && !_restoreSize.IsEmpty)
                chosen.Height = _restoreSize.Height;

            ApplySize (chosen);
            if (previous != States)
                StatesChanged?.Invoke (States);
        }

        private void ApplyLimits ()
        {
            if (_toplevel is null)
                return;

            var minimum = _resizable ? _minimum : Size;
            var maximum = _resizable ? _maximum : Size;
            var insets = Insets;
            var horizontal = insets.Left + insets.Right;
            var vertical = insets.Top + insets.Bottom;
            _toplevel.SetMinSize (minimum.Width > 0 ? minimum.Width + horizontal : 0, minimum.Height > 0 ? minimum.Height + vertical : 0);
            _toplevel.SetMaxSize (maximum.Width > 0 ? maximum.Width + horizontal : 0, maximum.Height > 0 ? maximum.Height + vertical : 0);
        }

        private protected override void PaintDecorations (nint pixels, int width, int height, int stride, double scale)
            => BasicDecorations.Paint (pixels, width, height, stride, scale, States.HasFlag (ToplevelStates.Activated), _resizable);

        // ── Pointer over our own frame ──────────────────────────────────────────

        internal override void OnPointerMove (Seat seat, double x, double y, Modifiers modifiers)
        {
            var part = HitTest (x, y);
            // A press that began in the content keeps the pointer there until released, as a drag must.
            if (_pointerInContent && seat.PressedButtons != PointerButtons.None)
                part = FramePart.Content;

            var changed = part != _hover;
            _hover = part;

            if (part == FramePart.Content) {
                if (changed || !_pointerInContent)
                    seat.ShowCursor (this, null);
                _pointerInContent = true;
                base.OnPointerMove (seat, x, y, modifiers);
                return;
            }

            if (_pointerInContent) {
                _pointerInContent = false;
                base.OnPointerLeave (seat);
            }

            seat.ShowCursor (this, part switch {
                FramePart.Top => CursorShape.ResizeNorth,
                FramePart.Bottom => CursorShape.ResizeSouth,
                FramePart.Left => CursorShape.ResizeWest,
                FramePart.Right => CursorShape.ResizeEast,
                FramePart.TopLeft => CursorShape.ResizeNorthWest,
                FramePart.TopRight => CursorShape.ResizeNorthEast,
                FramePart.BottomLeft => CursorShape.ResizeSouthWest,
                FramePart.BottomRight => CursorShape.ResizeSouthEast,
                _ => CursorShape.Default
            });
        }

        internal override void OnPointerLeave (Seat seat)
        {
            _hover = FramePart.Content;
            if (_pointerInContent) {
                _pointerInContent = false;
                base.OnPointerLeave (seat);
            }
        }

        internal override void OnPointerButton (Seat seat, double x, double y, PointerButtonCode button, bool pressed, Modifiers modifiers, uint serial)
        {
            var part = _pointerInContent ? FramePart.Content : HitTest (x, y);
            if (part == FramePart.Content) {
                base.OnPointerButton (seat, x, y, button, pressed, modifiers, serial);
                return;
            }

            if (button == PointerButtonCode.Right && pressed && part == FramePart.Title) {
                _toplevel?.ShowWindowMenu (seat.Proxy, serial, (int) x, (int) y);
                return;
            }

            if (button != PointerButtonCode.Left)
                return;

            if (!pressed) {   // buttons act on release, like everywhere else
                if (part == FramePart.Close)
                    CloseRequested?.Invoke ();
                else if (part == FramePart.Minimize)
                    Minimize ();
                else if (part == FramePart.Maximize) {
                    if (States.HasFlag (ToplevelStates.Maximized))
                        Unmaximize ();
                    else
                        Maximize ();
                }

                return;
            }

            switch (part) {
                case FramePart.Title: BeginMove (); break;
                case FramePart.Top: BeginResize (ResizeEdge.Top); break;
                case FramePart.Bottom: BeginResize (ResizeEdge.Bottom); break;
                case FramePart.Left: BeginResize (ResizeEdge.Left); break;
                case FramePart.Right: BeginResize (ResizeEdge.Right); break;
                case FramePart.TopLeft: BeginResize (ResizeEdge.TopLeft); break;
                case FramePart.TopRight: BeginResize (ResizeEdge.TopRight); break;
                case FramePart.BottomLeft: BeginResize (ResizeEdge.BottomLeft); break;
                case FramePart.BottomRight: BeginResize (ResizeEdge.BottomRight); break;
            }
        }

        internal override void OnScroll (double x, double y, double deltaX, double deltaY, Modifiers modifiers)
        {
            if (_pointerInContent)
                base.OnScroll (x, y, deltaX, deltaY, modifiers);
        }

        private FramePart HitTest (double x, double y)
        {
            if (!HasClientDecorations)
                return FramePart.Content;

            var frame = FrameSize;
            var maximized = (States & ToplevelStates.Maximized) != 0;
            return BasicDecorations.HitTest (x, y, frame.Width, frame.Height, _resizable && !maximized);
        }
    }
}
