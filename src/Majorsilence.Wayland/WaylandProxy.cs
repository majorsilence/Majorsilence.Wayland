namespace Majorsilence.Wayland
{
    /// <summary>
    /// The client's handle to one protocol object. The classes deriving from this are generated from
    /// protocol XML; the protected members are what that generated code is built on.
    /// </summary>
    public abstract class WaylandProxy
    {
        /// <summary>Wraps a <c>wl_proxy</c> and starts receiving its events.</summary>
        protected WaylandProxy (WaylandConnection connection, nint handle, uint version)
        {
            ArgumentNullException.ThrowIfNull (connection);
            if (handle == 0)
                throw new ArgumentNullException (nameof (handle));

            Connection = connection;
            Handle = handle;
            Version = version;
            Id = LibWayland.wl_proxy_get_id (handle);
            connection.Register (this);
        }

        /// <summary>The connection the object belongs to.</summary>
        public WaylandConnection Connection { get; }

        /// <summary>The underlying <c>wl_proxy</c>, for native libraries such as EGL. Do not destroy it.</summary>
        public nint Handle { get; }

        /// <summary>The object's id on the wire.</summary>
        public uint Id { get; }

        /// <summary>The protocol version this object was created with.</summary>
        public uint Version { get; }

        /// <summary>True once the object has been destroyed. Requests on it throw and it receives no events.</summary>
        public bool IsDestroyed { get; private set; }

        /// <summary>The protocol name of the interface, such as <c>wl_surface</c>.</summary>
        public abstract string ProtocolName { get; }

        /// <inheritdoc/>
        public override string ToString () => $"{ProtocolName}@{Id}";

        /// <summary>Decodes one event and raises it.</summary>
        protected abstract void DispatchEvent (uint opcode, in WaylandEvent message);

        /// <summary>Starts a request, checking that the object is alive and new enough for it.</summary>
        protected WaylandRequest BeginRequest (uint opcode, uint since)
        {
            Connection.ThrowIfDisposed ();
            ObjectDisposedException.ThrowIf (IsDestroyed, this);
            if (Version < since)
                throw new InvalidOperationException (
                    $"{ProtocolName} request {opcode} needs version {since}; this object has version {Version}.");

            var request = Connection.Request;
            request.Begin (this, opcode);
            return request;
        }

        /// <summary>Queues a request that creates nothing.</summary>
        protected void SendRequest (WaylandRequest request)
        {
            ArgumentNullException.ThrowIfNull (request);
            request.Marshal (null, Version, 0);
        }

        /// <summary>Queues a request that destroys this object. libwayland closes anything still in flight for it.</summary>
        protected void SendDestructor (WaylandRequest request)
        {
            ArgumentNullException.ThrowIfNull (request);
            Connection.Forget (this);
            request.Marshal (null, Version, LibWayland.MarshalFlagDestroy);
            IsDestroyed = true;
        }

        /// <summary>Queues a request that creates an object, and returns its <c>wl_proxy</c>.</summary>
        protected nint SendConstructor (WaylandRequest request, WaylandInterface created, uint version)
        {
            ArgumentNullException.ThrowIfNull (request);
            ArgumentNullException.ThrowIfNull (created);
            var handle = request.Marshal (created, version, 0);
            return handle != 0 ? handle : throw Connection.Failure ("creating an object");
        }

        /// <summary>True when a destructor request can be skipped: already destroyed, or disconnected.</summary>
        protected bool IsGone => IsDestroyed || Connection.IsDisposed;

        /// <summary>Releases the object after a destructor event.</summary>
        protected void DestroyAfterEvent ()
        {
            if (IsDestroyed || Connection.IsDisposed)
                return;

            Connection.Forget (this);
            LibWayland.wl_proxy_destroy (Handle);
            IsDestroyed = true;
        }

        /// <summary>Closes a descriptor that nothing is going to use.</summary>
        protected static void CloseDescriptor (int descriptor) => _ = LibC.Close (descriptor);

        internal void Dispatch (uint opcode, in WaylandEvent message) => DispatchEvent (opcode, message);

        // The connection is going away.
        internal void Abandon ()
        {
            if (IsDestroyed)
                return;

            LibWayland.wl_proxy_destroy (Handle);
            IsDestroyed = true;
        }
    }
}
