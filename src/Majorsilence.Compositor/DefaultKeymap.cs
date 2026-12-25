using System.Runtime.InteropServices;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// The system's usual keymap, as libxkbcommon compiles it from the <c>XKB_DEFAULT_*</c> variables. Used
    /// when there is no desktop around us to supply one.
    /// </summary>
    internal static unsafe partial class DefaultKeymap
    {
        private const string Library = "libxkbcommon.so.0";

        /// <summary>In XKB text format, ending with a NUL.</summary>
        public static byte[] Load ()
        {
            var context = xkb_context_new (0);
            var keymap = context == 0 ? 0 : xkb_keymap_new_from_names (context, 0, 0);
            var text = keymap == 0 ? 0 : xkb_keymap_get_as_string (keymap, 1);
            try {
                if (text == 0)
                    throw new InvalidOperationException ("libxkbcommon could not compile a keymap; is xkb-data installed?");

                var length = MemoryMarshal.CreateReadOnlySpanFromNullTerminated ((byte*) text).Length;
                return new ReadOnlySpan<byte> ((void*) text, length + 1).ToArray ();
            } finally {
                if (text != 0)
                    free (text);
                if (keymap != 0)
                    xkb_keymap_unref (keymap);
                if (context != 0)
                    xkb_context_unref (context);
            }
        }

        [LibraryImport (Library)]
        private static partial nint xkb_context_new (int flags);

        [LibraryImport (Library)]
        private static partial void xkb_context_unref (nint context);

        [LibraryImport (Library)]
        private static partial nint xkb_keymap_new_from_names (nint context, nint names, int flags);

        [LibraryImport (Library)]
        private static partial nint xkb_keymap_get_as_string (nint keymap, int format);

        [LibraryImport (Library)]
        private static partial void xkb_keymap_unref (nint keymap);

        [LibraryImport ("libc")]
        private static partial void free (nint memory);
    }
}
