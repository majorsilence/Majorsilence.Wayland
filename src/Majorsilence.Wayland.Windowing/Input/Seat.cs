using Majorsilence.Wayland.Protocols;

namespace Majorsilence.Wayland.Windowing.Input
{
    // One seat's pointer, keyboard and touch screen, routing their events to windows.
    internal sealed class Seat : IDisposable
    {
        private readonly WindowSystem _system;
        private readonly Dictionary<int, (Window Window, double X, double Y)> _touches = new ();

        private WlPointer? _pointer;
        private WpCursorShapeDeviceV1? _shapeDevice;
        private WlSurface? _cursorSurface;
        private WpViewport? _cursorViewport;
        private Window? _pointerFocus;
        private double _x, _y;
        private uint _enterSerial;
        private CursorShape? _cursorOverride;
        private (CursorShape, CursorImage?, double)? _shownCursor;
        private double _scrollX, _scrollY, _notchesX, _notchesY;
        private bool _hasNotches;

        private WlKeyboard? _keyboard;
        private IKeyboardLayout? _layout;
        private Window? _keyboardFocus;
        private readonly LoopTimer _repeat;
        private uint _repeatKey;
        private int _repeatRate = 25;
        private int _repeatDelay = 600;

        private WlTouch? _touch;

        public Seat (WindowSystem system, uint globalName, WlSeat proxy)
        {
            _system = system;
            GlobalName = globalName;
            Proxy = proxy;
            _repeat = system.Loop.CreateTimer ();
            _repeat.Tick += RepeatKey;
            proxy.Capabilities += OnCapabilities;
        }

        public uint GlobalName { get; }

        public WlSeat Proxy { get; }

        public uint LastPressSerial { get; private set; }

        // The newest serial of any input: what claiming the clipboard refers to.
        public uint LastSerial { get; private set; }

        public DataDevice? DataDevice { get; private set; }

        public Window? KeyboardFocus => _keyboardFocus;

        public TextInput? TextInput { get; private set; }

        public void AttachTextInput ()
        {
            if (TextInput is null && _system.TextInputManager is { } manager)
                TextInput = new TextInput (_system, manager.GetTextInput (Proxy));
        }

        public void AttachDataDevice ()
        {
            if (DataDevice is null && _system.DataDeviceManager is { } manager)
                DataDevice = new DataDevice (_system, manager.GetDataDevice (Proxy));
        }

        public PointerButtons PressedButtons { get; private set; }

        private Modifiers Modifiers => _layout?.Modifiers ?? Modifiers.None;

        public string? KeyLabel (uint keyCode, bool shift) => _layout?.Label (keyCode, shift);

        public void Forget (Window window)
        {
            DataDevice?.Forget (window);
            TextInput?.Forget (window);

            if (_pointerFocus == window) {
                _pointerFocus = null;
                PressedButtons = PointerButtons.None;
            }

            if (_keyboardFocus == window) {
                _keyboardFocus = null;
                _repeat.Stop ();
            }

            foreach (var (id, touch) in _touches)
                if (touch.Window == window)
                    _touches.Remove (id);   // removing during enumeration is allowed for Dictionary
        }

        /// <summary>Shows a cursor over <paramref name="window"/>: the override, or else the window's own.</summary>
        public void ShowCursor (Window window, CursorShape? cursorOverride)
        {
            if (_pointerFocus != window)
                return;

            _cursorOverride = cursorOverride;
            Apply (window);
        }

        public void RefreshCursor (Window window)
        {
            if (_pointerFocus == window)
                Apply (window);
        }

        public void Dispose ()
        {
            SetPointer (false);
            SetKeyboard (false);
            SetTouch (false);
            _repeat.Dispose ();
            DataDevice?.Dispose ();
            DataDevice = null;
            TextInput?.Dispose ();
            TextInput = null;
            if (Proxy.Version >= 5)
                Proxy.Release ();
        }

        private void OnCapabilities (WlSeatCapability capabilities)
        {
            SetPointer (capabilities.HasFlag (WlSeatCapability.Pointer));
            SetKeyboard (capabilities.HasFlag (WlSeatCapability.Keyboard));
            SetTouch (capabilities.HasFlag (WlSeatCapability.Touch));
        }

        // ── Pointer ─────────────────────────────────────────────────────────────

