using Majorsilence.Wayland.Protocols;

namespace Majorsilence.Wayland.Windowing
{
    /// <summary>
    /// A lock on the session (<c>ext-session-lock</c>): until <see cref="Unlock"/>, the compositor shows only
    /// this program's <see cref="LockSurface"/>s. If the program exits without unlocking, the screen stays
    /// locked. From <see cref="WindowSystem.LockSession"/>.
    /// </summary>
    public sealed class SessionLock
    {
        private readonly WindowSystem _system;
        private readonly List<LockSurface> _surfaces = new ();
        private ExtSessionLockV1? _lock;

        internal SessionLock (WindowSystem system, ExtSessionLockV1 proxy)
        {
            _system = system;
            _lock = proxy;
            proxy.Locked += () => {
                IsLocked = true;
                Locked?.Invoke ();
            };
            proxy.Finished += () => {
                End (unlocking: false);
                Finished?.Invoke ();
            };
        }

        /// <summary>True once the compositor shows nothing but the lock surfaces.</summary>
        public bool IsLocked { get; private set; }

        /// <summary>The screen is locked.</summary>
        public event Action? Locked;

        /// <summary>The compositor refused, typically because another program holds the lock.</summary>
        public event Action? Finished;

        /// <summary>A surface to cover <paramref name="output"/>; show it at once, one for each output.</summary>
        public LockSurface CreateSurface (Output output)
        {
            ArgumentNullException.ThrowIfNull (output);
            var surface = new LockSurface (_system, this, output);
            _surfaces.Add (surface);
            return surface;
        }

        /// <summary>Unlocks the session. Only after <see cref="Locked"/>.</summary>
        public void Unlock ()
        {
            if (!IsLocked || _lock is null)
                throw new InvalidOperationException ("The session is not locked.");

            End (unlocking: true);
            // The compositor must have heard before this program goes away, or the screen stays locked.
            _system.Connection.Roundtrip ();
        }

        internal ExtSessionLockV1 Proxy => _lock ?? throw new InvalidOperationException ("The lock has ended.");

        private void End (bool unlocking)
        {
            foreach (var surface in _surfaces)
                surface.Dispose ();
            _surfaces.Clear ();
            if (unlocking)
                _lock?.UnlockAndDestroy ();
            else
                _lock?.Destroy ();
            _lock = null;
            IsLocked = false;
        }
    }

    /// <summary>What covers one output while the session is locked. The compositor decides its size.</summary>
    public sealed class LockSurface : Window
    {
        private readonly SessionLock _lock;
        private readonly Output _output;
        private ExtSessionLockSurfaceV1? _role;

        internal LockSurface (WindowSystem system, SessionLock owner, Output output) : base (system)
        {
            _lock = owner;
            _output = output;
        }

        private protected override void CreateShellSurface (WlSurface surface)
        {
            _role = _lock.Proxy.GetLockSurface (surface, _output.Proxy);
            _role.Configure += (serial, width, height) => {
                ApplySize (new ((int) width, (int) height));
                _role?.AckConfigure (serial);
                Configured ();
            };
        }

        private protected override void DestroyShellSurface ()
        {
            _role?.Destroy ();
            _role = null;
        }

        // Nothing may be committed until the first configure has been answered.
        private protected override bool CommitsFirst => false;

        private protected override System.Drawing.Size Constrain (System.Drawing.Size requested) => Size;
    }
}
