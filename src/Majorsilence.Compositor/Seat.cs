using System.Diagnostics;
using System.Runtime.InteropServices;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// The one seat. Whatever supplies input calls the methods here, in the output's logical coordinates and
    /// with Linux input event codes; this decides which client hears of it.
    /// </summary>
    internal sealed partial class Seat
    {
        private const uint FirstButton = 0x110;
        private const int CursorSize = 24;
        private const double DragThreshold = 8;
        // Two clicks further apart than this, in milliseconds, are not a double click.
        private const uint DoubleClickTime = 500;
        // What libinput reports for one notch of a wheel.
        private const double NotchDistance = 15;

        private readonly Compositor _compositor;
        private readonly List<WlPointer> _pointers = new ();
        private readonly List<WlKeyboard> _keyboards = new ();
        private readonly List<uint> _heldKeys = new ();
        // Keys held that made a shortcut: the clients hear of neither end of them.
        private readonly HashSet<uint> _shortcutKeys = new ();
        private readonly HashSet<uint> _heldButtons = new ();
        private readonly long _started = Stopwatch.GetTimestamp ();

        // Keys held that went to the input method: their release goes there too.
        private readonly HashSet<uint> _grabbedKeys = new ();
        // Kept from everything by a screen reader.
        private readonly HashSet<uint> _readerKeys = new ();
        private KeySymbols? _symbols;
        private byte[] _keymap = DefaultKeymap.Load ();
        // Set while applications have the keymap of a virtual keyboard rather than the real one.
        private byte[]? _foreignKeymap;
        private (uint Depressed, uint Latched, uint Locked, uint Group) _modifiers;
        private Surface? _pointerFocus;
        private Surface? _keyboardFocus;
        private bool _pointerPresent;
        private double _x, _y;

        /// <summary>Where the pointer is on the desktop.</summary>
        public SKPointI PointerPosition => new ((int) _x, (int) _y);
        private double _pressX, _pressY;
        private uint _enterSerial;
        private uint _buttonSerial, _keySerial;
        private uint _releaseSerial;
        // The frame button pressed, which acts if let go in the same place.
        private (Toplevel Window, FramePart Part)? _framePress;
        // A title bar being pressed, for the second time in a row or not, and the last one clicked.
        private (Toplevel Window, uint Time, bool Again)? _titlePress;
        private (Toplevel Window, uint Time, double X, double Y)? _titleClick;
        private Surface? _cursor;
        // True once the client under the pointer has said what it looks like, be it nothing at all.
        private bool _cursorSet;
        // Or the name of the shape it asked for instead of a surface of its own.
        private string? _shape;
        private SKPointI _hotspot;
        // The window being moved, or resized by the edges named, and where that began.
        private (Toplevel Window, XdgToplevelResizeEdge Edges, double X, double Y, SKRectI Start)? _drag;

        public Seat (Compositor compositor)
        {
            _compositor = compositor;
            compositor.Server.CreateGlobal<WlSeat> (8, Bind);
            compositor.Server.CreateGlobal<WpCursorShapeManagerV1> (1, BindShapes);
            compositor.Server.CreateGlobal<ZwpKeyboardShortcutsInhibitManagerV1> (1, BindShortcutsInhibit);
            CreatePointerGlobals ();
        }

        /// <summary>True while the client under the pointer has its own say in how it looks.</summary>
        public bool ClientCursor => _cursorSet;

        /// <summary>The shape that client asked for by name, or null if it drew its own or said nothing.</summary>
        public string? ClientShape => _shape;

        /// <summary>Draw an arrow wherever no client says otherwise, there being no desktop to show one.</summary>
        public bool DrawsPointer { get; set; }

        /// <summary>True if <paramref name="serial"/> is that of the last button or key press.</summary>
        public bool IsPress (uint serial) => serial == _buttonSerial || serial == _keySerial;

        /// <summary>True if the keyboard is with <paramref name="client"/>.</summary>
        public bool TypedInto (WaylandClient client) => _keyboardFocus?.Resource.Client == client;

        /// <summary>True if <paramref name="serial"/> is that of the last thing pressed or let go.</summary>
        public bool IsInput (uint serial) => serial != 0 && (IsPress (serial) || serial == _releaseSerial);

        private uint Time => (uint) Stopwatch.GetElapsedTime (_started).TotalMilliseconds;

        // ── Input ───────────────────────────────────────────────────────────────

        public void PointerMoved (double x, double y)
        {
            _compositor.Activity ();
            _pointerPresent = true;
            (x, y) = Constrain (x, y);
            var held = _constraint?.Locked is not null;
            (_x, _y) = (x, y);
            // The magnified part follows.
            if (_compositor.Zoom > 1)
                _compositor.ScheduleFrame ();
            if (_compositor.Overview is { } overview) {
                overview.Move (_x, _y);
            } else if (_compositor.SelectingArea) {
                _compositor.AreaMove (_x, _y);
                _compositor.ScheduleFrame ();
            } else if (_compositor.Clipboard.Dragging) {
                Refresh ();
                _compositor.Clipboard.DragMoved (Time);
                _compositor.ScheduleFrame ();
            } else if (_drag is { } drag) {
                if (drag.Edges != XdgToplevelResizeEdge.None)
                    Drag (drag.Window, drag.Edges, (int) Math.Round (x - drag.X), (int) Math.Round (y - drag.Y), drag.Start);
                else
                    Move (drag);
            } else {
                var before = _pointerFocus;
                Refresh ();
                if (!held && _pointerFocus is { } focus && focus == before)
                    foreach (var pointer in PointersOf (focus)) {
                        pointer.Motion (Time, Local (focus).X, Local (focus).Y);
                        pointer.Frame ();
                    }
            }

            _compositor.XDrag?.PointerMoved ();
            Hover ();
            Done ();
            if (_compositor.KeyMonitor.Listening)
                PointOut ();
        }

        // For the screen reader, which says what is under the pointer. Never of a locked screen.
        private void PointOut ()
        {
            var root = _compositor.IsLocked ? null : _pointerFocus?.Root;
            if (root is not null && _compositor.Toplevels.Find (w => w.Surface == root) is { } window)
                // An X11 program knows where its things are in its own units.
                _compositor.KeyMonitor.Point (window.ProcessId, (_x - window.Origin.X) * window.Surface.Units, (_y - window.Origin.Y) * window.Surface.Units);
            else
                _compositor.KeyMonitor.Point (0, _x, _y);
        }

        // The title bar button under the pointer, which lights up.
        private (Toplevel Window, FramePart Part)? _hover;

        public FramePart HoveredOn (Toplevel window) => _hover is { } hover && hover.Window == window ? hover.Part : FramePart.None;

        private void Hover ()
        {
            (Toplevel, FramePart)? under = null;
            if (_pointerPresent && _drag is null && _compositor.At (_x, _y) is { Framed: { } window, Part: var part }
                && part is FramePart.Minimize or FramePart.Maximize or FramePart.Close)
                under = (window, part);
            if (under == _hover)
                return;

            _hover = under;
            _compositor.ScheduleFrame ();
        }

        public void PointerLeft ()
        {
            _pointerPresent = false;
            _heldButtons.Clear ();
            _framePress = null;
            EndDrag ();
            if (_compositor.Clipboard.Dragging) {
                _compositor.Clipboard.CancelDrop ();
                (_cursorSet, _shape) = (false, null);
            }

            Refresh ();
            Hover ();
            Done ();
        }

        public void PointerButton (uint button, bool pressed)
        {
            // A click on a dark screen only lights it: nothing that could not be seen is clicked.
            if (_compositor.Activity () && pressed || button < FirstButton || (pressed ? !_heldButtons.Add (button) : !_heldButtons.Remove (button)))
                return;

            if (_compositor.Overview is { } laidOut) {
                if (button == FirstButton && pressed) {
                    laidOut.Move (_x, _y);
                    laidOut.Press (_x, _y);
                } else if (button == FirstButton) {
                    laidOut.Release ();
                }

                Done ();
                return;
            }

            if (_compositor.SelectingArea) {
                // Dragged out with the left button; any other gives it up, once let go.
                if (button == FirstButton && pressed)
                    _compositor.AreaBegin (_x, _y);
                else if (button == FirstButton)
                    _compositor.AreaEnd ();
                else if (!pressed)
                    _compositor.AreaCancel ();
                Done ();
                return;
            }

            if (_compositor.Clipboard.Dragging) {
                if (_heldButtons.Count == 0) {
                    _compositor.Clipboard.Drop ();
                    EndDrop ();
                }

                Done ();
                return;
            }

            if (_drag is { } dragged) {
                if (_heldButtons.Count == 0) {
                    var zone = dragged.Edges == XdgToplevelResizeEdge.None && Dragged ? _compositor.ZoneAt (_x, _y) : SnapZone.None;
                    var title = Dragged ? null : _titlePress;
                    if (_compositor.IsLifted (dragged.Window))
                        _compositor.DropTile (_x, _y);
                    (_titlePress, _titleClick) = (null, null);
                    EndDrag ();
                    if (zone != SnapZone.None)
                        _compositor.Snap (dragged.Window, zone);
                    else if (title is { Again: true })
                        dragged.Window.ToggleMaximized ();
                    else if (title is { } first)
                        _titleClick = (first.Window, first.Time, _pressX, _pressY);
                    Refresh ();
                }

                Done ();
                return;
            }

            if (pressed && _heldButtons.Count == 1) {
                _compositor.XDrag?.Pressed ();
                (_pressX, _pressY) = (_x, _y);
                if (_compositor.Switcher is { } switcher) {
                    // A click on a card chooses it, and one elsewhere only takes them away.
                    var picked = switcher.At (_x, _y);
                    _compositor.CloseSwitcher (picked);
                    Done ();
                    return;
                }

                if (_compositor.Assist is { } assist) {
                    // A click on one of the windows offered puts it there; one elsewhere in the offer, or
                    // outside it, only takes the offer away. The latter still does what it does.
                    var chosen = assist.At (_x, _y);
                    var within = assist.Covers (_x, _y);
                    _compositor.CloseAssist ();
                    if (chosen is not null) {
                        _compositor.Activate (chosen);
                        _compositor.Snap (chosen, assist.Zone);
                    }

                    if (within) {
                        Refresh ();
                        Done ();
                        return;
                    }
                }

                Refresh ();
                // A press outside everything the grabbing client owns closes its menus, and goes no further.
                if (_compositor.Grab is { } grab && (_pointerFocus is null || _pointerFocus.Resource.Client != grab.Surface.Resource.Client)) {
                    _compositor.DismissGrab ();
                    Done ();
                    return;
                }

                if (_compositor.Grab is null && _pointerFocus is null && _compositor.At (_x, _y) is { Framed: { } framed } frame) {
                    PressFrame (framed, frame.Part, frame.Edges, button);
                    Done ();
                    return;
                }

                // A candidate list is clicked without taking the keyboard from where the text is going.
                if (_compositor.Grab is null && _pointerFocus?.Root.Role is not InputPopup)
                    _compositor.FocusLayer (_pointerFocus?.Root.Role as LayerSurface);

                if (_compositor.Grab is null && _pointerFocus?.Root.Role is IWindowRole { Window: Toplevel window }) {
                    _compositor.Activate (window);
                    if (!ShortcutsInhibited && _compositor.Bindings.Drag (button, _modifiers.Depressed | _modifiers.Latched, window, _x, _y)) {
                        Done ();
                        return;
                    }
                }
            }

            if (_pointerFocus is { } focus) {
                var serial = _compositor.Server.NextSerial ();
                if (pressed)
                    _buttonSerial = serial;
                else
                    _releaseSerial = serial;
                foreach (var pointer in PointersOf (focus)) {
                    pointer.Button (serial, Time, button, pressed ? WlPointerButtonState.Pressed : WlPointerButtonState.Released);
                    pointer.Frame ();
                }
            }

            if (!pressed) {
                ReleaseFrame ();
                Refresh ();
                if (_heldButtons.Count == 0)
                    _compositor.XDrag?.Released ();
            }

            Done ();
        }

        private void PressFrame (Toplevel window, FramePart part, XdgToplevelResizeEdge edges, uint button)
        {
            _compositor.Activate (window);
            if (_compositor.Bindings.Drag (button, _modifiers.Depressed | _modifiers.Latched, window, _x, _y) || button != FirstButton)
                return;

            if (part == FramePart.Title || part == FramePart.Edge) {
                // Dragged from here on, unless it is let go where it was pressed: then it is a click, or half of two.
                _titlePress = part == FramePart.Edge ? null : (window, Time, _titleClick is { } last && last.Window == window
                    && Time - last.Time <= DoubleClickTime && Math.Abs (_x - last.X) + Math.Abs (_y - last.Y) <= DragThreshold);
                StartDrag (window, edges);
            } else
                _framePress = (window, part);
        }

        private void ReleaseFrame ()
        {
            if (_framePress is not { } press || _heldButtons.Count > 0)
                return;

            _framePress = null;
            if (_compositor.At (_x, _y) is { Framed: { } window, Part: var part } && window == press.Window && part == press.Part) {
                if (part == FramePart.Close)
                    window.Close ();
                else if (part == FramePart.Minimize)
                    _compositor.Minimize (window);
                else
                    window.ToggleMaximized ();
            }
        }

        /// <summary>A scroll in wheel notches; positive is down and right.</summary>
        public void PointerScroll (double x, double y)
        {
            if (_compositor.Activity () || _pointerFocus is not { } focus)
                return;

            foreach (var pointer in PointersOf (focus)) {
                Axis (pointer, WlPointerAxis.HorizontalScroll, x);
                Axis (pointer, WlPointerAxis.VerticalScroll, y);
                pointer.Frame ();
            }

            Done ();
        }

        /// <summary>Presses and lets go of a key with <paramref name="modifiers"/> held, as an on-screen keyboard does.</summary>
        public void Type (uint code, uint modifiers)
        {
            var before = _modifiers;
            Modifiers (before.Depressed | modifiers, before.Latched, before.Locked, before.Group);
            Key (code, true);
            Key (code, false);
            Modifiers (before.Depressed, before.Latched, before.Locked, before.Group);
        }

        /// <summary>What a key types with the layout in use, without and with Shift.</summary>
        public (string Plain, string Shifted) Characters (uint code)
        {
            _symbols ??= new KeySymbols (_keymap);
            string Of (uint shift)
            {
                var unichar = _symbols.Of (code, (shift, 0, 0, _modifiers.Group)).Unichar;
                return unichar is > 32 and < 0x110000 ? char.ConvertFromUtf32 ((int) unichar) : string.Empty;
            }

            return (Of (0), Of (1));
        }

        /// <returns>True if a screen reader kept it: it is not then to change the modifiers either.</returns>
        public bool Key (uint code, bool pressed)
        {
            var woke = _compositor.Activity ();
            if (pressed && (_heldKeys.Contains (code) || _shortcutKeys.Contains (code) || _grabbedKeys.Contains (code)
                || _readerKeys.Contains (code)))
                return _readerKeys.Contains (code);

            // A screen reader comes before everything that would otherwise act on a key.
            if (_compositor.KeyMonitor.Listening) {
                _symbols ??= new KeySymbols (_keymap);
                var (keysym, unichar) = _symbols.Of (code, _modifiers);
                var state = _modifiers.Depressed | _modifiers.Latched | _modifiers.Locked;
                if (_compositor.KeyMonitor.Offer (code, pressed, keysym, unichar, state, _compositor.IsLocked)) {
                    if (pressed)
                        _readerKeys.Add (code);
                    else
                        _readerKeys.Remove (code);
                    Done ();
                    return true;
                }
            }

            Deliver (code, pressed, woke);
            return false;
        }

        private void Deliver (uint code, bool pressed, bool woke)
        {
            if (pressed) {

                // The key that lights a dark screen is not also typed, but the volume keys still work.
                if (woke) {
                    _compositor.Bindings.PressMedia (code);
                    _shortcutKeys.Add (code);
                    Done ();
                    return;
                }

                // Escape takes the offer of another window away and no more; any other key does that and
                // then whatever it would have.
                const uint escape = 1;
                if (code == escape && _compositor.SelectingArea) {
                    _shortcutKeys.Add (code);
                    _compositor.AreaCancel ();
                    Done ();
                    return;
                }

                if (code == escape && _compositor.Clipboard.Dragging) {
                    _shortcutKeys.Add (code);
                    _compositor.Clipboard.CancelDrop ();
                    EndDrop ();
                    Done ();
                    return;
                }

                if (_compositor.Overview is not null && code == escape) {
                    _shortcutKeys.Add (code);
                    _compositor.CloseOverview ();
                    Done ();
                    return;
                }

                if (_compositor.Switcher is not null && code == escape) {
                    _shortcutKeys.Add (code);
                    _compositor.Bindings.Release ();
                    Done ();
                    return;
                }

                if (_compositor.Assist is not null) {
                    _compositor.CloseAssist ();
                    if (code == escape) {
                        _shortcutKeys.Add (code);
                        Done ();
                        return;
                    }
                }

                var held = _modifiers.Depressed | _modifiers.Latched;
                if (ShortcutsInhibited && code == Escape && (held & (KeyBindings.Super | KeyBindings.Shift)) == (KeyBindings.Super | KeyBindings.Shift)) {
                    _overruled.Add (_keyboardFocus!);
                    UpdateInhibitor ();
                    _shortcutKeys.Add (code);
                    Done ();
                    return;
                }

                if (_compositor.Bindings.PressMedia (code)
                    || !_compositor.IsLocked && _compositor.Bindings.Offer (code, held)
                    || !_compositor.IsLocked && !ShortcutsInhibited && _compositor.Bindings.Press (code, held)) {
                    _shortcutKeys.Add (code);
                    Done ();
                    return;
                }

                if (_compositor.InputMethod.Keyboard is { } grab) {
                    _grabbedKeys.Add (code);
                    grab.Key (_compositor.Server.NextSerial (), Time, code, WlKeyboardKeyState.Pressed);
                    Done ();
                    return;
                }

                _heldKeys.Add (code);
            } else if (_grabbedKeys.Remove (code)) {
                _compositor.InputMethod.Listener?.Key (_compositor.Server.NextSerial (), Time, code, WlKeyboardKeyState.Released);
                Done ();
                return;
            } else if (_shortcutKeys.Remove (code) || !_heldKeys.Remove (code)) {
                return;
            }

            if (_keyboardFocus is { } focus) {
                RestoreKeymap ();
                var serial = _compositor.Server.NextSerial ();
                if (pressed)
                    _keySerial = serial;
                else
                    _releaseSerial = serial;
                foreach (var keyboard in KeyboardsOf (focus))
                    keyboard.Key (serial, Time, code, pressed ? WlKeyboardKeyState.Pressed : WlKeyboardKeyState.Released);
            }

            Done ();
        }

        /// <summary>The modifier and layout state that goes with the keys, as XKB numbers it.</summary>
        public void Modifiers (uint depressed, uint latched, uint locked, uint group)
        {
            _modifiers = (depressed, latched, locked, group);
            RestoreKeymap ();
            _compositor.InputMethod.Listener?.Modifiers (_compositor.Server.NextSerial (), depressed, latched, locked, group);
            _compositor.Bindings.Held (depressed | latched);
            if (_keyboardFocus is { } focus)
                foreach (var keyboard in KeyboardsOf (focus))
                    SendModifiers (keyboard);
            Done ();
        }

        /// <summary>Keys can no longer be followed, so none of them is held.</summary>
        public void KeyboardLost ()
        {
            foreach (var code in _heldKeys.Concat (_shortcutKeys).Concat (_grabbedKeys).Concat (_readerKeys).ToArray ())
                Key (code, false);
        }

        /// <summary>Replaces the keymap with one in XKB text format.</summary>
        public void SetKeymap (ReadOnlySpan<byte> keymap)
        {
            _keymap = keymap.Length > 0 && keymap[^1] == 0 ? keymap.ToArray () : [.. keymap, 0];
            _foreignKeymap = null;
            _symbols?.Dispose ();
            _symbols = null;
            foreach (var keyboard in _keyboards)
                SendKeymap (keyboard);
            if (_compositor.InputMethod.Listener is { } grab)
                Describe (grab);
            Done ();
        }

        /// <summary>Tells a new keyboard grab what it needs to make sense of keys.</summary>
        public void Describe (ZwpInputMethodKeyboardGrabV2 grab)
        {
            using (var memory = Keymap (_keymap))
                grab.Keymap (WlKeyboardKeymapFormat.XkbV1, memory.Descriptor, (uint) _keymap.Length);
            grab.Modifiers (_compositor.Server.NextSerial (), _modifiers.Depressed, _modifiers.Latched, _modifiers.Locked, _modifiers.Group);
            grab.RepeatInfo (25, 600);
        }

        /// <summary>A key from a virtual keyboard. It makes no shortcut, and none reaches the lock screen.</summary>
        public void TypeVirtual (byte[] keymap, uint time, uint code, bool pressed)
        {
            if (_compositor.IsLocked && pressed || _keyboardFocus is not { Resource.IsDestroyed: false } focus)
                return;

            UseKeymap (keymap);
            var serial = _compositor.Server.NextSerial ();
            if (pressed)
                _keySerial = serial;
            foreach (var keyboard in KeyboardsOf (focus))
                keyboard.Key (serial, time, code, pressed ? WlKeyboardKeyState.Pressed : WlKeyboardKeyState.Released);
            Done ();
        }

        public void VirtualModifiers (byte[] keymap, uint depressed, uint latched, uint locked, uint group)
        {
            if (_compositor.IsLocked || _keyboardFocus is not { Resource.IsDestroyed: false } focus)
                return;

            UseKeymap (keymap);
            foreach (var keyboard in KeyboardsOf (focus))
                keyboard.Modifiers (_compositor.Server.NextSerial (), depressed, latched, locked, group);
            Done ();
        }

        private void UseKeymap (byte[] keymap)
        {
            if (keymap.AsSpan ().SequenceEqual (_foreignKeymap ?? _keymap))
                return;

            _foreignKeymap = keymap;
            foreach (var keyboard in _keyboards)
                SendKeymap (keyboard);
        }

        private void RestoreKeymap ()
        {
            if (_foreignKeymap is null)
                return;

            _foreignKeymap = null;
            foreach (var keyboard in _keyboards)
                SendKeymap (keyboard);
        }

        // ── What the compositor asks of it ──────────────────────────────────────

        /// <summary>The screen has been locked: whatever the pointer was in the middle of is over.</summary>
        public void Locked ()
        {
            _heldButtons.Clear ();
            _framePress = null;
            EndDrag ();
            _compositor.Clipboard.CancelDrop ();
            _compositor.AreaCancel ();
            _compositor.CloseAssist ();
            _compositor.Bindings.Release ();
            _compositor.CloseOverview ();
            Refresh ();
        }

        /// <summary>Brings the focus up to date with what is on screen.</summary>
        public void Refresh ()
        {
            var keyboard = _compositor.KeyboardTarget;
            // What there is to paste must be known by the time the keyboard arrives.
            _compositor.Clipboard.FocusChanged (keyboard?.Resource.Client);
            _compositor.PrimarySelection.FocusChanged (keyboard?.Resource.Client);
            if (keyboard != _keyboardFocus) {
                if (_keyboardFocus is { Resource.IsDestroyed: false } old)
                    foreach (var resource in KeyboardsOf (old))
                        resource.Leave (_compositor.Server.NextSerial (), old.Resource);
                _keyboardFocus = keyboard;
                if (keyboard is not null)
                    foreach (var resource in KeyboardsOf (keyboard))
                        Enter (resource, keyboard);
            }

            // After the keyboard has arrived: text input follows it.
            _compositor.InputMethod.FocusChanged (keyboard);
            UpdateInhibitor ();

            var dropping = _compositor.Clipboard.Dragging;
            // A press holds the pointer on the surface it began on, while that is still on screen.
            if (!dropping && _heldButtons.Count > 0 && _pointerFocus is { IsOnOutput: true, Resource.IsDestroyed: false })
                return;

            var offered = _compositor.Switcher is not null || _compositor.Overview is not null || (_compositor.Assist?.Covers (_x, _y) ?? false);
            var target = _pointerPresent && _drag is null && !offered && !_compositor.SelectingArea ? _compositor.SurfaceAt (_x, _y) : null;
            if (target is not null && _compositor.Grab is { } grab && target.Resource.Client != grab.Surface.Resource.Client)
                target = null;
            // A drag keeps the pointer from the clients: the one under it hears of the data instead.
            var under = target;
            if (dropping)
                target = null;
            if (target == _pointerFocus) {
                if (dropping)
                    _compositor.Clipboard.DragOver (under);
                UpdateConstraint ();
                return;
            }

            if (_pointerFocus is { Resource.IsDestroyed: false } left)
                foreach (var pointer in PointersOf (left)) {
                    pointer.Leave (_compositor.Server.NextSerial (), left.Resource);
                    pointer.Frame ();
                }

            _pointerFocus = target;
            _cursor = null;
            _cursorSet = false;
            _shape = null;
            if (target is not null) {
                _enterSerial = _compositor.Server.NextSerial ();
                foreach (var pointer in PointersOf (target)) {
                    pointer.Enter (_enterSerial, target.Resource, Local (target).X, Local (target).Y);
                    pointer.Frame ();
                }
            }

            if (dropping) {
                ShowDrag (_compositor.Clipboard.DragShape);
                _compositor.Clipboard.DragOver (under);
            }

            UpdateConstraint ();
            _compositor.ScheduleFrame ();
        }

        /// <summary>True while a button pressed on a surface of <paramref name="client"/> is held, and it was that press.</summary>
        public bool HoldsPress (WaylandClient client, uint serial)
            => serial == _buttonSerial && _heldButtons.Count > 0 && _pointerFocus?.Resource.Client == client;

        /// <summary>The surface a button was pressed on, while it is still held.</summary>
        public Surface? Held => _heldButtons.Count > 0 ? _pointerFocus : null;

        /// <summary>The pointer's shape while it is dragging something.</summary>
        public void ShowDrag (string shape)
        {
            (_cursor, _cursorSet, _shape) = (null, true, shape);
            _compositor.ScheduleFrame ();
        }

        /// <summary>The pointer goes back to whatever is under it, and looks as that would have it.</summary>
        public void EndShape () => EndDrop ();

        // The pointer goes back to whatever is under it.
        private void EndDrop ()
        {
            (_cursorSet, _shape) = (false, null);
            Refresh ();
        }

        /// <summary>The client asked for its window to follow the pointer until the button is let go.</summary>
        public void BeginMove (Toplevel window, uint serial) => Begin (window, XdgToplevelResizeEdge.None, serial);

        /// <summary>The same, dragging an edge or corner of the window.</summary>
        public void BeginResize (Toplevel window, XdgToplevelResizeEdge edges, uint serial)
        {
            if (edges != XdgToplevelResizeEdge.None)
                Begin (window, edges, serial);
        }

        // Past the wobble of a click.
        private bool Dragged => Math.Abs (_x - _pressX) + Math.Abs (_y - _pressY) > DragThreshold;

        private void Begin (Toplevel window, XdgToplevelResizeEdge edges, uint serial)
        {
            // A finger on the window becomes the mouse, and is then as any press on it.
            if (TakeFinger (window, serial)) {
                StartDrag (window, edges);
                return;
            }

            if (serial == _buttonSerial && _heldButtons.Count > 0)
                StartDrag (window, edges);
        }

        /// <summary>Takes the pointer to move or resize a window, while a button is held.</summary>
        public void StartDrag (Toplevel window, XdgToplevelResizeEdge edges)
        {
            var position = window.Position;
            var geometry = window.Geometry;
            // From where the button went down: a client may ask only once the pointer has moved some way.
            var start = SKRectI.Create (position.X, position.Y, geometry.Width, geometry.Height);
            // A tile is sized by its edges, which its contents may not quite reach.
            if (edges != XdgToplevelResizeEdge.None && window.Cell is { } cell)
                start = cell;
            _drag = (window, edges, _pressX, _pressY, start);
            // The pointer is the compositor's for the length of the drag.
            var buttons = _heldButtons.ToArray ();
            _heldButtons.Clear ();
            Refresh ();
            _heldButtons.UnionWith (buttons);
            _compositor.CloseAssist ();
            if (edges != XdgToplevelResizeEdge.None)
                Drag (window, edges, (int) Math.Round (_x - _pressX), (int) Math.Round (_y - _pressY), _drag.Value.Start);
            else
                Move (_drag.Value);
        }

        private void Move ((Toplevel Window, XdgToplevelResizeEdge Edges, double X, double Y, SKRectI Start) drag)
        {
            var window = drag.Window;
            if (window.IsTiled) {
                // It stays put until really pulled, then takes its old size back, under the pointer at the
                // same part of its width as where it was taken hold of.
                if (!Dragged)
                    return;

                var size = window.FloatingSize;
                var along = drag.Start.Width > 0 ? Math.Clamp ((drag.X - drag.Start.Left) / drag.Start.Width, 0, 1) : 0;
                var start = SKRectI.Create ((int) Math.Round (drag.X - along * size.Width), drag.Start.Top, size.Width, size.Height);
                _compositor.Lift (window);
                window.Snap (SnapZone.None);
                _drag = drag = (window, drag.Edges, drag.X, drag.Y, start);
            }

            Drag (window, drag.Edges, (int) Math.Round (_x - drag.X), (int) Math.Round (_y - drag.Y), drag.Start);
            if (_compositor.IsLifted (window))
                _compositor.PreviewTile (_x, _y);
            else
                _compositor.Preview (Dragged ? _compositor.ZoneAt (_x, _y) : SnapZone.None, _x, _y);
        }

        private void Drag (Toplevel window, XdgToplevelResizeEdge edges, int x, int y, SKRectI start)
        {
            if (edges == XdgToplevelResizeEdge.None) {
                window.MoveTo (new SKPointI (start.Left + x, start.Top + y));
                return;
            }

            if (window.Cell is not null) {
                if (!window.IsMaximized && !window.IsFullscreen)
                    _compositor.SizeTile (window, edges, x, y, start);
                return;
            }

            var bits = (uint) edges;
            var width = start.Width + ((bits & (uint) XdgToplevelResizeEdge.Left) != 0 ? -x : (bits & (uint) XdgToplevelResizeEdge.Right) != 0 ? x : 0);
            var height = start.Height + ((bits & (uint) XdgToplevelResizeEdge.Top) != 0 ? -y : (bits & (uint) XdgToplevelResizeEdge.Bottom) != 0 ? y : 0);
            window.ResizeTo (width, height, edges, start);
        }

        private void EndDrag ()
        {
            if (_drag is { } drag && drag.Edges != XdgToplevelResizeEdge.None)
                drag.Window.EndResize ();
            _drag = null;
            _compositor.PutBack ();
            _compositor.Preview (SnapZone.None);
        }

        /// <summary>Ends a drag where it has got to.</summary>
        public void CancelDrag () => EndDrag ();

        public void Forget (Surface surface)
        {
            _overruled.Remove (surface);
            _inhibitors.RemoveAll (i => i.Surface == surface && i.Inhibitor.IsDestroyed);
            if (_pointerFocus == surface)
                _pointerFocus = null;
            if (_keyboardFocus == surface)
                _keyboardFocus = null;
            if (_cursor == surface)
                _cursor = null;
            if (_framePress?.Window.Surface == surface)
                _framePress = null;
            if (_drag?.Window.Surface == surface) {
                _drag = null;
                _compositor.Preview (SnapZone.None);
            }
        }

        public void DrawCursor (SKCanvas canvas)
        {
            if (!_pointerPresent)
                return;

            _compositor.Clipboard.DrawDragIcon (canvas, _x, _y);
            if (_cursorSet && _shape is null)
                _cursor?.Draw (canvas, (int) _x - _hotspot.X, (int) _y - _hotspot.Y);
            else if (_cursorSet)
                DrawShape (canvas, _shape!);
            else if (DrawsPointer)
                DrawShape (canvas, FrameShape ());
        }

        /// <summary>Where <see cref="DrawCursor"/> draws on a screen, or null if it draws nothing.</summary>
        public SKRect? PointerArea (Output output)
        {
            if (!_pointerPresent)
                return null;

            SKRect? area = null;
            if (_compositor.Clipboard.DragIconArea (_x, _y) is { } icon)
                area = icon;
            if (_cursorSet && _shape is null) {
                if (_cursor is { Content: not null } cursor)
                    Join (SKRect.Create ((int) _x - _hotspot.X, (int) _y - _hotspot.Y, cursor.Size.Width, cursor.Size.Height));
            } else if (_cursorSet || DrawsPointer) {
                var scale = (float) output.Scale;
                if (_compositor.Cursors.Find (_cursorSet ? _shape! : FrameShape (), (int) MathF.Ceiling (CursorSize * scale)) is { } picture)
                    Join (SKRect.Create ((float) _x - picture.Hotspot.X / scale, (float) _y - picture.Hotspot.Y / scale, picture.Pixels.Width / scale, picture.Pixels.Height / scale));
                else
                    // The arrow, with its outline.
                    Join (new SKRect ((float) _x - 2, (float) _y - 2, (float) _x + 14, (float) _y + 22));
            }

            return area;

            void Join (SKRect other) => area = area is { } before ? SKRect.Union (before, other) : other;
        }

        // Over a window's edge, or while dragging one, the pointer says which way it resizes.
        private string FrameShape ()
        {
            var edges = _drag?.Edges ?? (_pointerFocus is null && _compositor.At (_x, _y) is { Part: FramePart.Edge } frame ? frame.Edges : default);
            return edges switch {
                XdgToplevelResizeEdge.Top => "n-resize",
                XdgToplevelResizeEdge.Bottom => "s-resize",
                XdgToplevelResizeEdge.Left => "w-resize",
                XdgToplevelResizeEdge.Right => "e-resize",
                XdgToplevelResizeEdge.TopLeft => "nw-resize",
                XdgToplevelResizeEdge.TopRight => "ne-resize",
                XdgToplevelResizeEdge.BottomLeft => "sw-resize",
                XdgToplevelResizeEdge.BottomRight => "se-resize",
                _ => "default"
            };
        }

        private void DrawShape (SKCanvas canvas, string shape)
        {
            var scale = (float) _compositor.Drawn.Scale;
            if (_compositor.Cursors.Find (shape, (int) MathF.Ceiling (CursorSize * scale)) is not { } picture) {
                DrawArrow (canvas, (float) _x, (float) _y);
                return;
            }

            // Drawn at the picture's own pixels, so that it stays sharp.
            using var image = SKImage.FromPixels (picture.Pixels.PeekPixels ());
            canvas.DrawImage (image, SKRect.Create ((float) _x - picture.Hotspot.X / scale, (float) _y - picture.Hotspot.Y / scale,
                image.Width / scale, image.Height / scale), SKSamplingOptions.Default);
        }

        // ── Resources ───────────────────────────────────────────────────────────

        private static void DrawArrow (SKCanvas canvas, float x, float y)
        {
            using var builder = new SKPathBuilder ();
            builder.AddPoly ([
                new (x, y), new (x, y + 17), new (x + 4, y + 13), new (x + 7, y + 20), new (x + 10, y + 19),
                new (x + 7, y + 12), new (x + 12, y + 12)
            ]);
            using var path = builder.Detach ();
            using var paint = new SKPaint { IsAntialias = true, Color = SKColors.White };
            canvas.DrawPath (path, paint);
            (paint.Style, paint.Color, paint.StrokeWidth) = (SKPaintStyle.Stroke, SKColors.Black, 1);
            canvas.DrawPath (path, paint);
        }

        private IEnumerable<WlPointer> PointersOf (Surface surface) => _pointers.Where (p => p.Client == surface.Resource.Client);

        private IEnumerable<WlKeyboard> KeyboardsOf (Surface surface) => _keyboards.Where (k => k.Client == surface.Resource.Client);

        private void Bind (WlSeat seat)
        {
            seat.GetPointer += pointer => {
                _pointers.Add (pointer);
                pointer.Destroyed += () => _pointers.Remove (pointer);
                pointer.SetCursor += (serial, surface, x, y) => SetCursor (pointer, serial, surface, x, y);
                if (_pointerFocus is { } focus && focus.Resource.Client == pointer.Client) {
                    pointer.Enter (_enterSerial, focus.Resource, Local (focus).X, Local (focus).Y);
                    pointer.Frame ();
                }
            };
            seat.GetKeyboard += keyboard => {
                _keyboards.Add (keyboard);
                keyboard.Destroyed += () => _keyboards.Remove (keyboard);
                SendKeymap (keyboard);
                keyboard.RepeatInfo (25, 600);
                if (_keyboardFocus is { } focus && focus.Resource.Client == keyboard.Client)
                    Enter (keyboard, focus);
            };
            // Given even with no touch screen, or one just unplugged would end whoever was still asking.
            seat.GetTouch += touch => {
                _touches.Add (touch);
                touch.Destroyed += () => _touches.Remove (touch);
            };
            _seats.Add (seat);
            seat.Destroyed += () => _seats.Remove (seat);
            seat.Capabilities (Capabilities);
            seat.Name ("seat0");
        }

        private void SetCursor (WlPointer pointer, uint serial, WlSurface? resource, int x, int y)
        {
            // Only the client under the pointer may say what it looks like.
            if (serial != _enterSerial || _pointerFocus?.Resource.Client != pointer.Client)
                return;

            var surface = resource is null ? null : _compositor.Find (resource);
            if (surface is not null && surface.Role is not (null or CursorRole)) {
                pointer.PostError ((uint) WlPointerError.Role, "The surface already has another role.");
                return;
            }

            if (surface is not null)
                surface.Role ??= new CursorRole ();
            _cursor = surface;
            _cursorSet = true;
            _shape = null;
            var units = surface?.Units ?? 1;
            _hotspot = new SKPointI ((int) Math.Round (x / units), (int) Math.Round (y / units));
            _compositor.ScheduleFrame ();
        }

        private void BindShapes (WpCursorShapeManagerV1 manager)
        {
            manager.GetPointer += (device, pointer) => device.SetShape += (serial, shape) => {
                if (serial != _enterSerial || _pointerFocus?.Resource.Client != pointer.Client)
                    return;

                if (!Enum.IsDefined (shape)) {
                    device.PostError ((uint) WpCursorShapeDeviceV1Error.InvalidShape, "There is no such shape.");
                    return;
                }

                _cursor = null;
                _cursorSet = true;
                _shape = CssName (shape.ToString ());
                _compositor.ScheduleFrame ();
            };
            // There are no tablets, so there is no tool a client could ask about.
        }

        // "NsResize" is the protocol's ns_resize, which themes call ns-resize.
        private static string CssName (string name)
            => string.Concat (name.Select ((letter, i) => char.IsUpper (letter) ? (i > 0 ? "-" : "") + char.ToLowerInvariant (letter) : letter.ToString ()));

        private void Enter (WlKeyboard keyboard, Surface surface)
        {
            keyboard.Enter (_compositor.Server.NextSerial (), surface.Resource, MemoryMarshal.AsBytes (CollectionsMarshal.AsSpan (_heldKeys)));
            SendModifiers (keyboard);
        }

        private void SendModifiers (WlKeyboard keyboard)
            => keyboard.Modifiers (_compositor.Server.NextSerial (), _modifiers.Depressed, _modifiers.Latched, _modifiers.Locked, _modifiers.Group);

        // A fresh file each time, so that no client can change what another one reads.
        private void SendKeymap (WlKeyboard keyboard)
        {
            var keymap = _foreignKeymap ?? _keymap;
            using var memory = Keymap (keymap);
            keyboard.Keymap (WlKeyboardKeymapFormat.XkbV1, memory.Descriptor, (uint) keymap.Length);
        }

        private static SharedMemory Keymap (byte[] keymap)
        {
            var memory = new SharedMemory (keymap.Length);
            keymap.CopyTo (memory.AsSpan ());
            return memory;
        }

        private static void Axis (WlPointer pointer, WlPointerAxis axis, double notches)
        {
            if (notches == 0)
                return;

            if (pointer.Version >= 8)
                pointer.AxisValue120 (axis, (int) Math.Round (notches * 120));
            else if (Math.Round (notches) != 0)
                pointer.AxisDiscrete (axis, (int) Math.Round (notches));
            pointer.Axis ((uint) Environment.TickCount64, axis, notches * NotchDistance);
        }

        /// <summary>Where the pointer is on a surface.</summary>
        public (double X, double Y) Local (Surface surface)
        {
            var origin = _compositor.OriginOf (surface);
            return ((_x - origin.X) * surface.Units, (_y - origin.Y) * surface.Units);
        }

        private void Done ()
        {
            if (_cursor is not null || _shape is not null || DrawsPointer)
                _compositor.PointerChanged ();
            _compositor.Server.Flush ();
        }
    }

    /// <summary>A surface used as a cursor; drawing it is all there is to do.</summary>
    internal sealed class CursorRole : ISurfaceRole
    {
        public void Committed (bool attached) { }
    }
}
