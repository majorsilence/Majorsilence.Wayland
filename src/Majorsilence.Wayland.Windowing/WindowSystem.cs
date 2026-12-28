using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing.Input;

namespace Majorsilence.Wayland.Windowing
{
    /// <summary>
    /// A connection to the compositor with what windows need from it: the event loop, outputs, input and
    /// cursors. Create it, and use everything made from it, on one thread.
    /// </summary>
    public sealed class WindowSystem : IDisposable
    {
        private readonly WlRegistry _registry;
        private readonly List<Output> _outputs = new ();
        private readonly List<Seat> _seats = new ();
        private readonly List<Window> _windows = new ();
        private readonly Dictionary<WlSurface, Window> _surfaces = new ();
        private ZxdgOutputManagerV1? _outputManager;
        private WlDataDeviceManager? _dataDeviceManager;
        private bool _disposed;

        private WindowSystem (WaylandConnection connection, Func<IKeyboardLayout> keyboardLayouts)
        {
            Connection = connection;
            KeyboardLayouts = keyboardLayouts;
            Loop = new EventLoop (connection) { BeforeWait = RenderWindows };
            Clipboard = new Clipboard (this);
            StartupActivationToken = Environment.GetEnvironmentVariable ("XDG_ACTIVATION_TOKEN");
            // Programs this one starts must not spend it a second time.
            Environment.SetEnvironmentVariable ("XDG_ACTIVATION_TOKEN", null);

            _registry = connection.Display.GetRegistry ();
            _registry.Global += OnGlobal;
            _registry.GlobalRemove += OnGlobalRemove;
            connection.Roundtrip ();

            if (_compositor is null || _shm is null || _wmBase is null)
                throw new InvalidOperationException ("The compositor lacks wl_compositor, wl_shm or xdg_wm_base.");

            Cursors = new CursorManager (this);
            // A second round trip collects what the bound globals say about themselves.
            connection.Roundtrip ();
        }

        /// <summary>Raised when an output appears, disappears or the list otherwise changes.</summary>
        public event Action? OutputsChanged;

        /// <summary>The underlying connection, for protocols this library does not wrap.</summary>
        public WaylandConnection Connection { get; }

        /// <summary>The UI thread's loop.</summary>
        public EventLoop Loop { get; }

        /// <summary>The connected displays.</summary>
        public IReadOnlyList<Output> Outputs => _outputs;

        /// <summary>The system clipboard.</summary>
        public Clipboard Clipboard { get; }

        /// <summary>True when the compositor can draw title bars itself.</summary>
        public bool SupportsServerDecorations => DecorationManager is not null;

        private WlCompositor? _compositor;
        private WlShm? _shm;
        private XdgWmBase? _wmBase;

        internal WlCompositor Compositor => _compositor!;

        internal WlShm Shm => _shm!;

        internal XdgWmBase WmBase => _wmBase!;

        internal WlDataDeviceManager? DataDeviceManager => _dataDeviceManager;

        internal ZxdgExporterV2? Exporter { get; private set; }

        internal ZwpTextInputManagerV3? TextInputManager { get; private set; }

        internal XdgActivationV1? Activation { get; private set; }

        internal XdgWmDialogV1? DialogManager { get; private set; }

        internal XdgToplevelIconManagerV1? IconManager { get; private set; }

        // What the launcher handed us to be allowed to take focus; the first window shown spends it.
        internal string? StartupActivationToken { get; set; }

        internal WpViewporter? Viewporter { get; private set; }

        internal WpFractionalScaleManagerV1? FractionalScaleManager { get; private set; }

        internal ZxdgDecorationManagerV1? DecorationManager { get; private set; }

        /// <summary>Whether <see cref="CreateLayerSurface"/> surfaces can be shown.</summary>
        public bool SupportsLayerSurfaces => LayerShell is not null;

        internal ZwlrLayerShellV1? LayerShell { get; private set; }

        /// <summary>Whether <see cref="LockSession"/> can be used.</summary>
        public bool SupportsSessionLock => LockManager is not null;

        internal ExtSessionLockManagerV1? LockManager { get; private set; }

        /// <summary>Asks to lock the session; see <see cref="SessionLock"/>.</summary>
        public SessionLock LockSession ()
        {
            if (LockManager is not { } manager)
                throw new NotSupportedException ("The compositor cannot lock the session.");

            return new SessionLock (this, manager.Lock ());
        }

        internal WpCursorShapeManagerV1? CursorShapeManager { get; private set; }

        internal Func<IKeyboardLayout> KeyboardLayouts { get; }

