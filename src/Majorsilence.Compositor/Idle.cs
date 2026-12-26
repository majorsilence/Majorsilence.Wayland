using System.Diagnostics;
using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    // What happens when nobody touches anything: the screen goes dark, and then locks. A program showing
    // something to be watched says so (idle-inhibit), and while it is in sight neither happens.
    internal sealed partial class Compositor
    {
        private readonly List<Surface> _inhibitors = new ();
        private WaylandTimer? _idle;
        private long _active;
        private TimeSpan _blankAfter, _lockAfter;
        private bool _lockAsked;

        /// <summary>True while the screen is dark for want of anybody using it.</summary>
        public bool IsBlanked { get; private set; }

        /// <summary>Raised when <see cref="IsBlanked"/> changes, for whoever can switch a monitor off.</summary>
        public event Action? BlankedChanged;

        /// <summary>Locks the screen. Without it the screen is never locked for being left alone.</summary>
        public Action? LockWhenIdle { get; set; }

        /// <summary>How long without input before the screen goes dark, and before it locks. Zero is never.</summary>
        public void SetIdle (TimeSpan blankAfter, TimeSpan lockAfter)
        {
            (_blankAfter, _lockAfter) = (blankAfter, lockAfter);
            _idle ??= Server.CreateTimer (CheckIdle);
            Activity ();
            Schedule (TimeSpan.Zero);
        }

        /// <summary>Somebody is there. True if the screen was dark, and this did no more than light it.</summary>
        public bool Activity ()
        {
            _active = Stopwatch.GetTimestamp ();
            _lockAsked = false;
            Resume ();
            var woke = IsBlanked;
            if (woke)
                Blank (false);
            // The timer rests once everything it waits for has happened.
            if (woke || (_blankAfter == TimeSpan.Zero && _lockAfter > TimeSpan.Zero))
                Schedule (TimeSpan.Zero);
            return woke;
        }

        private void CheckIdle ()
        {
            // As long as something is being watched, the time does not run.
            if (_inhibitors.Any (s => !IsLocked && s.IsOnOutput))
                _active = Stopwatch.GetTimestamp ();

            var idle = Stopwatch.GetElapsedTime (_active);
            if (_blankAfter > TimeSpan.Zero && idle >= _blankAfter && !IsBlanked)
                Blank (true);
            if (_lockAfter > TimeSpan.Zero && idle >= _lockAfter && !_lockAsked) {
                _lockAsked = true;
                if (!IsLocked)
                    LockWhenIdle?.Invoke ();
            }

            Schedule (idle);
        }

        // For whichever comes next, of darkness and locking.
        private void Schedule (TimeSpan idle)
        {
            var next = TimeSpan.MaxValue;
            if (_blankAfter > TimeSpan.Zero && !IsBlanked)
                next = _blankAfter - idle;
            if (_lockAfter > TimeSpan.Zero && !_lockAsked && _lockAfter - idle < next)
                next = _lockAfter - idle;
            if (next != TimeSpan.MaxValue)
                _idle?.Start (next > TimeSpan.FromMilliseconds (1) ? next : TimeSpan.FromMilliseconds (1));
        }

        private void Blank (bool blank)
        {
            IsBlanked = blank;
            BlankedChanged?.Invoke ();
            foreach (var power in _powers)
                SendPower (power);
            ScheduleFrame ();
        }

        private void BindIdleInhibit (ZwpIdleInhibitManagerV1 manager)
            => manager.CreateInhibitor += (inhibitor, wlSurface) => {
                if (Find (wlSurface) is not { } surface)
                    return;

                _inhibitors.Add (surface);
                inhibitor.Destroyed += () => {
                    _inhibitors.Remove (surface);
                    // What was being watched has ended: the time starts from here.
                    _active = Stopwatch.GetTimestamp ();
                };
            };
    }
}
