namespace Majorsilence.Compositor
{
    /// <summary>
    /// Sees to it that a machine going to sleep wakes up locked: sleep is held back until the screen is
    /// covered. Also locks when asked to from outside.
    /// </summary>
    internal sealed class SuspendLock
    {
        private readonly Compositor _compositor;
        private readonly Action _startLocker, _holdSleep, _allowSleep;
        private bool _sleeping;

        /// <param name="compositor">The one to lock.</param>
        /// <param name="startLocker">Starts the lock program.</param>
        /// <param name="holdSleep">Asks to be waited for before the machine sleeps.</param>
        /// <param name="allowSleep">Says there is nothing more to wait for.</param>
        public SuspendLock (Compositor compositor, Action startLocker, Action holdSleep, Action allowSleep)
        {
            (_compositor, _startLocker, _holdSleep, _allowSleep) = (compositor, startLocker, holdSleep, allowSleep);
            compositor.SessionLocked += () => {
                if (_sleeping)
                    _allowSleep ();
            };
            holdSleep ();
        }

        /// <summary>The machine is about to sleep (true), or has woken.</summary>
        public void Sleeping (bool going)
        {
            _sleeping = going;
            if (!going)
                _holdSleep ();
            else if (_compositor.IsSecured)
                _allowSleep ();
            else
                Lock ();
            // Should the lock program fail, the system stops waiting by itself after a few seconds.
        }

        /// <summary>Locks, unless that is already done or on its way.</summary>
        public void Lock ()
        {
            if (!_compositor.IsLocked)
                _startLocker ();
        }
    }
}