        internal CursorManager Cursors { get; } = null!;

        /// <summary>The seat that last produced a press, which moves, resizes and grabs refer to.</summary>
        internal Seat? InputSeat { get; set; }

        internal IReadOnlyList<Seat> Seats => _seats;

        /// <summary>What a key types on the keyboard in use; see <see cref="IKeyboardLayout.Label"/>.</summary>
        public string? KeyLabel (uint keyCode, bool shift) => (InputSeat ?? _seats.FirstOrDefault ())?.KeyLabel (keyCode, shift);

        // The keyboard as the compositor describes it, for passing on: the last keymap, and each change to
        // the modifiers.
        internal byte[]? Keymap { get; private set; }

        internal event Action<byte[]>? KeymapReceived;

        internal event Action<uint, uint, uint, uint>? ModifiersReceived;

        internal void OnKeymapReceived (ReadOnlySpan<byte> keymap)
        {
            Keymap = keymap.ToArray ();
            KeymapReceived?.Invoke (Keymap);
        }

        internal void OnModifiersReceived (uint depressed, uint latched, uint locked, uint group)
            => ModifiersReceived?.Invoke (depressed, latched, locked, group);

        /// <summary>The grabbing popups on screen, each the parent of the next.</summary>
        internal List<Popup> GrabChain { get; } = new ();

        internal void MakeWayForGrab (Popup next)
        {
            while (GrabChain.Count > 0 && GrabChain[^1] != next.Parent)
                GrabChain[^1].Displace ();
        }

        internal void CutGrabChain (Popup popup)
        {
            while (GrabChain.Count > 0 && GrabChain[^1] != popup && GrabChain.Contains (popup))
                GrabChain[^1].Displace ();
            GrabChain.Remove (popup);
        }

        /// <summary>Connects to the compositor named by the environment.</summary>
        public static WindowSystem Connect () => Connect (WaylandConnection.Connect ());

        /// <summary>
        /// Uses an existing connection, which the window system then owns. <paramref name="keyboardLayouts"/>
        /// replaces libxkbcommon.
        /// </summary>
        public static WindowSystem Connect (WaylandConnection connection, Func<IKeyboardLayout>? keyboardLayouts = null)
        {
            ArgumentNullException.ThrowIfNull (connection);
            return new WindowSystem (connection, keyboardLayouts ?? (static () => new XkbKeyboardLayout ()));
        }

        /// <summary>
        /// Creates part of the desktop, such as a panel: set where it goes, then show it. The name says what
        /// it is, for the compositor.
        /// </summary>
        public LayerSurface CreateLayerSurface (Layer layer, string name)
        {
            ArgumentNullException.ThrowIfNull (name);
            return new LayerSurface (this, layer, name);
        }

        /// <summary>Creates a hidden top-level window.</summary>
        public Toplevel CreateToplevel ()
        {
            ObjectDisposedException.ThrowIf (_disposed, this);
            var window = new Toplevel (this);
            _windows.Add (window);
            return window;
        }

        /// <summary>Creates a hidden popup belonging to <paramref name="parent"/>.</summary>
        public Popup CreatePopup (Window parent)
        {
            ObjectDisposedException.ThrowIf (_disposed, this);
            ArgumentNullException.ThrowIfNull (parent);
            if (parent.System != this)
                throw new ArgumentException ("The parent belongs to another window system.", nameof (parent));
            return new Popup (parent);
        }

        /// <inheritdoc/>
        public void Dispose ()
        {
            if (_disposed)
                return;

            _disposed = true;
            foreach (var window in _windows.ToArray ())
                window.Dispose ();
            Clipboard.Dispose ();
            foreach (var seat in _seats)
                seat.Dispose ();
            Cursors.Dispose ();
            Loop.Dispose ();
            Connection.Dispose ();
        }

        internal void Register (WlSurface surface, Window window)
        {
            _surfaces[surface] = window;
            if (window is Popup or LayerSurface or LockSurface && !_windows.Contains (window))
                _windows.Add (window);
        }

        internal void Unregister (Window window, WlSurface surface)
        {
            _surfaces.Remove (surface);
            foreach (var seat in _seats)
                seat.Forget (window);
            if (window is Popup or LayerSurface or LockSurface)
                _windows.Remove (window);
        }

        internal void Forget (Toplevel window) => _windows.Remove (window);

        internal Window? FindWindow (WlSurface? surface)
            => surface is not null && _surfaces.TryGetValue (surface, out var window) ? window : null;

        internal Output? FindOutput (WlOutput proxy) => _outputs.Find (o => o.Proxy == proxy);