        private void SetPointer (bool present)
        {
            if (present == (_pointer is not null))
                return;

            if (present) {
                _pointer = Proxy.GetPointer ();
                _pointer.Enter += OnPointerEnter;
                _pointer.Leave += OnPointerLeave;
                _pointer.Motion += (_, x, y) => {
                    (_x, _y) = (x, y);
                    _pointerFocus?.OnPointerMove (this, x, y, Modifiers);
                };
                _pointer.Button += OnButton;
                _pointer.Axis += (_, axis, value) => {
                    if (axis == WlPointerAxis.VerticalScroll)
                        _scrollY += value;
                    else
                        _scrollX += value;
                    if (_pointer!.Version < 5)
                        FlushScroll ();
                };
                _pointer.AxisDiscrete += (axis, steps) => AddNotches (axis, steps);
                _pointer.AxisValue120 += (axis, value) => AddNotches (axis, value / 120.0);
                _pointer.Frame += FlushScroll;
                if (_system.CursorShapeManager is { } manager)
                    _shapeDevice = manager.GetPointer (_pointer);
            } else {
                _shapeDevice?.Destroy ();
                _cursorViewport?.Destroy ();
                _cursorSurface?.Destroy ();
                if (_pointer!.Version >= 3)
                    _pointer.Release ();
                (_shapeDevice, _cursorViewport, _cursorSurface, _pointer, _pointerFocus) = (null, null, null, null, null);
                PressedButtons = PointerButtons.None;
            }
        }

        private void OnPointerEnter (uint serial, WlSurface? surface, double x, double y)
        {
            _enterSerial = serial;
            _shownCursor = null;
            _cursorOverride = null;
            _pointerFocus = _system.FindWindow (surface);
            (_x, _y) = (x, y);
            if (_pointerFocus is not { } window)
                return;

            Apply (window);
            window.OnPointerMove (this, x, y, Modifiers);
        }

        private void OnPointerLeave (uint serial, WlSurface? surface)
        {
            var window = _pointerFocus;
            _pointerFocus = null;
            PressedButtons = PointerButtons.None;
            window?.OnPointerLeave (this);
        }

        private void OnButton (uint serial, uint time, uint button, WlPointerButtonState state)
        {
            var pressed = state == WlPointerButtonState.Pressed;
            var held = (PointerButtonCode) button switch {
                PointerButtonCode.Left => PointerButtons.Left,
                PointerButtonCode.Right => PointerButtons.Right,
                PointerButtonCode.Middle => PointerButtons.Middle,
                PointerButtonCode.Back => PointerButtons.Back,
                PointerButtonCode.Forward => PointerButtons.Forward,
                _ => PointerButtons.None
            };

            LastSerial = serial;
            if (pressed) {
                PressedButtons |= held;
                LastPressSerial = serial;
                _system.InputSeat = this;
            } else {
                PressedButtons &= ~held;
            }

            _pointerFocus?.OnPointerButton (this, _x, _y, (PointerButtonCode) button, pressed, Modifiers, serial);
        }

        private void AddNotches (WlPointerAxis axis, double notches)
        {
            _hasNotches = true;
            if (axis == WlPointerAxis.VerticalScroll)
                _notchesY += notches;
            else
                _notchesX += notches;
        }

        private void FlushScroll ()
        {
            // Wheels report notches; touchpads only distances, of which about ten make a notch.
            var x = _hasNotches ? _notchesX : _scrollX / 10;
            var y = _hasNotches ? _notchesY : _scrollY / 10;
            (_scrollX, _scrollY, _notchesX, _notchesY, _hasNotches) = (0, 0, 0, 0, false);
            if (x != 0 || y != 0)
                _pointerFocus?.OnScroll (_x, _y, x, y, Modifiers);
        }

