using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    // Fingers on the screen. A client that listens for them is told of each; anywhere else, such as a title
    // bar or a program that knows only the mouse, the first finger is the mouse and its left button.
    internal sealed partial class Seat
    {
        private readonly List<WlSeat> _seats = new ();
        private readonly List<WlTouch> _touches = new ();
        // By finger: the surface it came down on and was told to, or null for the one that is the mouse.
        private readonly Dictionary<int, Finger> _fingers = new ();
        private bool _hasTouch;

        private readonly record struct Finger (Surface? Surface, uint Serial, double X, double Y);

        /// <summary>True while there is a touch screen, which clients are told.</summary>
        public bool HasTouch {
            get => _hasTouch;
            set {
                if (_hasTouch == value)
                    return;

                if (!value)
                    TouchCancel ();
                _hasTouch = value;
                foreach (var seat in _seats)
                    seat.Capabilities (Capabilities);
                Done ();
            }
        }

        private WlSeatCapability Capabilities
            => WlSeatCapability.Pointer | WlSeatCapability.Keyboard | (_hasTouch ? WlSeatCapability.Touch : 0);

        private IEnumerable<WlTouch> TouchesOf (WaylandClient client) => _touches.Where (t => t.Client == client);

        public void TouchDown (int id, double x, double y)
        {
            // A touch on a dark screen only lights it.
            if (_compositor.Activity () || _fingers.ContainsKey (id))
                return;

            var surface = _compositor.Switcher is not null || _compositor.Overview is not null || _compositor.Assist?.Covers (x, y) == true ? null : _compositor.SurfaceAt (x, y);
            var listens = surface is not null && !_compositor.Clipboard.Dragging && !_compositor.SelectingArea && _drag is null
                && TouchesOf (surface.Resource.Client).Any ();
            if (!listens) {
                // One finger can be the mouse, not two.
                if (_fingers.Values.Any (f => f.Surface is null))
                    return;

                _fingers[id] = new Finger (null, 0, x, y);
                PointerMoved (x, y);
                PointerButton (FirstButton, true);
                return;
            }

            if (_compositor.Grab is { } grab && surface!.Resource.Client != grab.Surface.Resource.Client) {
                _compositor.DismissGrab ();
                Done ();
                return;
            }

            if (_compositor.Grab is null) {
                if (surface!.Root.Role is not InputPopup)
                    _compositor.FocusLayer (surface.Root.Role as LayerSurface);
                if (surface.Root.Role is IWindowRole { Window: Toplevel window })
                    _compositor.Activate (window);
            }

            var serial = _buttonSerial = _compositor.Server.NextSerial ();
            _fingers[id] = new Finger (surface, serial, x, y);
            var origin = _compositor.OriginOf (surface!);
            foreach (var touch in TouchesOf (surface!.Resource.Client)) {
                touch.Down (serial, Time, surface.Resource, id, (x - origin.X) * surface.Units, (y - origin.Y) * surface.Units);
                touch.Frame ();
            }

            Done ();
        }

        public void TouchMotion (int id, double x, double y)
        {
            _compositor.Activity ();
            if (!_fingers.TryGetValue (id, out var finger))
                return;

            _fingers[id] = finger with { X = x, Y = y };
            if (finger.Surface is not { } surface) {
                PointerMoved (x, y);
                return;
            }

            if (surface.Resource.IsDestroyed)
                return;

            var origin = _compositor.OriginOf (surface);
            foreach (var touch in TouchesOf (surface.Resource.Client)) {
                touch.Motion (Time, id, (x - origin.X) * surface.Units, (y - origin.Y) * surface.Units);
                touch.Frame ();
            }

            Done ();
        }

        public void TouchUp (int id)
        {
            _compositor.Activity ();
            if (!_fingers.Remove (id, out var finger))
                return;

            if (finger.Surface is not { } surface) {
                PointerButton (FirstButton, false);
                return;
            }

            if (surface.Resource.IsDestroyed)
                return;

            _releaseSerial = _compositor.Server.NextSerial ();
            foreach (var touch in TouchesOf (surface.Resource.Client)) {
                touch.Up (_releaseSerial, Time, id);
                touch.Frame ();
            }

            Done ();
        }

        /// <summary>The fingers can no longer be followed: clients are to undo what they had begun.</summary>
        public void TouchCancel ()
        {
            foreach (var client in _fingers.Values.Select (f => f.Surface?.Resource).Where (r => r is { IsDestroyed: false })
                         .Select (r => r!.Client).Distinct ().ToArray ())
                foreach (var touch in TouchesOf (client))
                    touch.Cancel ();

            var mouse = _fingers.Values.Any (f => f.Surface is null);
            _fingers.Clear ();
            if (mouse)
                PointerButton (FirstButton, false);
            Done ();
        }

        // A client moving or resizing its window by a finger on it: the finger is the mouse from here on.
        private bool TakeFinger (Toplevel window, uint serial)
        {
            var found = _fingers.Where (f => f.Value.Serial == serial && f.Value.Surface?.Resource.Client == window.Surface.Resource.Client)
                .Select (f => (int?) f.Key).FirstOrDefault ();
            if (found is not { } id || _heldButtons.Count > 0)
                return false;

            var finger = _fingers[id];
            foreach (var touch in TouchesOf (window.Surface.Resource.Client))
                touch.Cancel ();
            foreach (var other in _fingers.Where (f => f.Value.Surface?.Resource.Client == window.Surface.Resource.Client).Select (f => f.Key).ToArray ())
                _fingers.Remove (other);

            _fingers[id] = finger with { Surface = null };
            _pointerPresent = true;
            (_x, _y) = (_pressX, _pressY) = (finger.X, finger.Y);
            _heldButtons.Add (FirstButton);
            return true;
        }
    }
}