        internal void CursorChanged (Window window)
        {
            foreach (var seat in _seats)
                seat.RefreshCursor (window);
        }

        private void RenderWindows ()
        {
            // By index: drawing may show or hide windows.
            for (var i = 0; i < _windows.Count; i++)
                _windows[i].RenderIfNeeded ();
        }

        private void OnGlobal (uint name, string iface, uint version)
        {
            if (iface == WlCompositor.InterfaceName)
                _compositor = Bind<WlCompositor> (name, version, 6);
            else if (iface == WlShm.InterfaceName)
                _shm = Bind<WlShm> (name, version, 1);
            else if (iface == XdgWmBase.InterfaceName) {
                _wmBase = Bind<XdgWmBase> (name, version, 6);
                _wmBase.Ping += _wmBase.Pong;
            } else if (iface == WpViewporter.InterfaceName)
                Viewporter = Bind<WpViewporter> (name, version, 1);
            else if (iface == WpFractionalScaleManagerV1.InterfaceName)
                FractionalScaleManager = Bind<WpFractionalScaleManagerV1> (name, version, 1);
            else if (iface == ExtSessionLockManagerV1.InterfaceName)
                LockManager = Bind<ExtSessionLockManagerV1> (name, version, 1);
            else if (iface == ZwlrLayerShellV1.InterfaceName)
                LayerShell = Bind<ZwlrLayerShellV1> (name, version, 4);
            else if (iface == ZxdgDecorationManagerV1.InterfaceName)
                DecorationManager = Bind<ZxdgDecorationManagerV1> (name, version, 1);
            else if (iface == WpCursorShapeManagerV1.InterfaceName)
                CursorShapeManager = Bind<WpCursorShapeManagerV1> (name, version, 1);
            else if (iface == ZxdgExporterV2.InterfaceName)
                Exporter = Bind<ZxdgExporterV2> (name, version, 1);
            else if (iface == ZwpTextInputManagerV3.InterfaceName) {
                TextInputManager = Bind<ZwpTextInputManagerV3> (name, version, 1);
                foreach (var seat in _seats)
                    seat.AttachTextInput ();
            } else if (iface == XdgActivationV1.InterfaceName)
                Activation = Bind<XdgActivationV1> (name, version, 1);
            else if (iface == XdgWmDialogV1.InterfaceName)
                DialogManager = Bind<XdgWmDialogV1> (name, version, 1);
            else if (iface == XdgToplevelIconManagerV1.InterfaceName)
                IconManager = Bind<XdgToplevelIconManagerV1> (name, version, 1);
            else if (iface == WlSeat.InterfaceName) {
                // Version 10 moves key repeat to the compositor; stay below it and repeat here.
                var added = new Seat (this, name, Bind<WlSeat> (name, version, 9));
                _seats.Add (added);
                added.AttachDataDevice ();
                added.AttachTextInput ();
            } else if (iface == WlDataDeviceManager.InterfaceName) {
                _dataDeviceManager = Bind<WlDataDeviceManager> (name, version, 3);
                foreach (var seat in _seats)
                    seat.AttachDataDevice ();
            }
            else if (iface == WlOutput.InterfaceName) {
                var output = new Output (name, Bind<WlOutput> (name, version, 4));
                _outputs.Add (output);
                if (_outputManager is not null)
                    output.Attach (_outputManager);
                output.Proxy.Done += () => OutputsChanged?.Invoke ();
            } else if (iface == ZxdgOutputManagerV1.InterfaceName) {
                _outputManager = Bind<ZxdgOutputManagerV1> (name, version, 3);
                foreach (var output in _outputs)
                    if (output.XdgOutput is null)
                        output.Attach (_outputManager);
            }
        }

        private void OnGlobalRemove (uint name)
        {
            if (_outputs.Find (o => o.GlobalName == name) is { } output) {
                _outputs.Remove (output);
                foreach (var window in _windows)
                    window.OutputRemoved (output);
                output.XdgOutput?.Destroy ();
                if (output.Proxy.Version >= 3)
                    output.Proxy.Release ();
                OutputsChanged?.Invoke ();
            }

            if (_seats.Find (s => s.GlobalName == name) is { } seat) {
                _seats.Remove (seat);
                if (InputSeat == seat)
                    InputSeat = null;
                seat.Dispose ();
            }
        }

        private T Bind<T> (uint name, uint offered, uint wanted) where T : WaylandProxy, IWaylandProxy<T>
            => _registry.Bind<T> (name, Math.Min (offered, Math.Min (wanted, T.InterfaceVersion)));
    }
}
