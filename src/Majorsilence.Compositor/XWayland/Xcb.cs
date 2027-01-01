using System.Runtime.InteropServices;
using System.Text;

namespace Majorsilence.Compositor.XWayland
{
    /// <summary>
    /// The window manager's connection to the X server, over libxcb. Events are handed out as their 32 bytes,
    /// read by the offsets the X protocol gives them.
    /// </summary>
    internal sealed unsafe partial class Xcb : IDisposable
    {
        public const byte FocusIn = 9, CreateNotify = 16, DestroyNotify = 17, UnmapNotify = 18, MapNotify = 19,
            MapRequest = 20, ConfigureNotify = 22, ConfigureRequest = 23, PropertyNotify = 28, SelectionRequest = 30,
            SelectionNotify = 31, ClientMessage = 33;
        public const uint SubstructureNotify = 0x80000, SubstructureRedirect = 0x100000, PropertyChange = 0x400000;
        public const uint AtomPrimary = 1, AtomAtom = 4, AtomCardinal = 6, AtomString = 31, AtomWindow = 33, AtomWmName = 39,
            AtomWmHints = 35, AtomWmNormalHints = 40, AtomWmClass = 67, AtomWmTransientFor = 68;
        private const uint EventMaskAttribute = 0x800;

        private readonly nint _connection;
        private readonly Dictionary<string, uint> _atoms = new (StringComparer.Ordinal);
        private bool _disposed;

        /// <summary>Takes the connected socket, which it then owns.</summary>
        public Xcb (int fd)
        {
            _connection = xcb_connect_to_fd (fd, 0);
            if (xcb_connection_has_error (_connection) != 0)
                throw new IOException ("Could not connect to the X server.");
            var screens = xcb_setup_roots_iterator (xcb_get_setup (_connection));
            Root = *(uint*) screens.Data;

            // XFixes says when a selection changes hands. It must be asked its version before anything else.
            var library = NativeLibrary.Load ("libxcb-xfixes.so.0");
            var extension = xcb_get_extension_data (_connection, NativeLibrary.GetExport (library, "xcb_xfixes_id"));
            if (extension != 0 && ((byte*) extension)[8] != 0) {
                SelectionChanged = ((byte*) extension)[10];
                _ = xcb_xfixes_query_version (_connection, 5, 0);
            }
        }

        /// <summary>The number of the event that a selection has a new owner.</summary>
        public int SelectionChanged { get; } = -1;

        public int MaxPropertyBytes => (int) Math.Min (int.MaxValue, xcb_get_maximum_request_length (_connection) * 4L - 64);

        public void WatchSelection (uint window, uint selection)
        {
            // A new owner, or the old one's window or program gone.
            if (SelectionChanged >= 0)
                _ = xcb_xfixes_select_selection_input (_connection, window, selection, 7);
        }

        public void Convert (uint requestor, uint selection, uint target, uint property)
            => _ = xcb_convert_selection (_connection, requestor, selection, target, property, 0);

        /// <summary>All of a property, which is then taken away.</summary>
        public byte[] TakeProperty (uint window, uint property, out uint type)
        {
            type = 0;
            var reply = xcb_get_property_reply (_connection, xcb_get_property (_connection, 1, window, property, 0, 0, int.MaxValue / 4), 0);
            Talked?.Invoke ();
            if (reply == 0)
                return [];

            type = *(uint*) (reply + 8);
            var value = new ReadOnlySpan<byte> ((void*) xcb_get_property_value (reply), xcb_get_property_value_length (reply)).ToArray ();
            NativeMemory.Free ((void*) reply);
            return value;
        }

        public void SetBytes (uint window, uint property, uint type, ReadOnlySpan<byte> bytes)
        {
            fixed (byte* data = bytes)
                _ = xcb_change_property (_connection, 0, window, property, type, 8, (uint) bytes.Length, data);
        }

        public string AtomName (uint atom)
        {
            var reply = xcb_get_atom_name_reply (_connection, xcb_get_atom_name (_connection, atom), 0);
            Talked?.Invoke ();
            if (reply == 0)
                return string.Empty;

            var name = Encoding.ASCII.GetString ((byte*) xcb_get_atom_name_name (reply), xcb_get_atom_name_name_length (reply));
            NativeMemory.Free ((void*) reply);
            return name;
        }

        /// <summary>Says a selection has been put in <paramref name="property"/>, or with 0 that it cannot be.</summary>
        public void Answer (uint requestor, uint selection, uint target, uint property, uint time)
        {
            var data = stackalloc uint[8];
            new Span<uint> (data, 8).Clear ();
            data[0] = SelectionNotify;
            data[1] = time;
            data[2] = requestor;
            data[3] = selection;
            data[4] = target;
            data[5] = property;
            _ = xcb_send_event (_connection, 0, requestor, 0, data);
        }

        public uint Root { get; }

        public int FileDescriptor => xcb_get_file_descriptor (_connection);

        public bool Broken => xcb_connection_has_error (_connection) != 0;

        public void Dispose ()
        {
            if (_disposed)
                return;

            _disposed = true;
            xcb_disconnect (_connection);
        }

