using System.Drawing;
using System.Runtime.CompilerServices;
using Majorsilence.Forms.Backends;
using Majorsilence.Wayland.Windowing;
using Majorsilence.Wayland.Windowing.Input;
using SkiaSharp;
using CursorImage = Majorsilence.Wayland.Windowing.Input.CursorImage;
using CursorType = Majorsilence.Forms.Backends.CursorType;
using MF = Majorsilence.Forms;
using WindowEdge = Majorsilence.Forms.Backends.WindowEdge;

namespace Majorsilence.Forms.Wayland
{
    // One Forms window. The Wayland window behind it is created when first shown and discarded on close, so
    // a closed form can be shown again; the settings live here.
    internal sealed class WaylandWindowHost : IWindowBackend
    {
        private static readonly ConditionalWeakTable<SKBitmap, CursorImage> custom_cursors = new ();

        private readonly WaylandPlatformBackend _backend;
        private readonly MF.WindowBase _owner;
        private readonly bool _isPopup;

        private Window? _window;
        private Point _location;
        private Size _size = new (800, 600);
        private Size _minimum;
        private Size _maximum;
        private string _title = string.Empty;
        private bool _canResize = true;
        private bool _systemDecorations;
        private CursorShape _cursor = CursorShape.Default;
        private CursorImage? _cursorImage;
        private IReadOnlyList<IconImage> _icon = [];
        private double _opacity = 1;
        private FormWindowState _requestedState = FormWindowState.Normal;
        private bool _applyingSize;
        private bool _closing;

        private Point _pointer;
        private MF.MouseButtons _pressed;
        private bool _dragging;
        private int? _touch;
        private TextInputKind? _textInput;
        private Preedit _preedit;
        private Drag? _dragged;
        private MF.DataObject? _draggedData;

        public WaylandWindowHost (WaylandPlatformBackend backend, MF.WindowBase owner, bool isPopup)
        {
            _backend = backend;
            _owner = owner;
            _isPopup = isPopup;
        }

        // The window behind this one, once shown.
        internal Window? PresentedWindow => _window;

        // Set for a form that is part of the desktop.
        internal LayerOptions? Layer { get; set; }

        /// <summary>The window it is to stay over without holding that up.</summary>
        internal WaylandWindowHost? Over { get; set; }

        // Set for a form that covers a screen while the session is locked.
        internal (SessionLock Session, Output Output)? Lock { get; set; }

        // ── Geometry ─────────────────────────────────────────────────────────────

        public Point Location {
            get => _location;
            set {
                if (_location == value)
                    return;

                _location = value;
                if (_window is Popup popup && popup.IsVisible)
                    popup.Placement = Placement ((WaylandWindowHost) ParentHost ()!);
            }
        }

        public Size Size {
            get => _window is { IsConfigured: true } window ? window.Size : _size;
            set {
                value = Clamp (value);
                _size = value;
                if (_window is null)
                    return;

                _applyingSize = true;
                try {
                    _window.Size = value;
                } finally {
                    _applyingSize = false;
                }
            }
        }

        public Size ClientSize => Size;

        public double Scaling {
            get {
                if (_window is { } window)
                    return window.Scale;

                var outputs = _backend.System.Outputs;
                return outputs.Count > 0 ? outputs[0].IntegerScale : 1;
            }
        }

        // Screen coordinates are desktop (device) pixels, client ones logical.
        public Point PointToClient (Point screen) => ToLogical (new Point (screen.X - _location.X, screen.Y - _location.Y), Scaling);

        public Point PointToScreen (Point client)
        {
            var device = Device (client.X, client.Y);
            return new Point (_location.X + device.X, _location.Y + device.Y);
        }

        private static Point ToLogical (Point device, double scale)
            => new ((int) Math.Round (device.X / scale), (int) Math.Round (device.Y / scale));

        // ── Lifecycle ────────────────────────────────────────────────────────────

        public bool ShowActivated { get; set; } = true;

        public void Show ()
        {
            if (_isPopup)
                ShowPopup ();
            else
                ShowToplevel (null, modal: false);
        }

        public void ShowDialog (IWindowBackend? owner)
        {
            if (_isPopup)
                ShowPopup ();
            else
                ShowToplevel (owner as WaylandWindowHost, modal: owner is not null);
        }

