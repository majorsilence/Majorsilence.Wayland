using System.Collections.Concurrent;

namespace Majorsilence.Wayland.Windowing
{
    /// <summary>
    /// The UI thread's loop: Wayland events, work posted from other threads and timers. It belongs to the
    /// thread that created it; only <see cref="Post"/> and <see cref="Wake"/> may be called from others.
    /// Running it again from inside a handler (a modal dialog) is supported.
    /// </summary>
    public sealed class EventLoop : IDisposable
    {
        private readonly WaylandConnection _connection;
        private readonly ConcurrentQueue<Action> _posted = new ();
        private readonly List<LoopTimer> _timers = new ();
        private readonly int _threadId = Environment.CurrentManagedThreadId;
        private readonly object _wakeGate = new ();
        private int _wakeFd;
        private volatile bool _stopRequested;

        internal EventLoop (WaylandConnection connection)
        {
            _connection = connection;
            _wakeFd = LibC.EventFd (0, LibC.EFD_CLOEXEC | LibC.EFD_NONBLOCK);
            if (_wakeFd < 0)
                throw LibC.Error ("eventfd");
        }

        /// <summary>Raised when everything pending has been handled and the loop is about to wait.</summary>
        public event Action? Idle;

        // Runs after events and posted work, before waiting: where invalidated windows are drawn.
        internal Action? BeforeWait { get; set; }

        // One more descriptor to wait for, and what to call while it is readable. For the nested
        // compositor, which serves its own clients from the same thread.
        internal (int Descriptor, Action Ready)? Watched { get; set; }

        /// <summary>True on the thread that owns the loop.</summary>
        public bool CheckAccess () => Environment.CurrentManagedThreadId == _threadId;

        /// <summary>Queues work for the loop's thread. Safe from any thread.</summary>
        public void Post (Action action)
        {
            ArgumentNullException.ThrowIfNull (action);
            _posted.Enqueue (action);
            Wake ();
        }

        /// <summary>Interrupts a wait. Safe from any thread.</summary>
        public unsafe void Wake ()
        {
            lock (_wakeGate) {
                if (_wakeFd < 0)
                    return;

                ulong one = 1;
                // Fails only when the counter is full, and then a wake is already pending.
                _ = LibC.Write (_wakeFd, &one, sizeof (ulong));
            }
        }

        /// <summary>Creates a stopped timer that ticks on the loop's thread.</summary>
        public LoopTimer CreateTimer () => new (this);

        /// <summary>Runs until <paramref name="token"/> is cancelled or <see cref="Stop"/> is called.</summary>
        public void Run (CancellationToken token = default)
        {
            using var registration = token.Register (Wake);
            _stopRequested = false;
            while (!_stopRequested && !token.IsCancellationRequested && !_connection.IsDisposed)
                RunOnce (-1);

            _stopRequested = false;
            if (!_connection.IsDisposed)
                _connection.Flush ();
        }

        /// <summary>Makes the innermost <see cref="Run"/> return. Safe from any thread.</summary>
        public void Stop ()
        {
            _stopRequested = true;
            Wake ();
        }