        /// <summary>The next event waiting, copied into <paramref name="into"/>, which holds 32 bytes.</summary>
        public bool Poll (byte[] into)
        {
            var @event = xcb_poll_for_event (_connection);
            if (@event == 0)
                return false;

            new ReadOnlySpan<byte> ((void*) @event, 32).CopyTo (into);
            NativeMemory.Free ((void*) @event);
            return true;
        }

        /// <summary>
        /// Raised when something was sent or asked. What arrived meanwhile is then held here, and the socket does not say so.
        /// </summary>
        public event Action? Talked;

        public void Flush ()
        {
            _ = xcb_flush (_connection);
            Talked?.Invoke ();
        }

        public uint Atom (string name)
        {
            if (_atoms.TryGetValue (name, out var atom))
                return atom;

            var bytes = Encoding.ASCII.GetBytes (name);
            fixed (byte* text = bytes) {
                var reply = xcb_intern_atom_reply (_connection, xcb_intern_atom (_connection, 0, (ushort) bytes.Length, text), 0);
                if (reply == 0)
                    return 0;

                atom = *(uint*) (reply + 8);
                NativeMemory.Free ((void*) reply);
            }

            Talked?.Invoke ();
            _atoms[name] = atom;
            return atom;
        }

        /// <summary>Asks to hear of changes under <paramref name="window"/>, or to it.</summary>
        public void Listen (uint window, uint events) => _ = xcb_change_window_attributes (_connection, window, EventMaskAttribute, &events);

        /// <summary>Has windows drawn aside rather than onto one screen, so that each has pixels of its own.</summary>
        public void Redirect () => _ = xcb_composite_redirect_subwindows (_connection, Root, 1);

        /// <summary>Has the window manager leave a window where it puts itself, as menus ask.</summary>
        public void OverrideRedirect (uint window)
        {
            var yes = 1u;
            _ = xcb_change_window_attributes (_connection, window, 0x200, &yes);
        }

        public uint CreateWindow ()
        {
            var id = xcb_generate_id (_connection);
            // With a background, so that mapping it puts something there to show.
            var background = 0u;
            _ = xcb_create_window (_connection, 0, id, Root, 0, 0, 10, 10, 0, 1, 0, 0x2, &background);
            return id;
        }

        public void Own (uint window, uint selection) => _ = xcb_set_selection_owner (_connection, window, selection, 0);

        /// <summary>A property's bytes; empty if the window has none such.</summary>
        public byte[] Property (uint window, uint property)
        {
            // Up to 64 KiB, which no name or list of states comes near.
            var reply = xcb_get_property_reply (_connection, xcb_get_property (_connection, 0, window, property, 0, 0, 16384), 0);
            Talked?.Invoke ();
            if (reply == 0)
                return [];

            var value = new ReadOnlySpan<byte> ((void*) xcb_get_property_value (reply), xcb_get_property_value_length (reply)).ToArray ();
            NativeMemory.Free ((void*) reply);
            return value;
        }

        public uint[] Numbers (uint window, uint property) => MemoryMarshal.Cast<byte, uint> (Property (window, property)).ToArray ();

        public void SetNumbers (uint window, uint property, uint type, ReadOnlySpan<uint> values)
        {
            fixed (uint* data = values)
                _ = xcb_change_property (_connection, 0, window, property, type, 32, (uint) values.Length, data);
        }

        public void SetText (uint window, uint property, uint type, string text)
        {
            var bytes = Encoding.UTF8.GetBytes (text);
            fixed (byte* data = bytes)
                _ = xcb_change_property (_connection, 0, window, property, type, 8, (uint) bytes.Length, data);
        }

        public void Map (uint window) => _ = xcb_map_window (_connection, window);

        public void Unmap (uint window) => _ = xcb_unmap_window (_connection, window);

        /// <summary>A window that is only there to be found: nothing of it is seen, and it places itself.</summary>
        public uint CreateCover ()
        {
            var id = xcb_generate_id (_connection);
            var yes = 1u;
            // 2 is InputOnly; 0x200 is override-redirect.
            _ = xcb_create_window (_connection, 0, id, Root, 0, 0, 1, 1, 0, 2, 0, 0x200, &yes);
            return id;
        }

        /// <summary>Sets what <paramref name="mask"/> names, from x, y, width, height, border, sibling and stacking in that order.</summary>
        public void Configure (uint window, ushort mask, ReadOnlySpan<uint> values)
        {
            fixed (uint* data = values)
                _ = xcb_configure_window (_connection, window, mask, data);
        }

        public void Focus (uint window) => _ = xcb_set_input_focus (_connection, 1, window, 0);

        /// <summary>Sends <paramref name="window"/> a client message of five numbers.</summary>
        public void Tell (uint window, uint type, uint first, uint second = 0, uint third = 0, uint fourth = 0, uint fifth = 0)
        {
            var data = stackalloc uint[8];
            new Span<uint> (data, 8).Clear ();
            data[0] = ClientMessage | 32u << 8;
            data[1] = window;
            data[2] = type;
            data[3] = first;
            data[4] = second;
            data[5] = third;
            data[6] = fourth;
            data[7] = fifth;
            _ = xcb_send_event (_connection, 0, window, 0, data);
        }

