using System.Runtime.InteropServices;
using Majorsilence.Wayland;

namespace Majorsilence.Wayland.Server
{
    /// <summary>
    /// A Wayland compositor's end of the protocol, over libwayland-server: listening sockets, clients,
    /// globals and the resources clients create. Not thread safe: one thread owns it, and every request
    /// is handled on that thread, from <see cref="Dispatch"/>.
    /// </summary>
    /// <remarks>
    /// A client cannot take the compositor down. A protocol violation ends that client's connection, as does an
    /// exception thrown by one of its request handlers (reported by <see cref="HandlerFailed"/>).
    /// </remarks>
    public sealed unsafe class WaylandServer : IDisposable
    {
        private readonly Dictionary<nint, WaylandResource> _resources = new ();
        private readonly Dictionary<nint, WaylandClient> _clients = new ();
        private readonly List<WaylandClient> _evicted = new ();
        private readonly List<ExceptionInfo> _failures = new ();
        private readonly nint _display;
        private readonly nint _loop;
        private readonly LibWaylandServer.Listener* _created;
        private GCHandle _self;
        private int _dispatching;
        private bool _disposing;
        private bool _disposed;
        private bool _sharedMemory;

        private readonly record struct ExceptionInfo (WaylandClient? Client, Exception Exception);

        private WaylandServer (nint display)
        {
            _display = display;
            _loop = LibWaylandServer.wl_display_get_event_loop (display);
            _self = GCHandle.Alloc (this);
            Post = new WaylandPost ();
            _created = NewListener (&OnClientCreated, this);
            LibWaylandServer.wl_display_add_client_created_listener (display, _created);
        }

        /// <summary>Raised when a client connects, through a socket or <see cref="CreateClient"/>.</summary>
        public event Action<WaylandClient>? ClientConnected;

        /// <summary>
        /// Raised when a request handler throws. The client is disconnected. With no subscriber, the exception
        /// is rethrown from <see cref="Dispatch"/> instead.
        /// </summary>
        public event Action<WaylandClient?, Exception>? HandlerFailed;

        /// <summary>The <c>struct wl_display*</c>, for native libraries such as EGL.</summary>
        public nint Handle => _display;

        /// <summary>The clients now connected.</summary>
        public IReadOnlyCollection<WaylandClient> Clients => _clients.Values;

        /// <summary>
        /// A descriptor that becomes readable when <see cref="Dispatch"/> has something to do, for an event
        /// loop that waits on several things at once.
        /// </summary>
        public int FileDescriptor => LibWaylandServer.wl_event_loop_get_fd (_loop);

        internal WaylandPost Post { get; }

        /// <summary>The last serial handed out.</summary>
        public uint Serial {
            get {
                ThrowIfDisposed ();
                return LibWaylandServer.wl_display_get_serial (_display);
            }
        }

        /// <summary>
        /// A new serial, for an event that a client may later refer to, such as a button press or a configure.
        /// </summary>
        public uint NextSerial ()
        {
            ThrowIfDisposed ();
            return LibWaylandServer.wl_display_next_serial (_display);
        }

        /// <summary>
        /// Offers <c>wl_shm</c> with the <c>argb8888</c> and <c>xrgb8888</c> formats. libwayland handles the pools
        /// and buffers; read what a client put in one with <see cref="Protocols.WlBuffer.TryAccessSharedMemory"/>.
        /// </summary>
        public void InitializeSharedMemory ()
        {
            ThrowIfDisposed ();
            if (_sharedMemory)
                return;

            if (LibWaylandServer.wl_display_init_shm (_display) != 0)
                throw new InvalidOperationException ("libwayland could not offer wl_shm.");
            _sharedMemory = true;
        }

        /// <summary>
        /// Calls <paramref name="ready"/> from <see cref="Dispatch"/> while <paramref name="fd"/> is ready. The
        /// descriptor stays the caller's, to close once the source is disposed.
        /// </summary>
        public WaylandDescriptorSource WatchDescriptor (int fd, WaylandDescriptorEvents events, Action<WaylandDescriptorEvents> ready)
        {
            ArgumentNullException.ThrowIfNull (ready);
            ThrowIfDisposed ();
            var source = new WaylandDescriptorSource (this, ready);
            source.Attach (LibWaylandServer.wl_event_loop_add_fd (
                _loop, fd, (uint) events, &WaylandDescriptorSource.OnReady, source.Data));
            return source;
        }