        public void Hide () => _window?.Hide ();

        public void Close ()
        {
            if (_closing)
                return;

            _closing = true;
            try {
                if (_owner.OnBackendClosing ())   // true == cancelled
                    return;

                var window = _window;
                _window = null;
                window?.Dispose ();
                _owner.OnBackendClosed ();
            } finally {
                _closing = false;
            }
        }

        public void Activate () => (_window as Toplevel)?.Activate ();

        private void ShowLayer (LayerOptions options)
        {
            if (_window is not LayerSurface surface) {
                surface = _backend.System.CreateLayerSurface (options.Layer, options.Name);
                _window = surface;
                surface.Closed += Close;
                Wire (surface);
                Apply (surface);
            }

            // Every time, as one that was hidden may be shown somewhere else.
            surface.Layer = options.Layer;
            surface.Anchor = options.Anchor;
            surface.Margin = options.Margin;
            surface.ExclusiveZone = options.ExclusiveZone;
            surface.Keyboard = options.Keyboard;
            surface.Show ();
        }

        private void ShowToplevel (WaylandWindowHost? owner, bool modal)
        {
            if (Lock is var (session, output)) {
                if (_window is not LockSurface cover) {
                    cover = session.CreateSurface (output);
                    _window = cover;
                    Wire (cover);
                    Apply (cover);
                }

                cover.Show ();
                return;
            }

            if (Layer is { } layer) {
                ShowLayer (layer);
                return;
            }

            if (_window is not Toplevel toplevel) {
                toplevel = _backend.System.CreateToplevel ();
                _window = toplevel;
                toplevel.Decorations = _systemDecorations ? DecorationMode.Automatic : DecorationMode.None;
                toplevel.Title = _title;
                toplevel.AppId = AppId ();
                toplevel.CloseRequested += () => {
                    if (Enabled)
                        Close ();
                };
                Wire (toplevel);
                Apply (toplevel);

                if (_requestedState == FormWindowState.Maximized)
                    toplevel.Maximize ();
            }

            toplevel.Parent = (owner ?? Over)?._window as Toplevel;
            toplevel.Modal = modal;
            toplevel.Show ();
        }

        private void ShowPopup ()
        {
            // A popup without a window to hang from has nowhere to go.
            if (ParentHost () is not { _window: { IsVisible: true } parent } host)
                return;

            // The parent may be a different window from the last time.
            if (_window is not Popup popup || popup.Parent != parent) {
                _window?.Dispose ();
                popup = _backend.System.CreatePopup (parent);
                _window = popup;
                popup.Dismissed += OnDismissed;
                popup.Displaced += () => _backend.Post (() => {
                    if (!popup.IsVisible && _window == popup)
                        _owner.Hide ();
                });
                Wire (popup);
                Apply (popup);
            }

            // A menu takes the keyboard and closes on an outside click; a tool tip must do neither.
            popup.Grabs = ShowActivated;
            popup.Placement = Placement (host);
            popup.Show ();
        }

        // The compositor closed the popup chain, usually because of a click outside the application.
        private void OnDismissed ()
        {
            MF.Application.ClosePopups (reason: MF.ToolStripDropDownCloseReason.AppFocusChange);
            if (_window is { IsVisible: false })
                _owner.Hide ();
        }

        private WaylandWindowHost? ParentHost ()
            => (_owner as MF.PopupWindow)?.ParentWindow.PresentationWindow.Backend as WaylandWindowHost;

        // Location is in the made-up screen coordinates; the compositor wants it relative to the parent, in
        // logical units.
        private PopupPlacement Placement (WaylandWindowHost parent) => new () {
            AnchorRectangle = new Rectangle (parent.PointToClient (_location), new Size (1, 1)),
            Anchor = Edges.Top | Edges.Left,
            Gravity = Edges.Bottom | Edges.Right
        };

        private static string AppId ()
            => WaylandApplication.ApplicationId ?? Path.GetFileNameWithoutExtension (Environment.ProcessPath) ?? "majorsilence-forms";

