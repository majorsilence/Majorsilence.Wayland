using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    // Capturing the pointer (pointer-constraints and relative-pointer), as games and remote desktops do, and
    // the gestures of a touchpad (pointer-gestures).
    internal sealed partial class Seat
    {
        // Fingers, at which a sideways swipe is the compositor's and goes to another workspace.
        private const int WorkspaceFingers = 3;
        // How far they must travel, in libinput's units, to mean it.
        private const double WorkspaceSwipe = 120;

        private readonly List<ZwpRelativePointerV1> _relative = new ();
        private readonly List<Constraint> _constraints = new ();
        private readonly List<(ZwpPointerGestureSwipeV1 Gesture, WlPointer Pointer)> _swipes = new ();
        private readonly List<(ZwpPointerGesturePinchV1 Gesture, WlPointer Pointer)> _pinches = new ();
        private readonly List<(ZwpPointerGestureHoldV1 Gesture, WlPointer Pointer)> _holds = new ();
        // The one holding the pointer now.
        private Constraint? _constraint;
        // Where the pointer was last said to be, whether or not it went there.
        private (double X, double Y)? _raw;
        // Set once the device itself has said how far it moved.
        private bool _deltas;
        private (Gesture Kind, Surface? Surface, int Fingers, double X, double Y)? _gesture;

        internal enum Gesture { Swipe, Pinch, Hold }

        /// <summary>Where the pointer is, which is not always where it was last put.</summary>
        public (double X, double Y) Position => (_x, _y);

        private void CreatePointerGlobals ()
        {
            _compositor.Server.CreateGlobal<ZwpRelativePointerManagerV1> (1, manager => manager.GetRelativePointer += (relative, pointer) => {
                _relative.Add (relative);
                relative.Destroyed += () => _relative.Remove (relative);
            });
            _compositor.Server.CreateGlobal<ZwpPointerConstraintsV1> (1, BindConstraints);
            _compositor.Server.CreateGlobal<ZwpPointerGesturesV1> (3, BindGestures);
        }

        /// <summary>
        /// How far a mouse or touchpad moved, both as sped up and as it was. Call it before saying where that
        /// takes the pointer.
        /// </summary>
        public void PointerRelative (double x, double y, double rawX, double rawY)
        {
            _deltas = true;
            SendRelative (x, y, rawX, rawY);
        }

        private void SendRelative (double x, double y, double rawX, double rawY)
        {
            if (_pointerFocus is not { } focus || x == 0 && y == 0 && rawX == 0 && rawY == 0)
                return;

            var time = (ulong) (System.Diagnostics.Stopwatch.GetElapsedTime (_started).TotalMilliseconds * 1000);
            foreach (var relative in _relative.Where (r => r.Client == focus.Resource.Client)) {
                // The sped-up movement is in the surface's units; the raw one is the device's.
                relative.RelativeMotion ((uint) (time >> 32), (uint) time, x * focus.Units, y * focus.Units, rawX, rawY);
                foreach (var pointer in PointersOf (focus))
                    pointer.Frame ();
            }
        }

        // Where a move really takes the pointer: nowhere if it is locked, and not out of where it is confined.
        private (double X, double Y) Constrain (double x, double y)
        {
            // A device that only says where it is still tells how far that is from where it said last.
            if (!_deltas && _raw is var (lastX, lastY))
                SendRelative (x - lastX, y - lastY, x - lastX, y - lastY);
            _raw = (x, y);
            _deltas = false;

            if (_constraint is not { } held)
                return (x, y);
            if (held.Locked is not null)
                return (_x, _y);

            // Along a wall, if not through it.
            return held.Takes (this, x, y) ? (x, y)
                : held.Takes (this, x, _y) ? (x, _y)
                : held.Takes (this, _x, y) ? (_x, y)
                : (_x, _y);
        }

        // Begins or ends a capture, as the focus and the pointer's place now call for.
        private void UpdateConstraint ()
        {
            if (_constraint is { } held && !Holds (held, inside: false))
                Release (held);

            if (_constraint is null && _constraints.FirstOrDefault (c => !c.Spent && Holds (c, inside: true)) is { } next) {
                _constraint = next;
                next.Locked?.Locked ();
                next.Confined?.Confined ();
            }
        }

        // Only for the surface under the pointer, in the window being typed into.
        private bool Holds (Constraint constraint, bool inside)
            => !_compositor.IsLocked && _drag is null && _pointerPresent && constraint.Surface == _pointerFocus
                && _keyboardFocus?.Root == constraint.Surface.Root && (!inside || constraint.Takes (this, _x, _y));

        private void Release (Constraint constraint)
        {
            _constraint = null;
            // One that was asked for once is used up.
            constraint.Spent = !constraint.Persistent;
            if (constraint.Locked is { IsDestroyed: false } locked) {
                locked.Unlocked ();
                Warp (constraint);
            }

            if (constraint.Confined is { IsDestroyed: false } confined)
                confined.Unconfined ();
        }

        // The client's own pointer may have travelled while ours was held: it says where it has got to.
        private void Warp (Constraint constraint)
        {
            if (constraint.Hint is not var (ownX, ownY) || constraint.Surface.Resource.IsDestroyed)
                return;

            var (x, y) = (ownX / constraint.Surface.Units, ownY / constraint.Surface.Units);
            if (!constraint.Surface.TakesInput ((int) x, (int) y))
                return;

            var origin = _compositor.OriginOf (constraint.Surface);
            (_x, _y) = (origin.X + x, origin.Y + y);
            _compositor.ScheduleFrame ();
        }

        private void BindConstraints (ZwpPointerConstraintsV1 manager)
        {
            manager.LockPointer += (locked, surface, _, region, lifetime) => {
                if (Constrain (manager, surface, region, lifetime) is not { } constraint)
                    return;

                constraint.Locked = locked;
                locked.SetCursorPositionHint += (x, y) => constraint.PendingHint = (x, y);
                locked.SetRegion += changed => constraint.Change (changed is null ? null : _compositor.Find (changed)?.Copy ());
                locked.Destroyed += () => Drop (constraint);
                Refresh ();
            };
            manager.ConfinePointer += (confined, surface, _, region, lifetime) => {
                if (Constrain (manager, surface, region, lifetime) is not { } constraint)
                    return;

                constraint.Confined = confined;
                confined.SetRegion += changed => constraint.Change (changed is null ? null : _compositor.Find (changed)?.Copy ());
                confined.Destroyed += () => Drop (constraint);
                Refresh ();
            };
        }

        private Constraint? Constrain (ZwpPointerConstraintsV1 manager, WlSurface resource, WlRegion? region, ZwpPointerConstraintsV1Lifetime lifetime)
        {
            if (_compositor.Find (resource) is not { } surface)
                return null;

            if (_constraints.Any (c => c.Surface == surface)) {
                manager.PostError ((uint) ZwpPointerConstraintsV1Error.AlreadyConstrained, "The surface already has a constraint.");
                return null;
            }

            var constraint = new Constraint (surface, lifetime == ZwpPointerConstraintsV1Lifetime.Persistent) {
                Region = region is null ? null : _compositor.Find (region)?.Copy ()
            };
            surface.Applied += constraint.Apply;
            _constraints.Add (constraint);
            return constraint;
        }

        private void Drop (Constraint constraint)
        {
            constraint.Surface.Applied -= constraint.Apply;
            _constraints.Remove (constraint);
            if (_constraint == constraint) {
                _constraint = null;
                Warp (constraint);
                Refresh ();
            }
        }

        private void BindGestures (ZwpPointerGesturesV1 manager)
        {
            manager.GetSwipeGesture += (gesture, pointer) => {
                _swipes.Add ((gesture, pointer));
                gesture.Destroyed += () => _swipes.RemoveAll (g => g.Gesture == gesture);
            };
            manager.GetPinchGesture += (gesture, pointer) => {
                _pinches.Add ((gesture, pointer));
                gesture.Destroyed += () => _pinches.RemoveAll (g => g.Gesture == gesture);
            };
            manager.GetHoldGesture += (gesture, pointer) => {
                _holds.Add ((gesture, pointer));
                gesture.Destroyed += () => _holds.RemoveAll (g => g.Gesture == gesture);
            };
        }

        /// <summary>Fingers have begun to do something on the touchpad.</summary>
        public void GestureBegin (Gesture kind, int fingers)
        {
            if (_compositor.Activity ())
                return;

            // A swipe of the compositor's own is heard of by nobody else.
            var ours = kind == Gesture.Swipe && fingers == WorkspaceFingers && !_compositor.IsLocked;
            _gesture = (kind, ours ? null : _pointerFocus, fingers, 0, 0);
            if (_gesture?.Surface is not { } surface)
                return;

            var serial = _compositor.Server.NextSerial ();
            if (kind == Gesture.Swipe)
                foreach (var (gesture, _) in _swipes.Where (g => g.Pointer.Client == surface.Resource.Client))
                    gesture.Begin (serial, Time, surface.Resource, (uint) fingers);
            else if (kind == Gesture.Pinch)
                foreach (var (gesture, _) in _pinches.Where (g => g.Pointer.Client == surface.Resource.Client))
                    gesture.Begin (serial, Time, surface.Resource, (uint) fingers);
            else
                foreach (var (gesture, _) in _holds.Where (g => g.Pointer.Client == surface.Resource.Client))
                    gesture.Begin (serial, Time, surface.Resource, (uint) fingers);
            Done ();
        }

        /// <summary>How they have moved since last heard of; a pinch also says how far apart they are.</summary>
        public void GestureUpdate (double x, double y, double scale = 1, double rotation = 0)
        {
            _compositor.Activity ();
            if (_gesture is not { } now)
                return;

            _gesture = now with { X = now.X + x, Y = now.Y + y };
            if (now.Surface is not { Resource.IsDestroyed: false } surface)
                return;

            if (now.Kind == Gesture.Swipe)
                foreach (var (gesture, _) in _swipes.Where (g => g.Pointer.Client == surface.Resource.Client))
                    gesture.Update (Time, x, y);
            else if (now.Kind == Gesture.Pinch)
                foreach (var (gesture, _) in _pinches.Where (g => g.Pointer.Client == surface.Resource.Client))
                    gesture.Update (Time, x, y, scale, rotation);
            Done ();
        }

        public void GestureEnd (bool cancelled)
        {
            _compositor.Activity ();
            if (_gesture is not { } over)
                return;

            _gesture = null;
            if (over.Surface is null) {
                // The fingers push the workspace along: leftwards brings on the one to the right.
                if (!cancelled && over.Kind == Gesture.Swipe && over.Fingers == WorkspaceFingers
                    && Math.Abs (over.X) >= WorkspaceSwipe && Math.Abs (over.X) > Math.Abs (over.Y))
                    _compositor.SwitchWorkspace (_compositor.Workspace + (over.X < 0 ? 1 : -1));
                return;
            }

            if (over.Surface.Resource.IsDestroyed)
                return;

            var (serial, client, flag) = (_compositor.Server.NextSerial (), over.Surface.Resource.Client, cancelled ? 1 : 0);
            if (over.Kind == Gesture.Swipe)
                foreach (var (gesture, _) in _swipes.Where (g => g.Pointer.Client == client))
                    gesture.End (serial, Time, flag);
            else if (over.Kind == Gesture.Pinch)
                foreach (var (gesture, _) in _pinches.Where (g => g.Pointer.Client == client))
                    gesture.End (serial, Time, flag);
            else
                foreach (var (gesture, _) in _holds.Where (g => g.Pointer.Client == client))
                    gesture.End (serial, Time, flag);
            Done ();
        }

        private sealed class Constraint (Surface surface, bool persistent)
        {
            private Region? _next;
            private bool _changed;

            public Surface Surface { get; } = surface;
            public bool Persistent { get; } = persistent;
            public ZwpLockedPointerV1? Locked { get; set; }
            public ZwpConfinedPointerV1? Confined { get; set; }
            public Region? Region { get; set; }
            public (double X, double Y)? PendingHint { get; set; }
            public (double X, double Y)? Hint { get; private set; }
            public bool Spent { get; set; }

            // Both take effect with the surface's next commit.
            public void Change (Region? region) => (_next, _changed) = (region, true);

            public void Apply ()
            {
                if (_changed)
                    (Region, _changed) = (_next, false);
                Hint = PendingHint ?? Hint;
            }

            public bool Takes (Seat seat, double x, double y)
            {
                if (Surface.Resource.IsDestroyed)
                    return false;

                var origin = seat._compositor.OriginOf (Surface);
                var (across, down) = ((int) Math.Floor (x - origin.X), (int) Math.Floor (y - origin.Y));
                return Surface.TakesInput (across, down)
                    && (Region?.Contains ((int) (across * Surface.Units), (int) (down * Surface.Units)) ?? true);
            }
        }
    }

    // Letting a virtual machine or a remote desktop have the keys that are otherwise the compositor's
    // (keyboard-shortcuts-inhibit). Super+Shift+Escape takes them back.
    internal sealed partial class Seat
    {
        private const uint Escape = 1;

        private readonly List<(ZwpKeyboardShortcutsInhibitorV1 Inhibitor, Surface Surface)> _inhibitors = new ();
        // Those the person has overruled, until the surface is left and come back to.
        private readonly HashSet<Surface> _overruled = new ();
        private ZwpKeyboardShortcutsInhibitorV1? _inhibiting;

        /// <summary>True while the window being typed into has the shortcuts.</summary>
        public bool ShortcutsInhibited => _inhibiting is not null;

        private void BindShortcutsInhibit (ZwpKeyboardShortcutsInhibitManagerV1 manager)
            => manager.InhibitShortcuts += (inhibitor, resource, _) => {
                if (_compositor.Find (resource) is not { } surface)
                    return;

                if (_inhibitors.Any (i => i.Surface == surface)) {
                    manager.PostError ((uint) ZwpKeyboardShortcutsInhibitManagerV1Error.AlreadyInhibited, "The surface already inhibits shortcuts.");
                    return;
                }

                _inhibitors.Add ((inhibitor, surface));
                inhibitor.Destroyed += () => {
                    _inhibitors.RemoveAll (i => i.Inhibitor == inhibitor);
                    if (_inhibiting == inhibitor)
                        _inhibiting = null;
                };
                UpdateInhibitor ();
                _compositor.Server.Flush ();
            };

        private void UpdateInhibitor ()
        {
            _overruled.RemoveWhere (s => s != _keyboardFocus);
            var wanted = _compositor.IsLocked || _keyboardFocus is not { } focus || _overruled.Contains (focus)
                ? null : _inhibitors.FirstOrDefault (i => i.Surface.Root == focus.Root).Inhibitor;
            if (wanted == _inhibiting)
                return;

            if (_inhibiting is { IsDestroyed: false } old)
                old.Inactive ();
            _inhibiting = wanted;
            wanted?.Active ();
        }
    }
}
