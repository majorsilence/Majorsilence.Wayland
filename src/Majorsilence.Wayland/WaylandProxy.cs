namespace Majorsilence.Wayland
{
    /// <summary>
    /// The client's handle to one protocol object. The classes deriving from this are generated from
    /// protocol XML; the protected members are what that generated code is built on.
    /// </summary>
    public abstract class WaylandProxy
    {
        /// <summary>Registers an object with its connection.</summary>
        protected WaylandProxy (WaylandConnection connection, uint id, uint version)
        {
            ArgumentNullException.ThrowIfNull (connection);
            Connection = connection;
            Id = id;
            Version = version;
            connection.Register (this);
        }

        /// <summary>The connection the object belongs to.</summary>
        public WaylandConnection Connection { get; }

        /// <summary>The object's id on the wire.</summary>
        public uint Id { get; }

        /// <summary>The protocol version this object was created with.</summary>
        public uint Version { get; }

        /// <summary>
        /// True once the object has been destroyed. Requests on it throw, and events still in flight for it
        /// are discarded.
        /// </summary>
        public bool IsDestroyed { get; private set; }

        /// <summary>The protocol name of the interface, such as <c>wl_surface</c>.</summary>
        public abstract string ProtocolName { get; }

        /// <inheritdoc/>
        public override string ToString () => $"{ProtocolName}@{Id}";

        /// <summary>Decodes one event and raises it.</summary>
        protected abstract void DispatchEvent (ushort opcode, ref WaylandMessageReader reader);

        /// <summary>The protocol name of a request or event, for tracing.</summary>
        protected abstract string GetMessageName (bool isEvent, ushort opcode);

        /// <summary>Starts a request, checking that the object is alive and new enough for it.</summary>
        protected WaylandMessageWriter BeginRequest (ushort opcode, uint since)
        {
            ObjectDisposedException.ThrowIf (IsDestroyed, this);
            if (Version < since)
                throw new InvalidOperationException (
                    $"{ProtocolName}.{GetMessageName (false, opcode)} needs version {since}; this object has version {Version}.");

            return Connection.Writer.Begin (Id, opcode);
        }

        /// <summary>Queues the request started with <see cref="BeginRequest"/>.</summary>
        protected void SendRequest ()
        {
            if (Connection.Tracing)
                Connection.Trace ($"-> {this}.{GetMessageName (false, Connection.Writer.Opcode)}");
            Connection.Send ();
        }

        /// <summary>
        /// The id the next new object will get. It is taken when an object is constructed with it, so a
        /// request that fails to encode does not leave a gap, which the compositor would reject.
        /// </summary>
        protected uint NextId () => Connection.NextId ();

        /// <summary>The id to put on the wire for an <c>object</c> argument.</summary>
        protected uint IdOf (WaylandProxy? argument)
        {
            if (argument is null)
                return 0;
            if (argument.Connection != Connection)
                throw new ArgumentException ($"{argument} belongs to another connection.");
            ObjectDisposedException.ThrowIf (argument.IsDestroyed, argument);
            return argument.Id;
        }

        /// <summary>Resolves an <c>object</c> argument of an event; null if unknown or already destroyed.</summary>
        protected T? Lookup<T> (uint id) where T : WaylandProxy => Connection.Find (id) as T;

        /// <summary>Takes the descriptor belonging to an <c>fd</c> argument. The caller owns it.</summary>
        protected int TakeDescriptor () => Connection.TakeDescriptor ();

        /// <summary>Closes a descriptor that nothing is going to use.</summary>
        protected static void CloseDescriptor (int descriptor) => WaylandConnection.CloseDescriptor (descriptor);

        /// <summary>Marks the object as destroyed, after a destructor request or event.</summary>
        protected void MarkDestroyed () => IsDestroyed = true;

        internal void Dispatch (ushort opcode, ref WaylandMessageReader reader)
        {
            if (Connection.Tracing)
                Connection.Trace ($"<- {this}.{GetMessageName (true, opcode)}{(IsDestroyed ? " (destroyed)" : "")}");
            DispatchEvent (opcode, ref reader);
        }

        // For objects the compositor creates through an event on an object we have already destroyed.
        internal void Abandon () => IsDestroyed = true;

        /// <summary>Discards an object the compositor created on behalf of one that is already destroyed.</summary>
        protected static void Discard (WaylandProxy proxy)
        {
            ArgumentNullException.ThrowIfNull (proxy);
            proxy.Abandon ();
        }
    }
}