        private void Apply (Window window)
        {
            if (_pointer is null)
                return;

            var shape = _cursorOverride ?? window.Cursor;
            var image = _cursorOverride is null ? window.CursorImage : null;
            var key = (shape, image, window.Scale);
            if (_shownCursor == key)
                return;
            _shownCursor = key;

            if (image is null && shape == CursorShape.Hidden) {
                _pointer.SetCursor (_enterSerial, null, 0, 0);
                return;
            }

            if (image is null && _shapeDevice is not null) {
                _shapeDevice.SetShape (_enterSerial, ToProtocol (shape));
                return;
            }

            var scale = 1;
            if (image is null) {
                scale = _system.Viewporter is null ? 1 : (int) Math.Ceiling (window.Scale);
                image = _system.Cursors.Themed (shape, _system.Cursors.BaseSize * scale);
                if (image is null)
                    return;   // no theme installed: leave whatever is showing
            }

            if (_cursorSurface is null) {
                _cursorSurface = _system.Compositor.CreateSurface ();
                _cursorViewport = _system.Viewporter?.GetViewport (_cursorSurface);
            }

            var buffer = _system.Cursors.Buffer (image);
            var width = Math.Max (1, image.Size.Width / scale);
            var height = Math.Max (1, image.Size.Height / scale);
            _cursorViewport?.SetDestination (width, height);
            _pointer.SetCursor (_enterSerial, _cursorSurface, image.HotSpot.X / scale, image.HotSpot.Y / scale);
            _cursorSurface.Attach (buffer.Proxy, 0, 0);
            _cursorSurface.Damage (0, 0, width, height);
            _cursorSurface.Commit ();
        }

        private static WpCursorShapeDeviceV1Shape ToProtocol (CursorShape shape) => shape switch {
            CursorShape.Hand => WpCursorShapeDeviceV1Shape.Pointer,
            CursorShape.Text => WpCursorShapeDeviceV1Shape.Text,
            CursorShape.Wait => WpCursorShapeDeviceV1Shape.Wait,
            CursorShape.Progress => WpCursorShapeDeviceV1Shape.Progress,
            CursorShape.Crosshair => WpCursorShapeDeviceV1Shape.Crosshair,
            CursorShape.Help => WpCursorShapeDeviceV1Shape.Help,
            CursorShape.Move => WpCursorShapeDeviceV1Shape.Move,
            CursorShape.NotAllowed => WpCursorShapeDeviceV1Shape.NotAllowed,
            CursorShape.Grab => WpCursorShapeDeviceV1Shape.Grab,
            CursorShape.Grabbing => WpCursorShapeDeviceV1Shape.Grabbing,
            CursorShape.ResizeNorth => WpCursorShapeDeviceV1Shape.NResize,
            CursorShape.ResizeSouth => WpCursorShapeDeviceV1Shape.SResize,
            CursorShape.ResizeEast => WpCursorShapeDeviceV1Shape.EResize,
            CursorShape.ResizeWest => WpCursorShapeDeviceV1Shape.WResize,
            CursorShape.ResizeNorthEast => WpCursorShapeDeviceV1Shape.NeResize,
            CursorShape.ResizeNorthWest => WpCursorShapeDeviceV1Shape.NwResize,
            CursorShape.ResizeSouthEast => WpCursorShapeDeviceV1Shape.SeResize,
            CursorShape.ResizeSouthWest => WpCursorShapeDeviceV1Shape.SwResize,
            CursorShape.ResizeHorizontal => WpCursorShapeDeviceV1Shape.EwResize,
            CursorShape.ResizeVertical => WpCursorShapeDeviceV1Shape.NsResize,
            CursorShape.ResizeRisingDiagonal => WpCursorShapeDeviceV1Shape.NeswResize,
            CursorShape.ResizeFallingDiagonal => WpCursorShapeDeviceV1Shape.NwseResize,
            CursorShape.ResizeColumn => WpCursorShapeDeviceV1Shape.ColResize,
            CursorShape.ResizeRow => WpCursorShapeDeviceV1Shape.RowResize,
            _ => WpCursorShapeDeviceV1Shape.Default
        };

        // ── Keyboard ────────────────────────────────────────────────────────────

        private void SetKeyboard (bool present)
        {
            if (present == (_keyboard is not null))
                return;

            if (present) {
                _layout = _system.KeyboardLayouts ();
                _keyboard = Proxy.GetKeyboard ();
                _keyboard.Keymap += OnKeymap;
                _keyboard.Enter += (serial, surface, _) => {
                    LastSerial = serial;
                    _keyboardFocus = _system.FindWindow (surface);
                    _system.Clipboard.OnKeyboardFocus (this);
                    _keyboardFocus?.SetFocus (true);
                };
                _keyboard.Leave += (_, _) => {
                    var window = _keyboardFocus;
                    _keyboardFocus = null;
                    _repeat.Stop ();
                    _layout?.ResetCompose ();
                    window?.SetFocus (false);
                };
                _keyboard.Key += OnKey;
                _keyboard.Modifiers += (_, depressed, latched, locked, group) => {
                    _layout?.UpdateModifiers (depressed, latched, locked, group);
                    _system.OnModifiersReceived (depressed, latched, locked, group);
                };
                _keyboard.RepeatInfo += (rate, delay) => {
                    (_repeatRate, _repeatDelay) = (rate, delay);
                    if (rate <= 0)
                        _repeat.Stop ();
                };
            } else {
                _repeat.Stop ();
                if (_keyboard!.Version >= 3)
                    _keyboard.Release ();
                _layout?.Dispose ();
                (_keyboard, _layout, _keyboardFocus) = (null, null, null);
            }
        }

