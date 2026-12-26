using System.Collections.Concurrent;
using System.Drawing;
using System.Runtime.ExceptionServices;
using Majorsilence.Forms.Backends;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Windowing;
using Tmds.DBus.Protocol;
using MF = Majorsilence.Forms;

namespace Majorsilence.Forms.Wayland
{
    /// <summary>
    /// Hosts Majorsilence.Forms directly on a Wayland compositor. Forms draws everything, title bars
    /// included, with SkiaSharp into shared memory; this backend supplies the windows, input and loop.
    /// </summary>
    /// <remarks>
    /// The thread that first needs the display becomes the UI thread. Wayland tells applications nothing
    /// about where their windows are, so screen coordinates are made up: each top-level window is wherever
    /// it was last put (0, 0 to begin with), and popups are placed relative to their parent.
    /// </remarks>
    public sealed class WaylandPlatformBackend : IPlatformBackend, IDisposable
    {
        private readonly Func<WindowSystem> _connect;
        // Work posted before the display is connected, which must happen on the UI thread.
        private readonly ConcurrentQueue<Action> _early = new ();
        private WindowSystem? _system;
        private int _threadId = -1;
        private volatile bool _running;
        private int _loopDepth;
        private bool _disposed;

        /// <summary>Creates a backend for the compositor named by the environment.</summary>
        public WaylandPlatformBackend () : this (WindowSystem.Connect) { }

        /// <summary>Creates a backend for the compositor listening on <paramref name="display"/>.</summary>
        public WaylandPlatformBackend (string display) : this (() => WindowSystem.Connect (WaylandConnection.Connect (display))) { }

        internal WaylandPlatformBackend (Func<WindowSystem> connect) => _connect = connect;

        /// <inheritdoc/>
        public string Name => "Wayland";

        // Where xdg-desktop-portal is looked for.
        internal string? PortalBusAddress { get; set; } = DBusAddress.Session;

        internal WindowSystem System {
            get {
                Initialize ();
                return _system!;
            }
        }

        /// <inheritdoc/>
        public void Initialize ()
        {
            ObjectDisposedException.ThrowIf (_disposed, this);
            if (_system is not null)
                return;

            try {
                _system = _connect ();
            } catch (Exception ex) when (ex is IOException or InvalidOperationException or DllNotFoundException) {
                throw new InvalidOperationException (
                    "The Wayland backend could not connect to a compositor: " + ex.Message
                    + " It needs a Wayland session and libwayland-client; use Majorsilence.Forms.Headless without a display.", ex);
            }

            _threadId = Environment.CurrentManagedThreadId;
            // WinForms Application.Idle: raised each time the queue empties, in the main loop and modal ones.
            _system.Loop.Idle += () => {
                if (_loopDepth > 0)
                    MF.Application.RaiseIdle ();
            };
            MF.Theme.WarmupFonts ();
            while (_early.TryDequeue (out var action))
                _system.Loop.Post (action);
        }

        /// <inheritdoc/>
        public void RunMainLoop (CancellationToken token)
        {
            Initialize ();
            var loop = _system!.Loop;
            _running = true;
            using var registration = token.Register (loop.Wake);

            // So that what follows an await in a handler runs on this thread again, as WinForms has it.
            var previous = SynchronizationContext.Current;
            var installed = InstallSynchronizationContext (previous);
            _loopDepth++;
            try {
                while (_running && !token.IsCancellationRequested && !_disposed)
                    Turn (-1);

                if (!_disposed)
                    Turn (0);
            } finally {
                _loopDepth--;
                if (installed)
                    SynchronizationContext.SetSynchronizationContext (previous);
            }
        }

        // Unless the program has one of its own, or has said that it wants none. A plain one counts as none.
        private static bool InstallSynchronizationContext (SynchronizationContext? current)
        {
            if (!MF.WindowsFormsSynchronizationContext.AutoInstall
                || current is not null && current.GetType () != typeof (SynchronizationContext))
                return false;

            SynchronizationContext.SetSynchronizationContext (new MF.WindowsFormsSynchronizationContext ());
            return true;
        }

        /// <inheritdoc/>
        public void Stop ()
        {
            _running = false;
            _system?.Loop.Wake ();
        }

        /// <inheritdoc/>
        public void Post (Action action)
        {
            ArgumentNullException.ThrowIfNull (action);

            void Guarded ()
            {
                try {
                    action ();
                } catch (Exception ex) when (MF.Application.RaiseThreadException (ex)) {
                    // Reported to Application.ThreadException; the loop keeps running, as upstream's does.
                }
            }

            if (_system is { } system)
                system.Loop.Post (Guarded);
            else
                _early.Enqueue (Guarded);
        }