        private void Apply (Window window)
        {
            _applyingSize = true;
            try {
                window.Size = Clamp (_size);
            } finally {
                _applyingSize = false;
            }

            if (_cursorImage is not null)
                window.CursorImage = _cursorImage;
            else
                window.Cursor = _cursor;

            if (_textInput is { } kind)
                window.StartTextInput (WaylandKeyInterop.ToPurpose (kind), CaretRectangle ());

            if (window is Toplevel toplevel) {
                toplevel.MinimumSize = _minimum;
                toplevel.MaximumSize = _maximum;
                toplevel.Resizable = _canResize;
                toplevel.Icon = _icon;
            }
        }

        // ── Appearance / behaviour ───────────────────────────────────────────────

        public string Title {
            set {
                _title = value ?? string.Empty;
                if (_window is Toplevel toplevel)
                    toplevel.Title = _title;
            }
        }

        // Wayland offers applications no always-on-top and no say over the task bar.
        public bool Topmost { get; set; }

        public bool ShowInTaskbar { get; set; } = true;

        public void SetSystemDecorations (bool useSystemDecorations)
        {
            _systemDecorations = useSystemDecorations;
            if (_window is Toplevel { IsVisible: false } toplevel)
                toplevel.Decorations = useSystemDecorations ? DecorationMode.Automatic : DecorationMode.None;
        }

        public void SetCursor (CursorType cursor)
        {
            _cursor = WaylandKeyInterop.ToShape (cursor);
            _cursorImage = null;
            if (_window is not null)
                _window.Cursor = _cursor;
        }

        public void SetCustomCursor (SKBitmap image, Point hotSpot)
        {
            ArgumentNullException.ThrowIfNull (image);
            _cursorImage = custom_cursors.GetValue (image, bitmap => ToCursor (bitmap, hotSpot));
            if (_window is not null)
                _window.CursorImage = _cursorImage;
        }

        public void SetIcon (byte[]? iconPng)
        {
            _icon = ToIcon (iconPng);
            if (_window is Toplevel toplevel)
                toplevel.Icon = _icon;
        }

        public Size MinimumSize {
            set {
                _minimum = value;
                if (_window is Toplevel toplevel)
                    toplevel.MinimumSize = value;
            }
        }

        public Size MaximumSize {
            set {
                _maximum = value;
                if (_window is Toplevel toplevel)
                    toplevel.MaximumSize = value;
            }
        }

        public bool CanResize {
            get => _canResize;
            set {
                _canResize = value;
                if (_window is Toplevel toplevel)
                    toplevel.Resizable = value;
            }
        }

        public double Opacity {
            get => _opacity;
            set {
                _opacity = Math.Clamp (value, 0, 1);
                _window?.Invalidate ();
            }
        }

        public FormWindowState WindowState {
            get {
                if (_window is Toplevel { IsConfigured: true } toplevel) {
                    // Whether a window was restored from minimized is not reported; activation implies it.
                    if (_requestedState == FormWindowState.Minimized && !toplevel.HasFocus)
                        return FormWindowState.Minimized;
                    return (toplevel.States & ToplevelStates.Maximized) != 0 ? FormWindowState.Maximized : FormWindowState.Normal;
                }

                return _requestedState;
            }
            set {
                _requestedState = value;
                if (_window is not Toplevel toplevel)
                    return;

                if (value == FormWindowState.Maximized)
                    toplevel.Maximize ();
                else if (value == FormWindowState.Minimized)
                    toplevel.Minimize ();
                else
                    toplevel.Unmaximize ();   // restoring from minimized is not possible on Wayland
            }
        }

        public bool Enabled { get; set; } = true;

        // ── Drag (custom chrome) ─────────────────────────────────────────────────

        // When and where the window was last taken hold of to be moved.
        private (long Time, Point At)? _held;

        public void BeginMoveDrag ()
        {
            // The second press of a double click on what moves the window, which is its title bar.
            var again = _held is { } held && Environment.TickCount64 - held.Time <= MF.SystemInformation.DoubleClickTime
                && Math.Abs (_pointer.X - held.At.X) + Math.Abs (_pointer.Y - held.At.Y) <= 8 * Scaling;
            _held = again ? null : (Environment.TickCount64, _pointer);
            if (again && _canResize && _owner is MF.Form { MaximizeBox: true } form) {
                form.WindowState = form.WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized;
                return;
            }

            if (_window is Toplevel toplevel) {
                _dragging = true;
                toplevel.BeginMove ();
            }
        }