        private unsafe void OnKeymap (WlKeyboardKeymapFormat format, int descriptor, uint size)
        {
            try {
                if (format != WlKeyboardKeymapFormat.XkbV1 || size == 0 || size > 16 * 1024 * 1024)
                    return;

                // Private, as the protocol requires from version 7.
                var address = LibC.Mmap (0, size, LibC.PROT_READ, LibC.MAP_PRIVATE, descriptor, 0);
                if (address == -1)
                    throw LibC.Error ("mmap of the keymap");

                try {
                    var keymap = new ReadOnlySpan<byte> ((void*) address, (int) size);
                    _layout?.LoadKeymap (keymap);
                    _system.OnKeymapReceived (keymap);
                } finally {
                    _ = LibC.Munmap (address, size);
                }
            } finally {
                _ = LibC.Close (descriptor);
            }
        }

        private void OnKey (uint serial, uint time, uint key, WlKeyboardKeyState state)
        {
            if (_layout is null)
                return;

            var pressed = state == WlKeyboardKeyState.Pressed;
            LastSerial = serial;
            if (pressed) {
                LastPressSerial = serial;
                _system.InputSeat = this;
            } else if (key == _repeatKey) {
                _repeat.Stop ();
            }

            var translation = _layout.Translate (key, compose: pressed);
            if (pressed && _repeatRate > 0 && _layout.Repeats (key)) {
                _repeatKey = key;
                _repeat.IntervalMilliseconds = _repeatDelay;
                _repeat.Start ();
            }

            _keyboardFocus?.OnKey (new KeyInput (translation.KeySym, key, pressed ? translation.Text : null, Modifiers, false), pressed);
        }

        private void RepeatKey ()
        {
            if (_layout is null || _keyboardFocus is not { } window) {
                _repeat.Stop ();
                return;
            }

            // The first tick came after the delay; the rest follow the rate.
            _repeat.IntervalMilliseconds = 1000.0 / _repeatRate;
            var translation = _layout.Translate (_repeatKey, compose: false);
            window.OnKey (new KeyInput (translation.KeySym, _repeatKey, translation.Text, Modifiers, true), true);
        }

        // ── Touch ───────────────────────────────────────────────────────────────

        private void SetTouch (bool present)
        {
            if (present == (_touch is not null))
                return;

            if (present) {
                _touch = Proxy.GetTouch ();
                _touch.Down += (serial, _, surface, id, x, y) => {
                    if (_system.FindWindow (surface) is not { } window)
                        return;

                    LastPressSerial = LastSerial = serial;
                    _system.InputSeat = this;
                    _touches[id] = (window, x, y);
                    window.OnTouch (new TouchInput (id, TouchPhase.Down, x, y));
                };
                _touch.Motion += (_, id, x, y) => {
                    if (!_touches.TryGetValue (id, out var touch))
                        return;

                    _touches[id] = (touch.Window, x, y);
                    touch.Window.OnTouch (new TouchInput (id, TouchPhase.Move, x, y));
                };
                _touch.Up += (_, _, id) => {
                    if (_touches.Remove (id, out var touch))
                        touch.Window.OnTouch (new TouchInput (id, TouchPhase.Up, touch.X, touch.Y));
                };
                _touch.Cancel += () => {
                    var cancelled = _touches.ToArray ();
                    _touches.Clear ();
                    foreach (var (id, touch) in cancelled)
                        touch.Window.OnTouch (new TouchInput (id, TouchPhase.Cancel, touch.X, touch.Y));
                };
            } else {
                if (_touch!.Version >= 3)
                    _touch.Release ();
                _touch = null;
                _touches.Clear ();
            }
        }
    }
}