        /// <inheritdoc/>
        public void Invoke (Action action)
        {
            ArgumentNullException.ThrowIfNull (action);
            if (CheckAccess ()) {
                action ();
                return;
            }

            using var done = new ManualResetEventSlim (false);
            ExceptionDispatchInfo? error = null;
            Post (() => {
                try {
                    action ();
                } catch (Exception ex) {
                    error = ExceptionDispatchInfo.Capture (ex);
                } finally {
                    done.Set ();
                }
            });
            done.Wait ();
            error?.Throw ();
        }

        /// <inheritdoc/>
        public T Invoke<T> (Func<T> func)
        {
            ArgumentNullException.ThrowIfNull (func);
            if (CheckAccess ())
                return func ();

            T result = default!;
            Invoke (() => { result = func (); });
            return result;
        }

        /// <inheritdoc/>
        public bool CheckAccess () => _threadId == -1 || Environment.CurrentManagedThreadId == _threadId;

        /// <inheritdoc/>
        public void DoEvents ()
        {
            if (_system is not null)
                Turn (0);
        }

        /// <inheritdoc/>
        public IWindowBackend CreateWindow (WindowBase owner, bool isPopup)
        {
            Initialize ();
            return new WaylandWindowHost (this, owner, isPopup);
        }

        /// <inheritdoc/>
        public IPlatformTimer CreateTimer ()
        {
            Initialize ();
            return new WaylandTimer (this);
        }

        /// <inheritdoc/>
        public string GetClipboardText () => Invoke (() => System.Clipboard.GetText ());

        /// <inheritdoc/>
        public void SetClipboardText (string text) => Invoke (() => System.Clipboard.SetText (text ?? string.Empty));

        /// <inheritdoc/>
        public void ClearClipboard () => Invoke (() => System.Clipboard.Clear ());

        /// <inheritdoc/>
        public ScreenInfo[] GetScreens ()
        {
            var outputs = System.Outputs;
            var screens = new ScreenInfo[outputs.Count];
            for (var i = 0; i < screens.Length; i++) {
                var output = outputs[i];
                var position = output.Bounds.Location;
                // Device pixels, as ScreenInfo is documented. Wayland has no primary output and does not say
                // how much of one the panels take.
                var bounds = new Rectangle (position.X * output.IntegerScale, position.Y * output.IntegerScale,
                    output.PixelSize.Width, output.PixelSize.Height);
                screens[i] = new ScreenInfo (output.Name, bounds, bounds, i == 0);
            }

            return screens;
        }

        /// <inheritdoc/>
        public void RunModalLoop (Task completed)
        {
            ArgumentNullException.ThrowIfNull (completed);
            var loop = System.Loop;

            // The task may complete on another thread with nothing queued to end the wait.
            completed.ContinueWith (_ => loop.Wake (), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);

            _loopDepth++;
            try {
                while (!completed.IsCompleted && !_disposed)
                    Turn (-1);
            } finally {
                _loopDepth--;
            }
        }

        /// <summary>Disconnects from the compositor.</summary>
        public void Dispose ()
        {
            if (_disposed)
                return;

            _disposed = true;
            _running = false;
            _system?.Dispose ();
        }

        private void Turn (int timeout)
        {
            try {
                _system!.Loop.RunOnce (timeout);
            } catch (Exception ex) when (MF.Application.RaiseThreadException (ex)) {
                // As above.
            }
        }

        private sealed class WaylandTimer : IPlatformTimer
        {
            private readonly WaylandPlatformBackend _backend;
            private readonly LoopTimer _timer;

            public WaylandTimer (WaylandPlatformBackend backend)
            {
                _backend = backend;
                _timer = backend._system!.Loop.CreateTimer ();
                _timer.Tick += () => {
                    try {
                        Tick?.Invoke ();
                    } catch (Exception ex) when (MF.Application.RaiseThreadException (ex)) {
                        // As above.
                    }
                };
            }

            public event Action? Tick;

            public double IntervalMilliseconds {
                get => _timer.IntervalMilliseconds;
                set => OnLoop (() => _timer.IntervalMilliseconds = value);
            }

            public void Start () => OnLoop (() => {
                if (!_timer.IsRunning)
                    _timer.Start ();
            });

            public void Stop () => OnLoop (_timer.Stop);

            public void Dispose () => Stop ();

            // The loop's timers belong to its thread.
            private void OnLoop (Action action)
            {
                if (_backend.CheckAccess ())
                    action ();
                else
                    _backend.Post (action);
            }
        }
    }
}
