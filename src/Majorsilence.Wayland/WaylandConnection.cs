using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Majorsilence.Wayland.Protocols;

namespace Majorsilence.Wayland
{
    /// <summary>
    /// A client connection, over libwayland-client. Not thread safe: one thread owns it, and every event is
    /// dispatched on that thread.
    /// </summary>
    /// <remarks>
    /// Requests are buffered and sent by <see cref="Flush"/>, which <see cref="Dispatch"/> and
    /// <see cref="Roundtrip"/> call. libwayland's own <c>WAYLAND_DEBUG</c>, <c>WAYLAND_DISPLAY</c> and
    /// <c>WAYLAND_SOCKET</c> environment variables apply.
    /// </remarks>
    public sealed unsafe class WaylandConnection : IDisposable
    {
        private readonly Dictionary<nint, WaylandProxy> _proxies = new ();
        private readonly nint _display;
        private GCHandle _self;
        private ExceptionDispatchInfo? _failure;
        private int _dispatching;
        // Between a successful PrepareRead and the ReadEvents or CancelRead that must follow it.
        private bool _reading;

        private WaylandConnection (nint display)
        {
            _display = display;
            _self = GCHandle.Alloc (this, GCHandleType.Weak);
            Request = new WaylandRequest { Connection = this };
            // The display is a proxy too, but libwayland keeps its events for itself.
            Display = WlDisplay.Create (this, display, 1);
        }

        /// <summary>The <c>wl_display</c> object, the root of every other object.</summary>
        public WlDisplay Display { get; }

        /// <summary>The <c>struct wl_display*</c>, for native libraries such as EGL and Vulkan.</summary>
        public nint Handle {
            get {
                ThrowIfDisposed ();
                return _display;
            }
        }

        /// <summary>The socket descriptor, for an event loop to <c>poll</c> alongside its other sources.</summary>
        public int FileDescriptor => LibWayland.wl_display_get_fd (Handle);

        /// <summary>True after <see cref="Dispose"/>.</summary>
        public bool IsDisposed { get; private set; }

        internal WaylandRequest Request { get; }

        /// <summary>Connects to the compositor named by the environment.</summary>
        public static WaylandConnection Connect ()
        {
            var display = LibWayland.wl_display_connect (null);
            return display != 0 ? new WaylandConnection (display) : throw LibC.Error ("Connecting to the Wayland compositor");
        }

        /// <summary>Connects to <paramref name="display"/>, a socket name or path, whatever the environment says.</summary>
        public static WaylandConnection Connect (string display)
        {
            ArgumentNullException.ThrowIfNull (display);
            var connected = LibWayland.wl_display_connect (display);
            return connected != 0 ? new WaylandConnection (connected) : throw LibC.Error ($"Connecting to the Wayland compositor {display}");
        }

        /// <summary>Connects over an already connected socket, which the connection then owns.</summary>
        public static WaylandConnection ConnectToDescriptor (int fd)
        {
            var display = LibWayland.wl_display_connect_to_fd (fd);
            return display != 0 ? new WaylandConnection (display) : throw LibC.Error ("Connecting to the Wayland compositor");
        }

        /// <summary>Sends every buffered request, waiting if the socket is full.</summary>
        public void Flush ()
        {
            ThrowIfDisposed ();
            while (LibWayland.wl_display_flush (_display) < 0) {
                var error = Marshal.GetLastPInvokeError ();
                if (error == LibC.EAGAIN) {
                    LibC.Wait (FileDescriptor, LibC.POLLOUT, -1);
                    continue;
                }

                // A compositor that rejects something sends an error event and hangs up. That event says
                // far more than "broken pipe", so read and process it if it is there.
                if (error == LibC.EPIPE) {
                    // Only one read may be prepared at a time; the caller's would be left unbalanced.
                    CancelRead ();
                    if (PrepareRead ()) {
                        if (LibC.Wait (FileDescriptor, LibC.POLLIN, 0)) {
                            _reading = false;
                            _ = LibWayland.wl_display_read_events (_display);
                        } else {
                            CancelRead ();
                        }
                    }

                    _ = Pump ();
                    Rethrow ();
                }

                throw Failure ("sending requests", error);
            }
        }

        /// <summary>Dispatches events already received, without touching the socket.</summary>
        /// <returns>True if at least one was dispatched.</returns>
        /// <remarks>An exception thrown by an event handler is rethrown from here.</remarks>
        public bool DispatchPending ()
        {
            ThrowIfDisposed ();
            var count = Pump ();
            Rethrow ();
            if (IsDisposed)
                return true;
            return count >= 0 ? count > 0 : throw Failure ("dispatching events");
        }

        /// <summary>
        /// Announces an intention to read, before waiting on <see cref="FileDescriptor"/>. False means events
        /// are already queued: dispatch them first. After true, call exactly one of <see cref="ReadEvents"/>
        /// or <see cref="CancelRead"/>.
        /// </summary>
        public bool PrepareRead ()
        {
            var prepared = LibWayland.wl_display_prepare_read (Handle) == 0;
            _reading = prepared;
            return prepared;
        }

