using System.Runtime.InteropServices;
using System.Text;
using Majorsilence.Wayland;

namespace Majorsilence.Wayland.Server
{
    /// <summary>
    /// The compositor's end of one protocol object a client created. The classes deriving from this are
    /// generated from protocol XML: the client's requests are C# events on them and the interface's events
    /// are methods.
    /// </summary>
    public abstract class WaylandResource
    {
        /// <summary>Wraps a <c>wl_resource</c> and starts receiving its requests.</summary>
        protected WaylandResource (WaylandServer server, WaylandClient client, nint handle, uint version)
        {
            Server = server;
            Client = client;
            Handle = handle;
            Version = version;
            Id = LibWaylandServer.wl_resource_get_id (handle);
        }

        /// <summary>The compositor this resource is part of.</summary>
        public WaylandServer Server { get; }

        /// <summary>The client that owns it.</summary>
        public WaylandClient Client { get; }

        /// <summary>The underlying <c>struct wl_resource*</c>.</summary>
        public nint Handle { get; }

        /// <summary>The object's id on the wire.</summary>
        public uint Id { get; }

        /// <summary>The version the client bound or created it with.</summary>
        public uint Version { get; }

        /// <summary>True once the resource has gone: destroyed by the client, by us, or with the connection.</summary>
        public bool IsDestroyed { get; private set; }

        /// <summary>The protocol name of the interface, such as <c>wl_surface</c>.</summary>
        public abstract string ProtocolName { get; }

        /// <summary>Anything the compositor wants to keep with the resource.</summary>
        public object? Tag { get; set; }

        /// <summary>Raised once, as the resource goes. It cannot be used then.</summary>
        public event Action? Destroyed;

        /// <inheritdoc/>
        public override string ToString () => $"{ProtocolName}@{Id}";

        /// <summary>Destroys the resource. The client is not told, except by errors on what it sends to it later.</summary>
        public void Destroy ()
        {
            if (!IsDestroyed)
                LibWaylandServer.wl_resource_destroy (Handle);
        }

        /// <summary>
        /// Tells the client it broke the protocol, which ends its connection. <paramref name="code"/> is a value
        /// of the interface's <c>error</c> enum.
        /// </summary>
        public unsafe void PostError (uint code, string message)
        {
            ArgumentNullException.ThrowIfNull (message);
            if (IsDestroyed)
                return;

            var text = Encoding.UTF8.GetBytes (message.Replace ('\0', ' ') + '\0');
            fixed (byte* format = "%s\0"u8)
            fixed (byte* argument = text)
                LibWaylandServer.wl_resource_post_error (Handle, code, format, argument);
        }

        /// <summary>Decodes one request and raises it.</summary>
        protected abstract void DispatchRequest (uint opcode, in WaylandArguments message);

        /// <summary>
        /// Starts an event. False if it should not be sent: the resource is gone, or the client bound a version
        /// that predates the event.
        /// </summary>
        protected bool TryBeginEvent (uint opcode, uint since, out WaylandPost post)
        {
            post = Server.Post;
            if (IsDestroyed || Version < since)
                return false;

            post.Begin (this, opcode);
            return true;
        }

        /// <summary>Sends an event started with <see cref="TryBeginEvent"/>.</summary>
        protected void SendEvent (WaylandPost post) => post.Send ();

        /// <summary>Sends an event that ends the object, and then destroys it.</summary>
        protected void SendDestructorEvent (WaylandPost post)
        {
            post.Send ();
            Destroy ();
        }

        /// <summary>Closes a descriptor that nothing is going to use.</summary>
        protected static void CloseDescriptor (int descriptor) => _ = LibC.Close (descriptor);

        internal void Dispatch (uint opcode, in WaylandArguments message) => DispatchRequest (opcode, message);

        internal void MarkDestroyed ()
        {
            if (IsDestroyed)
                return;

            IsDestroyed = true;
            Destroyed?.Invoke ();
        }
    }
}
