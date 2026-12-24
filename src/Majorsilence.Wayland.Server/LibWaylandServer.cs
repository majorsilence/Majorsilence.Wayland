using System.Runtime.InteropServices;
using Majorsilence.Wayland;

namespace Majorsilence.Wayland.Server
{
    // libwayland-server: the listening socket, clients, globals and resources. As on the client side, the
    // variadic entry points are avoided where there is a way to.
    internal static unsafe partial class LibWaylandServer
    {
        private const string Library = "libwayland-server.so.0";

        // struct wl_listener: a list link, then the function called when the signal fires. The extra word at
        // the end is ours, for finding the managed object.
        [StructLayout (LayoutKind.Sequential)]
        public struct Listener
        {
            public nint Previous;
            public nint Next;
            public delegate* unmanaged<Listener*, nint, void> Notify;
            public nint Owner;
        }

        [LibraryImport (Library)]
        public static partial nint wl_display_create ();

        [LibraryImport (Library)]
        public static partial void wl_display_destroy (nint display);

        [LibraryImport (Library)]
        public static partial nint wl_display_get_event_loop (nint display);

        [LibraryImport (Library, StringMarshalling = StringMarshalling.Utf8)]
        public static partial int wl_display_add_socket (nint display, string name);

        [LibraryImport (Library)]
        public static partial nint wl_display_add_socket_auto (nint display);

        [LibraryImport (Library)]
        public static partial void wl_display_flush_clients (nint display);

        [LibraryImport (Library)]
        public static partial void wl_display_destroy_clients (nint display);

        [LibraryImport (Library)]
        public static partial void wl_display_add_client_created_listener (nint display, Listener* listener);

        [LibraryImport (Library)]
        public static partial int wl_event_loop_dispatch (nint loop, int timeoutMilliseconds);

        [LibraryImport (Library)]
        public static partial int wl_event_loop_get_fd (nint loop);

        [LibraryImport (Library)]
        public static partial nint wl_client_create (nint display, int fd);

        [LibraryImport (Library)]
        public static partial void wl_client_destroy (nint client);

        [LibraryImport (Library)]
        public static partial void wl_client_flush (nint client);

        [LibraryImport (Library)]
        public static partial void wl_client_get_credentials (nint client, int* processId, uint* userId, uint* groupId);

        [LibraryImport (Library)]
        public static partial void wl_client_add_destroy_listener (nint client, Listener* listener);

        [LibraryImport (Library)]
        public static partial void wl_client_post_no_memory (nint client);

        [LibraryImport (Library)]
        public static partial void wl_list_remove (nint link);

        [LibraryImport (Library)]
        public static partial nint wl_global_create (
            nint display, LibWayland.Interface* iface, int version, nint data, delegate* unmanaged<nint, nint, uint, uint, void> bind);

        [LibraryImport (Library)]
        public static partial void wl_global_remove (nint global);

        [LibraryImport (Library)]
        public static partial void wl_global_destroy (nint global);

        [LibraryImport (Library)]
        public static partial nint wl_resource_create (nint client, LibWayland.Interface* iface, int version, uint id);

        [LibraryImport (Library)]
        public static partial void wl_resource_set_dispatcher (
            nint resource, delegate* unmanaged<nint, nint, uint, nint, LibWayland.Argument*, int> dispatcher,
            nint implementation, nint data, delegate* unmanaged<nint, void> destroy);

        [LibraryImport (Library)]
        public static partial void wl_resource_destroy (nint resource);

        [LibraryImport (Library)]
        public static partial uint wl_resource_get_id (nint resource);

        [LibraryImport (Library)]
        public static partial nint wl_resource_get_user_data (nint resource);

        [LibraryImport (Library)]
        public static partial void wl_resource_post_event_array (nint resource, uint opcode, LibWayland.Argument* arguments);

        // wl_resource_post_error (resource, code, format, ...). Called with one string argument and a
        // "%s" format, so that nothing the client chose is ever read as a format.
        [LibraryImport (Library, EntryPoint = "wl_resource_post_error")]
        public static partial void wl_resource_post_error (nint resource, uint code, byte* format, byte* message);
    }
}