        /// <summary>Reads what is on the socket. Follow with <see cref="DispatchPending"/>.</summary>
        public void ReadEvents ()
        {
            _reading = false;
            if (LibWayland.wl_display_read_events (Handle) < 0)
                throw Failure ("reading events");

            // A protocol error arrives as an event that libwayland consumes itself.
            if (LibWayland.wl_display_get_error (_display) != 0)
                throw Failure ("reading events");
        }

        /// <summary>Withdraws <see cref="PrepareRead"/>.</summary>
        /// <remarks>Does nothing if no read is prepared, so cleanup code need not know.</remarks>
        public void CancelRead ()
        {
            if (!_reading)
                return;

            _reading = false;
            LibWayland.wl_display_cancel_read (Handle);
        }

        /// <summary>Sends buffered requests, then dispatches events, waiting for some if none are queued.</summary>
        /// <param name="timeoutMilliseconds">How long to wait for data, or -1 to wait indefinitely.</param>
        /// <returns>False if nothing arrived before the timeout.</returns>
        public bool Dispatch (int timeoutMilliseconds = -1)
        {
            if (!DispatchPending () && PrepareRead ()) {
                var read = false;
                try {
                    Flush ();
                    if (!LibC.Wait (FileDescriptor, LibC.POLLIN, timeoutMilliseconds))
                        return false;

                    read = true;
                    ReadEvents ();
                } finally {
                    if (!read && !IsDisposed)
                        CancelRead ();
                }

                if (!IsDisposed)
                    DispatchPending ();
            }

            // Whatever the handlers asked for, such as a pong, should not wait for the next call.
            if (!IsDisposed)
                Flush ();
            return true;
        }

        /// <summary>Blocks until the compositor has processed everything requested so far.</summary>
        public void Roundtrip (int timeoutMilliseconds = 5000)
        {
            var done = false;
            Display.Sync ().Done += _ => done = true;

            var deadline = Environment.TickCount64 + timeoutMilliseconds;
            while (!done) {
                var remaining = deadline - Environment.TickCount64;
                if (remaining <= 0 || !Dispatch ((int) remaining) && !done)
                    throw new TimeoutException ("The compositor did not answer in time.");
            }
        }

        /// <inheritdoc/>
        /// <remarks>Safe from an event handler: the disconnect happens when dispatching returns.</remarks>
        public void Dispose ()
        {
            if (IsDisposed)
                return;

            IsDisposed = true;
            if (_dispatching == 0)
                Disconnect ();
        }

        // libwayland is still using the display and its proxies while it dispatches.
        private int Pump ()
        {
            _dispatching++;
            try {
                return LibWayland.wl_display_dispatch_pending (_display);
            } finally {
                if (--_dispatching == 0 && IsDisposed)
                    Disconnect ();
            }
        }

        private void Disconnect ()
        {
            foreach (var proxy in _proxies.Values)
                if (proxy != Display)
                    proxy.Abandon ();
            _proxies.Clear ();

            LibWayland.wl_display_disconnect (_display);
            _self.Free ();
        }

        internal void ThrowIfDisposed () => ObjectDisposedException.ThrowIf (IsDisposed, this);

        internal void Register (WaylandProxy proxy)
        {
            _proxies[proxy.Handle] = proxy;
            if (proxy.Handle != _display
                && LibWayland.wl_proxy_add_dispatcher (proxy.Handle, &Dispatcher, GCHandle.ToIntPtr (_self), 0) != 0)
                throw new InvalidOperationException ($"{proxy} already has a listener.");
        }

        internal void Forget (WaylandProxy proxy) => _proxies.Remove (proxy.Handle);

        internal WaylandProxy? Find (nint handle) => _proxies.GetValueOrDefault (handle);

        internal Exception Failure (string operation, int fallback = 0)
        {
            var error = LibWayland.wl_display_get_error (_display);
            if (error == LibC.EPROTO) {
                LibWayland.Interface* failed = null;
                uint id = 0;
                var code = LibWayland.wl_display_get_protocol_error (_display, &failed, &id);
                var name = failed is null ? "an unknown object" : Marshal.PtrToStringUTF8 ((nint) failed->Name);
                // libwayland logs the compositor's message itself, to standard error.
                return new WaylandProtocolException ($"Protocol error on {name}@{id}, code {code}, while {operation}.");
            }

            return LibC.Error (char.ToUpperInvariant (operation[0]) + operation.Substring (1), error != 0 ? error : fallback);
        }

        private void Rethrow ()
        {
            var failure = _failure;
            _failure = null;
            failure?.Throw ();
        }

        // Called by libwayland for every event. Exceptions must not cross back into C, so the first one is
        // kept and rethrown when the dispatch returns.
        [UnmanagedCallersOnly]
        private static int Dispatcher (nint implementation, nint target, uint opcode, nint message, LibWayland.Argument* arguments)
        {
            if (GCHandle.FromIntPtr (implementation).Target is not WaylandConnection { IsDisposed: false } connection)
                return 0;

            try {
                connection.Find (target)?.Dispatch (opcode, new WaylandEvent (connection, arguments));
            } catch (Exception ex) {
                connection._failure ??= ExceptionDispatchInfo.Capture (ex);
            }

            return 0;
        }
    }
}