        public void BeginResizeDrag (WindowEdge edge)
        {
            if (_window is Toplevel toplevel) {
                _dragging = true;
                toplevel.BeginResize (WaylandKeyInterop.ToEdge (edge));
            }
        }

        // ── Input methods ────────────────────────────────────────────────────────

        public void SetTextInputActive (bool active, TextInputKind kind)
        {
            _textInput = active ? kind : null;
            _preedit = default;
            if (_window is not { } window)
                return;

            if (active)
                window.StartTextInput (WaylandKeyInterop.ToPurpose (kind), CaretRectangle ());
            else
                window.StopTextInput ();
        }

        private Rectangle CaretRectangle () => _owner.TryGetCaretRectangleLogical () ?? new Rectangle (0, 0, 1, 1);

        private void OnTextCommitted (string text)
        {
            if (Enabled)
                _owner.HandleTextInput (text);
        }

        private void OnPreeditChanged (Preedit preedit)
        {
            var had = !string.IsNullOrEmpty (_preedit.Text);
            _preedit = preedit;
            if (had || !string.IsNullOrEmpty (preedit.Text))
                _window?.Invalidate ();
        }

        // Forms has nowhere to show text still being composed, so it is drawn here, over the caret.
        private void DrawPreedit (SKCanvas canvas, double scale)
        {
            if (_textInput is null || string.IsNullOrEmpty (_preedit.Text))
                return;

            var caret = CaretRectangle ();
            // The default face need not have the script being typed.
            var character = _preedit.Text.EnumerateRunes ().FirstOrDefault (r => !r.IsAscii).Value;
            using var typeface = character > 0 ? SKFontManager.Default.MatchCharacter (character) : null;
            using var font = new SKFont (typeface ?? SKTypeface.Default, Math.Max (12, caret.Height * 0.7f));
            using var paint = new SKPaint { IsAntialias = true };

            var width = font.MeasureText (_preedit.Text);
            var x = Math.Max (0, Math.Min (caret.X, Size.Width - width - 2));
            var baseline = caret.Y + (caret.Height - font.Metrics.Ascent - font.Metrics.Descent) / 2;

            canvas.Save ();
            canvas.ResetMatrix ();
            canvas.Scale ((float) scale);
            paint.Color = SKColors.White;
            canvas.DrawRect (x, caret.Y, width + 2, caret.Height, paint);
            paint.Color = SKColors.Black;
            canvas.DrawText (_preedit.Text, x + 1, baseline, SKTextAlign.Left, font, paint);
            canvas.DrawRect (x, caret.Y + caret.Height - 1, width + 2, 1, paint);
            // Where within it the next character goes.
            if (_preedit.CursorBegin >= 0 && _preedit.CursorBegin <= _preedit.Text.Length) {
                var cursor = x + 1 + font.MeasureText (_preedit.Text.AsSpan (0, _preedit.CursorBegin));
                canvas.DrawRect (cursor, caret.Y + 2, 1, caret.Height - 4, paint);
            }

            canvas.Restore ();
        }

        // ── Rendering ────────────────────────────────────────────────────────────

        public void Invalidate () => _window?.Invalidate ();

        public void PresentNow () => _window?.PresentNow ();