        /// <summary>A timer, not yet started, that calls <paramref name="elapsed"/> from <see cref="Dispatch"/>.</summary>
        public WaylandTimer CreateTimer (Action elapsed)
        {
            ArgumentNullException.ThrowIfNull (elapsed);
            ThrowIfDisposed ();
            var timer = new WaylandTimer (this, elapsed);
            timer.Attach (LibWaylandServer.wl_event_loop_add_timer (_loop, &WaylandTimer.OnElapsed, timer.Data));
            return timer;
        }

        /// <summary>Creates a compositor that is not yet listening anywhere.</summary>
        public static WaylandServer Create ()
        {
            var display = LibWaylandServer.wl_display_create ();
            return display != 0 ? new WaylandServer (display) : throw new InvalidOperationException ("libwayland could not create a display.");
        }

        /// <summary>
        /// Listens on <c>$XDG_RUNTIME_DIR/<paramref name="name"/></c> (or the absolute path given).
        /// </summary>
        public void AddSocket (string name)
        {
            ArgumentException.ThrowIfNullOrEmpty (name);
            ThrowIfDisposed ();
            if (LibWaylandServer.wl_display_add_socket (_display, name) != 0)
                throw new IOException ($"Could not listen on the Wayland socket '{name}'. Is $XDG_RUNTIME_DIR set, and the name free?");
        }

        /// <summary>Listens on the first free <c>wayland-N</c> and returns that name, for <c>WAYLAND_DISPLAY</c>.</summary>
        public string AddSocketAuto ()
        {
            ThrowIfDisposed ();
            var name = LibWaylandServer.wl_display_add_socket_auto (_display);
            return name != 0 ? Marshal.PtrToStringUTF8 (name)! : throw new IOException ("Could not listen on a Wayland socket. Is $XDG_RUNTIME_DIR set?");
        }

        /// <summary>Serves a client over a socket it is already connected on, which the server then owns.</summary>
        public WaylandClient CreateClient (int fd)
        {
            ThrowIfDisposed ();
            var handle = LibWaylandServer.wl_client_create (_display, fd);
            if (handle == 0)
                throw LibC.Error ("Creating a client");
            return _clients[handle];
        }

        /// <summary>
        /// Offers an interface to clients, which find it in the registry. <paramref name="bound"/> is called with
        /// the resource each time a client binds it.
        /// </summary>
        /// <param name="version">The highest version offered; capped at what the bindings were generated from.</param>
        /// <param name="bound">Called with the resource each time a client binds the interface.</param>
        public WaylandGlobal CreateGlobal<T> (uint version, Action<T> bound) where T : WaylandResource, IWaylandResource<T>
        {
            ArgumentNullException.ThrowIfNull (bound);
            ThrowIfDisposed ();
            version = Math.Min (version, T.InterfaceVersion);
            var global = new WaylandGlobal (this, (client, id, bindVersion) => bound (CreateResource<T> (client, id, bindVersion)));
            global.Handle = LibWaylandServer.wl_global_create (
                _display, T.Descriptor.Pointer, (int) version, GCHandle.ToIntPtr (global.Owner), &WaylandGlobal.OnBind);
            if (global.Handle == 0) {
                global.Release ();
                throw new InvalidOperationException ($"libwayland could not create the {T.InterfaceName} global.");
            }

            return global;
        }

        /// <summary>
        /// Creates an object for a client, with an id the compositor chooses. For events that make one, such as
        /// <c>wl_data_device.data_offer</c>.
        /// </summary>
        public T CreateResource<T> (WaylandClient client, uint version) where T : WaylandResource, IWaylandResource<T>
            => CreateResource<T> (client, 0, version);