        /// <summary>
        /// Handles whatever is pending, then waits at most <paramref name="timeoutMilliseconds"/> (-1 for as
        /// long as it takes) for something more and handles that.
        /// </summary>
        public unsafe void RunOnce (int timeoutMilliseconds)
        {
            RunPending ();
            if (_stopRequested || _connection.IsDisposed)
                return;

            if (timeoutMilliseconds != 0 && _posted.IsEmpty)
                Idle?.Invoke ();
            BeforeWait?.Invoke ();

            var wait = timeoutMilliseconds;
            if (!_posted.IsEmpty || _stopRequested)
                wait = 0;
            else if (NextTimerDelay () is { } delay && (wait < 0 || delay < wait))
                wait = delay;

            // False when events are already queued: nothing to wait for.
            var reading = _connection.PrepareRead ();
            if (!reading)
                wait = 0;

            var read = false;
            try {
                _connection.Flush ();

                var watched = Watched;
                var fds = stackalloc LibC.PollFd[3];
                fds[0] = new LibC.PollFd { Fd = _connection.FileDescriptor, Events = LibC.POLLIN };
                fds[1] = new LibC.PollFd { Fd = _wakeFd, Events = LibC.POLLIN };

                // An interrupted wait just returns early; the caller loops.
                fds[2] = new LibC.PollFd { Fd = watched?.Descriptor ?? -1, Events = LibC.POLLIN };   // -1 is skipped

                if (LibC.Poll (fds, 3, wait) > 0) {
                    if (fds[1].ReturnedEvents != 0) {
                        ulong count;
                        _ = LibC.Read (_wakeFd, &count, sizeof (ulong));
                    }

                    if (fds[0].ReturnedEvents != 0 && reading) {
                        read = true;
                        _connection.ReadEvents ();
                    }

                    if (fds[2].ReturnedEvents != 0)
                        watched?.Ready ();
                }
            } finally {
                if (reading && !read && !_connection.IsDisposed)
                    _connection.CancelRead ();
            }

            if (_connection.IsDisposed)
                return;

            RunPending ();
            if (_connection.IsDisposed)
                return;

            BeforeWait?.Invoke ();
            _connection.Flush ();
        }

        /// <inheritdoc/>
        public void Dispose ()
        {
            lock (_wakeGate) {
                if (_wakeFd >= 0)
                    _ = LibC.Close (_wakeFd);
                _wakeFd = -1;
            }
        }

        internal void Add (LoopTimer timer)
        {
            if (!_timers.Contains (timer))
                _timers.Add (timer);
        }

        internal void Remove (LoopTimer timer) => _timers.Remove (timer);

        private void RunPending ()
        {
            // Only what was queued on entry: work that reposts itself must not starve the display.
            for (var count = _posted.Count; count > 0 && _posted.TryDequeue (out var action); count--)
                action ();

            var now = Environment.TickCount64;
            // By index, backwards: a tick may start or stop timers, or run a nested loop.
            for (var i = _timers.Count - 1; i >= 0; i--) {
                if (i < _timers.Count && _timers[i].Due <= now)
                    _timers[i].Fire (now);
            }

            if (!_connection.IsDisposed)
                _connection.DispatchPending ();
        }

        private int? NextTimerDelay ()
        {
            if (_timers.Count == 0)
                return null;

            var due = long.MaxValue;
            foreach (var timer in _timers)
                due = Math.Min (due, timer.Due);

            return (int) Math.Clamp (due - Environment.TickCount64, 0, int.MaxValue);
        }
    }

    /// <summary>A repeating timer on an <see cref="EventLoop"/>. Use it only from the loop's thread.</summary>
    public sealed class LoopTimer : IDisposable
    {
        private readonly EventLoop _loop;
        private double _interval = 100;

        internal LoopTimer (EventLoop loop) => _loop = loop;

        /// <summary>Raised each time the interval elapses.</summary>
        public event Action? Tick;

        /// <summary>The time between ticks. Changing it while running restarts the wait.</summary>
        public double IntervalMilliseconds {
            get => _interval;
            set {
                _interval = Math.Max (1, value);
                if (IsRunning)
                    Start ();
            }
        }

        /// <summary>True between <see cref="Start"/> and <see cref="Stop"/>.</summary>
        public bool IsRunning { get; private set; }

        internal long Due { get; private set; }

        /// <summary>Starts, or restarts, the timer.</summary>
        public void Start ()
        {
            IsRunning = true;
            Due = Environment.TickCount64 + (long) _interval;
            _loop.Add (this);
        }

        /// <summary>Stops the timer.</summary>
        public void Stop ()
        {
            IsRunning = false;
            _loop.Remove (this);
        }

        /// <inheritdoc/>
        public void Dispose () => Stop ();

        // Missed ticks are dropped rather than delivered in a burst.
        internal void Fire (long now)
        {
            Due = now + (long) _interval;
            Tick?.Invoke ();
        }
    }
}
