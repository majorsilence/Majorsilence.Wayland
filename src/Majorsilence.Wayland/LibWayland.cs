using System.Runtime.InteropServices;

namespace Majorsilence.Wayland
{
    // libwayland-client: the connection, wire format, descriptor passing and object ids. The variadic
    // entry points are avoided in favour of the array forms, which are safe to call from .NET.
    internal static unsafe partial class LibWayland
    {
        private const string Library = "libwayland-client.so.0";

        public const uint MarshalFlagDestroy = 1;

        [StructLayout (LayoutKind.Sequential)]
        public struct Interface
        {
            public byte* Name;
            public int Version;
            public int MethodCount;
            public Message* Methods;
            public int EventCount;
            public Message* Events;
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct Message
        {
            public byte* Name;
            public byte* Signature;
            public Interface** Types;
        }

        // union wl_argument
        [StructLayout (LayoutKind.Explicit, Size = 8)]
        public struct Argument
        {
            [FieldOffset (0)] public int Int;
            [FieldOffset (0)] public uint UInt;
            [FieldOffset (0)] public nint Pointer;
        }

        // struct wl_array
        [StructLayout (LayoutKind.Sequential)]
        public struct Array
        {
            public nuint Size;
            public nuint Allocated;
            public void* Data;
        }

        [LibraryImport (Library, SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        public static partial nint wl_display_connect (string? name);

        [LibraryImport (Library, SetLastError = true)]
        public static partial nint wl_display_connect_to_fd (int fd);

        [LibraryImport (Library)]
        public static partial void wl_display_disconnect (nint display);

        [LibraryImport (Library)]
        public static partial int wl_display_get_fd (nint display);

        [LibraryImport (Library, SetLastError = true)]
        public static partial int wl_display_dispatch_pending (nint display);

        [LibraryImport (Library, SetLastError = true)]
        public static partial int wl_display_flush (nint display);

        [LibraryImport (Library)]
        public static partial int wl_display_prepare_read (nint display);

        [LibraryImport (Library, SetLastError = true)]
        public static partial int wl_display_read_events (nint display);

        [LibraryImport (Library)]
        public static partial void wl_display_cancel_read (nint display);

        [LibraryImport (Library)]
        public static partial int wl_display_get_error (nint display);

        [LibraryImport (Library)]
        public static partial uint wl_display_get_protocol_error (nint display, Interface** failed, uint* id);

        [LibraryImport (Library)]
        public static partial nint wl_proxy_marshal_array_flags (nint proxy, uint opcode, Interface* created, uint version, uint flags, Argument* arguments);

        [LibraryImport (Library)]
        public static partial int wl_proxy_add_dispatcher (
            nint proxy, delegate* unmanaged<nint, nint, uint, nint, Argument*, int> dispatcher, nint implementation, nint data);

        [LibraryImport (Library)]
        public static partial void wl_proxy_destroy (nint proxy);

        [LibraryImport (Library)]
        public static partial uint wl_proxy_get_id (nint proxy);

        [LibraryImport (Library)]
        public static partial uint wl_proxy_get_version (nint proxy);
    }
}