        /// <summary>Tells a window where it is, which it is owed even when nothing about it changed.</summary>
        public void TellPlace (uint window, int x, int y, int width, int height)
        {
            var data = stackalloc byte[32];
            new Span<byte> (data, 32).Clear ();
            data[0] = ConfigureNotify;
            *(uint*) (data + 4) = window;
            *(uint*) (data + 8) = window;
            *(short*) (data + 16) = (short) x;
            *(short*) (data + 18) = (short) y;
            *(ushort*) (data + 20) = (ushort) width;
            *(ushort*) (data + 22) = (ushort) height;
            // StructureNotify
            _ = xcb_send_event (_connection, 0, window, 0x20000, data);
        }

        public void Kill (uint window) => _ = xcb_kill_client (_connection, window);

        [StructLayout (LayoutKind.Sequential)]
        private struct ScreenIterator
        {
            public nint Data;
            public int Remaining, Index;
        }

        private const string Library = "libxcb.so.1";

        [LibraryImport (Library)] private static partial nint xcb_connect_to_fd (int fd, nint auth);
        [LibraryImport (Library)] private static partial int xcb_connection_has_error (nint c);
        [LibraryImport (Library)] private static partial void xcb_disconnect (nint c);
        [LibraryImport (Library)] private static partial nint xcb_get_setup (nint c);
        [LibraryImport (Library)] private static partial ScreenIterator xcb_setup_roots_iterator (nint setup);
        [LibraryImport (Library)] private static partial int xcb_get_file_descriptor (nint c);
        [LibraryImport (Library)] private static partial nint xcb_poll_for_event (nint c);
        [LibraryImport (Library)] private static partial int xcb_flush (nint c);
        [LibraryImport (Library)] private static partial uint xcb_generate_id (nint c);
        [LibraryImport (Library)] private static partial uint xcb_intern_atom (nint c, byte onlyIfExists, ushort length, byte* name);
        [LibraryImport (Library)] private static partial nint xcb_intern_atom_reply (nint c, uint cookie, nint error);
        [LibraryImport (Library)] private static partial uint xcb_change_window_attributes (nint c, uint window, uint mask, uint* values);
        [LibraryImport (Library)] private static partial uint xcb_create_window (nint c, byte depth, uint id, uint parent, short x, short y, ushort width, ushort height, ushort border, ushort kind, uint visual, uint mask, uint* values);
        [LibraryImport (Library)] private static partial uint xcb_set_selection_owner (nint c, uint owner, uint selection, uint time);
        [LibraryImport (Library)] private static partial uint xcb_get_property (nint c, byte delete, uint window, uint property, uint type, uint offset, uint length);
        [LibraryImport (Library)] private static partial nint xcb_get_property_reply (nint c, uint cookie, nint error);
        [LibraryImport (Library)] private static partial nint xcb_get_property_value (nint reply);
        [LibraryImport (Library)] private static partial int xcb_get_property_value_length (nint reply);
        [LibraryImport (Library)] private static partial uint xcb_change_property (nint c, byte mode, uint window, uint property, uint type, byte format, uint length, void* data);
        [LibraryImport (Library)] private static partial uint xcb_map_window (nint c, uint window);
        [LibraryImport (Library)] private static partial uint xcb_unmap_window (nint c, uint window);
        [LibraryImport (Library)] private static partial uint xcb_configure_window (nint c, uint window, ushort mask, uint* values);
        [LibraryImport (Library)] private static partial uint xcb_set_input_focus (nint c, byte revertTo, uint window, uint time);
        [LibraryImport (Library)] private static partial uint xcb_send_event (nint c, byte propagate, uint destination, uint mask, void* @event);
        [LibraryImport (Library)] private static partial uint xcb_kill_client (nint c, uint resource);
        [LibraryImport (Library)] private static partial nint xcb_get_extension_data (nint c, nint extension);
        [LibraryImport (Library)] private static partial uint xcb_get_maximum_request_length (nint c);
        [LibraryImport (Library)] private static partial uint xcb_convert_selection (nint c, uint requestor, uint selection, uint target, uint property, uint time);
        [LibraryImport (Library)] private static partial uint xcb_get_atom_name (nint c, uint atom);
        [LibraryImport (Library)] private static partial nint xcb_get_atom_name_reply (nint c, uint cookie, nint error);
        [LibraryImport (Library)] private static partial nint xcb_get_atom_name_name (nint reply);
        [LibraryImport (Library)] private static partial int xcb_get_atom_name_name_length (nint reply);
        [LibraryImport ("libxcb-xfixes.so.0")] private static partial uint xcb_xfixes_query_version (nint c, uint major, uint minor);
        [LibraryImport ("libxcb-xfixes.so.0")] private static partial uint xcb_xfixes_select_selection_input (nint c, uint window, uint selection, uint mask);
        [LibraryImport ("libxcb-composite.so.0")] private static partial uint xcb_composite_redirect_subwindows (nint c, uint window, byte update);
    }
}