        /// <summary>Creates the object a client asked for with a request, under the id it chose.</summary>
        public T CreateResource<T> (WaylandClient client, uint id, uint version) where T : WaylandResource, IWaylandResource<T>
        {
            ArgumentNullException.ThrowIfNull (client);
            ThrowIfDisposed ();
            if (client.IsDisconnected)
                throw new InvalidOperationException ("The client has gone.");

            var handle = LibWaylandServer.wl_resource_create (client.Handle, T.Descriptor.Pointer, (int) version, id);
            if (handle == 0) {
                client.PostNoMemory ();
                throw new InvalidOperationException ($"Could not create a {T.InterfaceName}.");
            }

            var resource = T.Create (this, client, handle, version);
            _resources[handle] = resource;
            LibWaylandServer.wl_resource_set_dispatcher (handle, &Dispatcher, GCHandle.ToIntPtr (_self), GCHandle.ToIntPtr (_self), &ResourceDestroyed);
            return resource;
        }

        /// <summary>
        /// Handles what clients have sent, waiting up to <paramref name="timeoutMilliseconds"/> for something
        /// to arrive (-1 for as long as it takes, 0 for not at all), and sends what the handlers produced.
        /// </summary>
        public void Dispatch (int timeoutMilliseconds = -1)
        {
            ThrowIfDisposed ();
            // What was queued outside a handler must not wait for a client to send something first.
            Flush ();
            _dispatching++;
            try {
                if (LibWaylandServer.wl_event_loop_dispatch (_loop, timeoutMilliseconds) < 0)
                    throw LibC.Error ("Dispatching client requests");
            } finally {
                _dispatching--;
            }

            Cleanup ();
            Flush ();
        }

        /// <summary>
        /// Sends what has been queued for clients. A client found to have gone is disconnected. While requests
        /// are being handled, or a client is being taken apart, this does nothing: what was queued goes out
        /// afterwards.
        /// </summary>
        public void Flush ()
        {
            ThrowIfDisposed ();
            // libwayland may destroy clients as it flushes, and must not be asked to while it is using one.
            if (_dispatching > 0 || _disposing)
                return;

            _dispatching++;
            try {
                LibWaylandServer.wl_display_flush_clients (_display);
            } finally {
                _dispatching--;
            }

            Cleanup ();
        }

        /// <summary>Disconnects every client and stops listening.</summary>
        public void Dispose ()
        {
            if (_disposed || _disposing)
                return;

            _disposing = true;
            // First, while the handlers that hear of it can still use the server. libwayland does not do this itself.
            LibWaylandServer.wl_display_destroy_clients (_display);
            _disposed = true;
            foreach (var source in _sources.ToArray ())
                source.Dispose ();
            foreach (var global in _globals.ToArray ())
                global.Release ();
            LibWaylandServer.wl_display_destroy (_display);
            FreeListener (_created);
            _self.Free ();
        }

        private readonly List<WaylandGlobal> _globals = new ();
        private readonly List<WaylandEventSource> _sources = new ();

        internal void Track (WaylandEventSource source) => _sources.Add (source);

        internal void Untrack (WaylandEventSource source) => _sources.Remove (source);

        internal void Track (WaylandGlobal global) => _globals.Add (global);

        internal void Untrack (WaylandGlobal global) => _globals.Remove (global);

        internal bool TryFindClient (nint handle, out WaylandClient client) => _clients.TryGetValue (handle, out client!);

        internal WaylandResource? Find (nint handle) => _resources.GetValueOrDefault (handle);

        // An object named by a request. All were created here, except the buffers libwayland makes for wl_shm,
        // which are wrapped the first time one is named.
        internal T? FindArgument<T> (nint handle) where T : WaylandResource
        {
            if (Find (handle) is { } resource)
                return resource as T;
            if (handle == 0 || typeof (T) != typeof (Protocols.WlBuffer) || !TryFindClient (LibWaylandServer.wl_resource_get_client (handle), out var client))
                return null;

            var buffer = Protocols.WlBuffer.Create (this, client, handle, (uint) LibWaylandServer.wl_resource_get_version (handle));
            _resources[handle] = buffer;
            LibWaylandServer.wl_resource_add_destroy_listener (handle, NewListener (&OnBufferDestroyed, buffer));
            return (T) (WaylandResource) buffer;
        }

        internal void ThrowIfDisposed () => ObjectDisposedException.ThrowIf (_disposed, this);

