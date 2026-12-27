using System.Runtime.InteropServices;

namespace Majorsilence.Compositor
{
    /// <summary>What a key means in a keymap, with the modifiers as they are.</summary>
    internal sealed unsafe partial class KeySymbols : IDisposable
    {
        private const string Library = "libxkbcommon.so.0";

        private readonly nint _context, _keymap, _state;

        /// <param name="keymap">In XKB text format, ending with a NUL.</param>
        public KeySymbols (byte[] keymap)
        {
            _context = xkb_context_new (0);
            fixed (byte* text = keymap)
                _keymap = xkb_keymap_new_from_string (_context, text, 1, 0);
            _state = _keymap == 0 ? 0 : xkb_state_new (_keymap);
        }

        /// <summary>The symbol and character of a key, by the kernel's number for it; 0 where it has none.</summary>
        public (uint Keysym, uint Unichar) Of (uint code, (uint Depressed, uint Latched, uint Locked, uint Group) modifiers)
        {
            if (_state == 0)
                return default;

            _ = xkb_state_update_mask (_state, modifiers.Depressed, modifiers.Latched, modifiers.Locked, 0, 0, modifiers.Group);
            var keysym = xkb_state_key_get_one_sym (_state, code + 8);
            return (keysym, xkb_keysym_to_utf32 (keysym));
        }

        public void Dispose ()
        {
            if (_state != 0)
                xkb_state_unref (_state);
            if (_keymap != 0)
                xkb_keymap_unref (_keymap);
            if (_context != 0)
                xkb_context_unref (_context);
        }

        [LibraryImport (Library)] private static partial nint xkb_context_new (int flags);
        [LibraryImport (Library)] private static partial void xkb_context_unref (nint context);
        [LibraryImport (Library)] private static partial nint xkb_keymap_new_from_string (nint context, byte* text, int format, int flags);
        [LibraryImport (Library)] private static partial void xkb_keymap_unref (nint keymap);
        [LibraryImport (Library)] private static partial nint xkb_state_new (nint keymap);
        [LibraryImport (Library)] private static partial void xkb_state_unref (nint state);
        [LibraryImport (Library)] private static partial int xkb_state_update_mask (nint state, uint depressed, uint latched, uint locked, uint depressedLayout, uint latchedLayout, uint lockedLayout);
        [LibraryImport (Library)] private static partial uint xkb_state_key_get_one_sym (nint state, uint key);
        [LibraryImport (Library)] private static partial uint xkb_keysym_to_utf32 (uint keysym);
    }
}
