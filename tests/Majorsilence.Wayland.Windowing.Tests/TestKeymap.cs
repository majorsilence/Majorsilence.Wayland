using System.Runtime.InteropServices;
using Majorsilence.Wayland.Tests.Wire;

namespace Majorsilence.Wayland.Windowing.Tests
{
    // A real keymap, compiled from the system's xkb data, delivered the way a compositor delivers one.
    internal static unsafe partial class TestKeymap
    {
        private const string Library = "libxkbcommon.so.0";

        [StructLayout (LayoutKind.Sequential)]
        private struct RuleNames
        {
            public nint Rules, Model, Layout, Variant, Options;
        }

        [LibraryImport (Library)]
        private static partial nint xkb_context_new (int flags);

        [LibraryImport (Library)]
        private static partial nint xkb_keymap_new_from_names (nint context, RuleNames* names, int flags);

        [LibraryImport (Library)]
        private static partial nint xkb_keymap_get_as_string (nint keymap, int format);

        public static SharedMemory Create (string layout, string variant = "")
        {
            var names = new RuleNames {
                Rules = Marshal.StringToCoTaskMemUTF8 ("evdev"),
                Model = Marshal.StringToCoTaskMemUTF8 ("pc105"),
                Layout = Marshal.StringToCoTaskMemUTF8 (layout),
                Variant = Marshal.StringToCoTaskMemUTF8 (variant),
                Options = Marshal.StringToCoTaskMemUTF8 ("")
            };
            // The process is short lived; the context, keymap and strings are not worth freeing.
            var keymap = xkb_keymap_new_from_names (xkb_context_new (0), &names, 0);
            if (keymap == 0)
                throw new InvalidOperationException ("Could not compile a keymap; is xkb-data installed?");

            var text = Marshal.PtrToStringUTF8 (xkb_keymap_get_as_string (keymap, 1))!;
            var bytes = System.Text.Encoding.UTF8.GetBytes (text + "\0");
            var memory = new SharedMemory (bytes.Length);
            bytes.CopyTo (memory.AsSpan ());
            return memory;
        }
    }
}