        private void Render (Frame frame)
        {
            var info = new SKImageInfo (frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create (info, frame.Pixels, frame.Stride);
            if (surface is null)
                return;

            var canvas = surface.Canvas;
            canvas.Clear (SKColors.Transparent);
            _owner.RenderFrame (new Majorsilence.Forms.Drawing.Rendering.RenderCanvas (canvas), frame.Width, frame.Height, frame.Scale);

            if (_textInput is not null) {
                // Whatever moved the caret also asked for this frame.
                _window?.MoveTextCursor (CaretRectangle ());
                DrawPreedit (canvas, frame.Scale);
            }

            if (_opacity < 1) {
                using var paint = new SKPaint { BlendMode = SKBlendMode.DstIn, Color = SKColors.Black.WithAlpha ((byte) Math.Round (_opacity * 255)) };
                canvas.ResetMatrix ();
                canvas.DrawRect (0, 0, frame.Width, frame.Height, paint);
            }

            canvas.Flush ();
        }

        // ── File/folder pickers ──────────────────────────────────────────────────

        public Task<string[]> ShowOpenFileDialog (OpenFileRequest request)
        {
            ArgumentNullException.ThrowIfNull (request);
            return Choose (new PortalRequest {
                Title = request.Title,
                Multiple = request.AllowMultiple,
                Folder = request.InitialDirectory,
                Filters = request.Filters,
                FilterIndex = request.FilterIndex
            });
        }

        public async Task<string?> ShowSaveFileDialog (SaveFileRequest request)
        {
            ArgumentNullException.ThrowIfNull (request);
            // The suggestion may carry a folder of its own.
            var suggested = request.SuggestedFileName;
            var chosen = await Choose (new PortalRequest {
                Save = true,
                Title = request.Title,
                Folder = Path.GetDirectoryName (suggested) is { Length: > 0 } folder && Directory.Exists (folder) ? folder : request.InitialDirectory,
                FileName = Path.GetFileName (suggested),
                Filters = request.Filters,
                FilterIndex = request.FilterIndex
            });
            return chosen.Length > 0 ? chosen[0] : null;
        }

        public async Task<string?> ShowOpenFolderDialog (FolderDialogRequest request)
        {
            ArgumentNullException.ThrowIfNull (request);
            var chosen = await Choose (new PortalRequest { Directory = true, Title = request.Title, Folder = request.InitialDirectory });
            return chosen.Length > 0 ? chosen[0] : null;
        }

        // The desktop's own dialog, in another process. The window takes no input meanwhile, and the task
        // completes on the UI thread.
        private Task<string[]> Choose (PortalRequest request)
        {
            var done = new TaskCompletionSource<string[]> ();
            var address = _backend.PortalBusAddress;
            var wasEnabled = Enabled;
            Enabled = false;
            IDisposable? export = null;

            void Start (string parent) => Task.Run (async () => {
                string[] chosen = [];
                Exception? failure = null;
                try {
                    chosen = await PortalFileChooser.ChooseAsync (address, parent, request).ConfigureAwait (false);
                } catch (Exception ex) {
                    failure = ex;
                }

                _backend.Post (() => {
                    export?.Dispose ();
                    Enabled = wasEnabled;
                    if (failure is null)
                        done.TrySetResult (chosen);
                    else
                        done.TrySetException (failure);
                });
            });

            // The portal needs a name for the window to put its dialog over.
            if (_window is Toplevel { IsVisible: true } toplevel)
                export = toplevel.Export (handle => Start ("wayland:" + handle));
            if (export is null)
                Start (string.Empty);

            return done.Task;
        }

        // ── Input ────────────────────────────────────────────────────────────────

        private void Wire (Window window)
        {
            window.Render += Render;
            window.Resized += _ => {
                // The compositor's sizes only (the core lays out after its own). The next frame would lay out too;
                // doing it now means code run before then sees the new sizes.
                if (!_applyingSize) {
                    _size = window.Size;
                    _owner.SyncAdapterBounds ();
                }
            };
            window.ScaleChanged += _ => window.Invalidate ();
            window.FocusChanged += focused => {
                if (focused) {
                    if (_requestedState == FormWindowState.Minimized)
                        _requestedState = FormWindowState.Normal;
                    _owner.OnBackendActivated ();
                } else {
                    _owner.OnBackendDeactivated ();
                }
            };
            window.PointerMoved += OnPointerMoved;
            window.PointerButton += OnPointerButton;
            window.PointerLeft += OnPointerLeft;
            window.Scroll += OnScroll;
            window.KeyDown += OnKeyDown;
            window.KeyUp += OnKeyUp;
            window.Touch += OnTouch;
            window.TextCommitted += OnTextCommitted;
            window.PreeditChanged += OnPreeditChanged;
            window.DragOver += OnDragOver;
            window.DragLeave += OnDragLeave;
            window.Dropped += OnDropped;
        }

        // The core takes device pixels.
        private Point Device (double x, double y)
        {
            var scale = Scaling;
            return new Point ((int) Math.Round (x * scale), (int) Math.Round (y * scale));
        }

        private void OnPointerMoved (PointerMove move)
        {
            if (!Enabled)
                return;

            _pointer = Device (move.X, move.Y);
            _owner.HandlePointerMoved (WaylandKeyInterop.ToButtons (move.Buttons), _pointer.X, _pointer.Y, WaylandKeyInterop.ToKeys (move.Modifiers));
        }

        private void OnPointerButton (PointerButtonInput input)
        {
            if (!Enabled)
                return;

            _pointer = Device (input.X, input.Y);
            var button = WaylandKeyInterop.ToButton (input.Button);
            var keys = WaylandKeyInterop.ToKeys (input.Modifiers);
            if (input.Pressed) {
                _pressed |= button;
                _dragging = false;
                _owner.HandlePointerPressed (button, _pointer.X, _pointer.Y, keys);
            } else if ((_pressed & button) != 0) {
                _pressed &= ~button;
                _owner.HandlePointerReleased (button, _pointer.X, _pointer.Y, keys);
            }
        }

        private void OnPointerLeft ()
        {
            // The compositor keeps the pointer once it starts a move or resize, and the release never
            // arrives. Deliver it, or the core goes on believing the button is held.
            if (_dragging && _pressed != MF.MouseButtons.None) {
                var held = _pressed;
                _pressed = MF.MouseButtons.None;
                _dragging = false;
                _owner.HandlePointerReleased (held, _pointer.X, _pointer.Y, MF.Keys.None);
            }

            _owner.HandlePointerExited (MF.MouseButtons.None, _pointer.X, _pointer.Y, MF.Keys.None);
        }

        private void OnScroll (ScrollInput input)
        {
            if (!Enabled)
                return;

            var point = Device (input.X, input.Y);
            // WinForms: +120 per notch up (and left); Wayland counts down and right as positive.
            var delta = new Point ((int) Math.Round (-input.DeltaX * 120), (int) Math.Round (-input.DeltaY * 120));
            _owner.HandlePointerWheel (MF.MouseButtons.None, point.X, point.Y, delta, WaylandKeyInterop.ToKeys (input.Modifiers));
        }

        private void OnKeyDown (KeyInput input)
        {
            if (!Enabled)
                return;

            var keys = WaylandKeyInterop.ToKeys (input.KeySym, input.KeyCode) | WaylandKeyInterop.ToKeys (input.Modifiers);
            _owner.HandleKeyDown (keys);

            // Alt and Super combinations are shortcuts, not typing. (AltGr is neither.)
            if (input.Text is { } text && (input.Modifiers & (Modifiers.Alt | Modifiers.Super)) == 0)
                _owner.HandleTextInput (text);
        }

        private void OnKeyUp (KeyInput input)
        {
            if (Enabled)
                _owner.HandleKeyUp (WaylandKeyInterop.ToKeys (input.KeySym, input.KeyCode) | WaylandKeyInterop.ToKeys (input.Modifiers));
        }

        // Forms has no touch input of its own, so the first finger acts as the left button.
        private void OnTouch (TouchInput input)
        {
            if (!Enabled)
                return;

            if (input.Phase == TouchPhase.Down && _touch is null)
                _touch = input.Id;
            if (_touch != input.Id)
                return;

            var point = Device (input.X, input.Y);
            _pointer = point;
            if (input.Phase == TouchPhase.Down) {
                _owner.HandlePointerMoved (MF.MouseButtons.None, point.X, point.Y, MF.Keys.None);
                _owner.HandlePointerPressed (MF.MouseButtons.Left, point.X, point.Y, MF.Keys.None);
            } else if (input.Phase == TouchPhase.Move) {
                _owner.HandlePointerMoved (MF.MouseButtons.Left, point.X, point.Y, MF.Keys.None);
            } else {
                _touch = null;
                _owner.HandlePointerReleased (MF.MouseButtons.Left, point.X, point.Y, MF.Keys.None);
            }
        }

        // ── Drags from other applications ────────────────────────────────────────

        private void OnDragOver (Drag drag)
        {
            if (!Enabled)
                return;

            var point = Device (drag.X, drag.Y);
            drag.Accept = ToActions (_owner.HandleExternalDragOver (Data (drag), ToEffects (drag.SourceActions), point.X, point.Y, MF.Keys.None));
        }

        private void OnDragLeave ()
        {
            (_dragged, _draggedData) = (null, null);
            _owner.HandleExternalDragLeave ();
        }

        private void OnDropped (Drag drag)
        {
            if (!Enabled) {
                drag.Accept = DragActions.None;
                OnDragLeave ();
                return;
            }

            var point = Device (drag.X, drag.Y);
            var data = Data (drag);
            (_dragged, _draggedData) = (null, null);
            drag.Accept = ToActions (_owner.HandleExternalDrop (data, ToEffects (drag.Accept), point.X, point.Y, MF.Keys.None));
        }

        // Read once, as the drag arrives: handlers look at the data long before the drop, and some keep it
        // after.
        private MF.DataObject Data (Drag drag)
        {
            if (_dragged == drag && _draggedData is not null)
                return _draggedData;

            var data = new MF.DataObject ();
            if (drag.ReadFiles () is { Count: > 0 } files)
                data.SetData (MF.DataFormats.FileDrop.Name, files.ToArray ());
            if (drag.ReadText () is { } text) {
                data.SetData (MF.DataFormats.Text.Name, text);
                data.SetData (MF.DataFormats.UnicodeText.Name, text);
                data.SetData (typeof (string), text);
            }

            (_dragged, _draggedData) = (drag, data);
            return data;
        }

        // Wayland has no "link", and the other two are numbered differently.
        private static MF.DragDropEffects ToEffects (DragActions actions)
            => (actions.HasFlag (DragActions.Copy) ? MF.DragDropEffects.Copy : MF.DragDropEffects.None)
                | (actions.HasFlag (DragActions.Move) ? MF.DragDropEffects.Move : MF.DragDropEffects.None);

        private static DragActions ToActions (MF.DragDropEffects effects)
            => (effects.HasFlag (MF.DragDropEffects.Copy) ? DragActions.Copy : DragActions.None)
                | (effects.HasFlag (MF.DragDropEffects.Move) ? DragActions.Move : DragActions.None);

        private Size Clamp (Size size)
        {
            if (_maximum.Width > 0)
                size.Width = Math.Min (size.Width, _maximum.Width);
            if (_maximum.Height > 0)
                size.Height = Math.Min (size.Height, _maximum.Height);
            return new Size (Math.Max (1, Math.Max (size.Width, _minimum.Width)), Math.Max (1, Math.Max (size.Height, _minimum.Height)));
        }

        // The picture at its own size, and at a task bar's so that small does not mean badly shrunk.
        private static List<IconImage> ToIcon (byte[]? png)
        {
            using var source = png is null ? null : SKBitmap.Decode (png);
            if (source is null || source.Width <= 0 || source.Height <= 0)
                return [];

            var largest = Math.Min (256, Math.Max (source.Width, source.Height));
            int[] sizes = largest > 48 ? [48, largest] : [largest];
            return sizes.Select (size => {
                using var square = new SKBitmap (new SKImageInfo (size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
                using (var canvas = new SKCanvas (square))
                using (var image = SKImage.FromBitmap (source)) {
                    canvas.Clear (SKColors.Transparent);
                    // Centred, keeping its shape.
                    var scale = (float) size / Math.Max (source.Width, source.Height);
                    var (width, height) = (source.Width * scale, source.Height * scale);
                    var target = SKRect.Create ((size - width) / 2, (size - height) / 2, width, height);
                    canvas.DrawImage (image, target, new SKSamplingOptions (SKFilterMode.Linear, SKMipmapMode.Linear));
                }

                return new IconImage (square.GetPixelSpan (), size);
            }).ToList ();
        }

        private static CursorImage ToCursor (SKBitmap source, Point hotSpot)
        {
            var info = new SKImageInfo (source.Width, source.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var converted = new SKBitmap (info);
            using (var canvas = new SKCanvas (converted)) {
                canvas.Clear (SKColors.Transparent);
                using var image = SKImage.FromBitmap (source);
                canvas.DrawImage (image, SKRect.Create (info.Width, info.Height), SKSamplingOptions.Default);
            }

            return new CursorImage (converted.GetPixelSpan (), new Size (info.Width, info.Height), hotSpot);
        }
    }
}