        internal void Evict (WaylandClient client)
        {
            if (_dispatching > 0)
                _evicted.Add (client);   // libwayland is still using it
            else
                Destroy (client);
        }

        // What hears of it must not get libwayland to go through the clients meanwhile.
        private void Destroy (WaylandClient client)
        {
            _dispatching++;
            try {
                client.DestroyNow ();
            } finally {
                _dispatching--;
            }
        }

        internal void Failed (WaylandClient? client, Exception exception)
        {
            _failures.Add (new ExceptionInfo (client, exception));
            if (client is not null)
                Evict (client);
        }

        internal void Forget (WaylandClient client, LibWaylandServer.Listener* listener)
        {
            _clients.Remove (client.Handle);
            FreeListener (listener);
        }

        internal LibWaylandServer.Listener* NewListener (delegate* unmanaged<LibWaylandServer.Listener*, nint, void> notify, object owner)
        {
            var listener = (LibWaylandServer.Listener*) NativeMemory.AllocZeroed ((nuint) sizeof (LibWaylandServer.Listener));
            listener->Notify = notify;
            listener->Owner = GCHandle.ToIntPtr (GCHandle.Alloc (owner));
            return listener;
        }

        private static void FreeListener (LibWaylandServer.Listener* listener)
        {
            // Out of the signal's list first, unless libwayland already took it out.
            if (listener->Next != 0)
                LibWaylandServer.wl_list_remove ((nint) listener);
            GCHandle.FromIntPtr (listener->Owner).Free ();
            NativeMemory.Free (listener);
        }

        private void Cleanup ()
        {
            while (_evicted.Count > 0) {
                var client = _evicted[^1];
                _evicted.RemoveAt (_evicted.Count - 1);
                Destroy (client);
            }

            if (_failures.Count == 0)
                return;

            var failures = _failures.ToArray ();
            _failures.Clear ();
            if (HandlerFailed is { } handler) {
                foreach (var failure in failures)
                    handler (failure.Client, failure.Exception);
            } else {
                // Nobody is watching for them, so they must not vanish.
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture (failures[0].Exception).Throw ();
            }
        }

        [UnmanagedCallersOnly]
        private static void OnClientCreated (LibWaylandServer.Listener* listener, nint client)
        {
            var server = (WaylandServer) GCHandle.FromIntPtr (listener->Owner).Target!;
            var wrapper = new WaylandClient (server, client);
            server._clients[client] = wrapper;
            try {
                server.ClientConnected?.Invoke (wrapper);
            } catch (Exception ex) {
                server.Failed (wrapper, ex);
            }
        }

        [UnmanagedCallersOnly]
        private static void OnBufferDestroyed (LibWaylandServer.Listener* listener, nint handle)
        {
            var buffer = (WaylandResource) GCHandle.FromIntPtr (listener->Owner).Target!;
            FreeListener (listener);
            buffer.Server._resources.Remove (handle);
            try {
                buffer.MarkDestroyed ();
            } catch (Exception ex) {
                buffer.Server.Failed (buffer.Client.IsDisconnected ? null : buffer.Client, ex);
            }
        }

        // Called by libwayland for every request.
        [UnmanagedCallersOnly]
        private static int Dispatcher (nint implementation, nint target, uint opcode, nint message, LibWayland.Argument* arguments)
        {
            var server = (WaylandServer) GCHandle.FromIntPtr (implementation).Target!;
            if (server.Find (target) is not { } resource)
                return 0;

            try {
                resource.Dispatch (opcode, new WaylandArguments (server, arguments));
            } catch (Exception ex) {
                // A client must not be able to take the compositor down, and an exception must not cross into C.
                server.Failed (resource.Client, ex);
            }

            return 0;
        }

        [UnmanagedCallersOnly]
        private static void ResourceDestroyed (nint handle)
        {
            var server = (WaylandServer) GCHandle.FromIntPtr (LibWaylandServer.wl_resource_get_user_data (handle)).Target!;
            if (!server._resources.Remove (handle, out var resource))
                return;

            try {
                resource.MarkDestroyed ();
            } catch (Exception ex) {
                server.Failed (resource.Client.IsDisconnected ? null : resource.Client, ex);
            }
        }
    }
}
