namespace Majorsilence.Wayland.Server
{
    /// <summary>A program connected to the compositor.</summary>
    public sealed unsafe class WaylandClient
    {
        private readonly LibWaylandServer.Listener* _listener;

        internal WaylandClient (WaylandServer server, nint handle)
        {
            Server = server;
            Handle = handle;

            int processId;
            uint userId, groupId;
            LibWaylandServer.wl_client_get_credentials (handle, &processId, &userId, &groupId);
            (ProcessId, UserId, GroupId) = (processId, userId, groupId);

            _listener = server.NewListener (&OnDestroyed, this);
            LibWaylandServer.wl_client_add_destroy_listener (handle, _listener);
        }

        /// <summary>The compositor this client is connected to.</summary>
        public WaylandServer Server { get; }

        /// <summary>The <c>struct wl_client*</c>.</summary>
        public nint Handle { get; }

        /// <summary>The client's process, as the kernel reports it for the socket. 0 for a client made from a descriptor on a socket pair.</summary>
        public int ProcessId { get; }

        /// <summary>The client's user.</summary>
        public uint UserId { get; }

        /// <summary>The client's group.</summary>
        public uint GroupId { get; }

        /// <summary>True once the client has gone, or been sent away.</summary>
        public bool IsDisconnected { get; private set; }

        /// <summary>Anything the compositor wants to keep with the client.</summary>
        public object? Tag { get; set; }

        /// <summary>Raised when the connection ends, while the client's resources still exist.</summary>
        public event Action? Disconnected;

        /// <summary>Ends the connection. Safe from a request handler: it happens once dispatching returns.</summary>
        public void Disconnect ()
        {
            if (!IsDisconnected)
                Server.Evict (this);
        }

        /// <summary>Tells the client the compositor is out of memory, which ends the connection.</summary>
        public void PostNoMemory ()
        {
            if (!IsDisconnected)
                LibWaylandServer.wl_client_post_no_memory (Handle);
        }

        /// <inheritdoc/>
        public override string ToString () => $"client {ProcessId}";

        internal void DestroyNow ()
        {
            if (!IsDisconnected)
                LibWaylandServer.wl_client_destroy (Handle);
        }

        [System.Runtime.InteropServices.UnmanagedCallersOnly]
        private static void OnDestroyed (LibWaylandServer.Listener* listener, nint _)
        {
            var client = (WaylandClient) System.Runtime.InteropServices.GCHandle.FromIntPtr (listener->Owner).Target!;
            client.IsDisconnected = true;
            client.Server.Forget (client, listener);
            try {
                client.Disconnected?.Invoke ();
            } catch (Exception ex) {
                client.Server.Failed (client, ex);
            }
        }
    }
}
