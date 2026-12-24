using System.Runtime.InteropServices;

namespace Majorsilence.Wayland.Server
{
    /// <summary>An interface offered to clients through the registry.</summary>
    public sealed unsafe class WaylandGlobal
    {
        private readonly Action<WaylandClient, uint, uint> _bind;
        private bool _released;

        internal WaylandGlobal (WaylandServer server, Action<WaylandClient, uint, uint> bind)
        {
            Server = server;
            _bind = bind;
            Owner = GCHandle.Alloc (this);
            server.Track (this);
        }

        /// <summary>The compositor offering it.</summary>
        public WaylandServer Server { get; }

        internal nint Handle { get; set; }

        internal GCHandle Owner { get; }

        /// <summary>
        /// Stops offering it: clients are told it has gone and can no longer bind it. Clients that already
        /// have it keep their resources.
        /// </summary>
        public void Remove ()
        {
            if (_released)
                return;

            Server.ThrowIfDisposed ();
            LibWaylandServer.wl_global_remove (Handle);
        }

        internal void Release ()
        {
            if (_released)
                return;

            _released = true;
            Server.Untrack (this);
            if (Handle != 0 && !IsServerDisposed)
                LibWaylandServer.wl_global_destroy (Handle);
            Owner.Free ();
        }

        private bool IsServerDisposed => false;

        [UnmanagedCallersOnly]
        internal static void OnBind (nint client, nint data, uint version, uint id)
        {
            var global = (WaylandGlobal) GCHandle.FromIntPtr (data).Target!;
            // The client was created before it could bind anything.
            if (!global.Server.TryFindClient (client, out var wrapper))
                return;

            try {
                global._bind (wrapper, id, version);
            } catch (Exception ex) {
                global.Server.Failed (wrapper, ex);
            }
        }
    }
}
