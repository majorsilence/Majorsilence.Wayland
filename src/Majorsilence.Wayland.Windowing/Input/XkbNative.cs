using System.Runtime.InteropServices;

namespace Majorsilence.Wayland.Windowing.Input
{
    internal static unsafe partial class XkbNative
    {
        private const string Library = "libxkbcommon.so.0";

        public const int KeymapFormatTextV1 = 1;
        public const int StateModsEffective = 1 << 3;
        public const int ComposeNothing = 0;
        public const int ComposeComposing = 1;
        public const int ComposeComposed = 2;

        [LibraryImport (Library)]
        public static partial nint xkb_context_new (int flags);

        [LibraryImport (Library)]
        public static partial void xkb_context_unref (nint context);

        [LibraryImport (Library)]
        public static partial nint xkb_keymap_new_from_buffer (nint context, byte* buffer, nuint length, int format, int flags);

        [LibraryImport (Library)]
        public static partial void xkb_keymap_unref (nint keymap);

        [LibraryImport (Library)]
        public static partial int xkb_keymap_key_repeats (nint keymap, uint key);

        [LibraryImport (Library)]
        public static partial nint xkb_state_new (nint keymap);

        [LibraryImport (Library)]
        public static partial void xkb_state_unref (nint state);

        [LibraryImport (Library)]
        public static partial int xkb_state_update_mask (nint state, uint depressedMods, uint latchedMods, uint lockedMods, uint depressedLayout, uint latchedLayout, uint lockedLayout);

        [LibraryImport (Library)]
        public static partial uint xkb_state_key_get_one_sym (nint state, uint key);

        [LibraryImport (Library)]
        public static partial int xkb_state_key_get_utf8 (nint state, uint key, byte* buffer, nuint size);

        [LibraryImport (Library, StringMarshalling = StringMarshalling.Utf8)]
        public static partial int xkb_state_mod_name_is_active (nint state, string name, int type);

        [LibraryImport (Library, StringMarshalling = StringMarshalling.Utf8)]
        public static partial nint xkb_compose_table_new_from_locale (nint context, string locale, int flags);

        [LibraryImport (Library)]
        public static partial void xkb_compose_table_unref (nint table);

        [LibraryImport (Library)]
        public static partial nint xkb_compose_state_new (nint table, int flags);

        [LibraryImport (Library)]
        public static partial void xkb_compose_state_unref (nint state);

        [LibraryImport (Library)]
        public static partial int xkb_compose_state_feed (nint state, uint keysym);

        [LibraryImport (Library)]
        public static partial int xkb_compose_state_get_status (nint state);

        [LibraryImport (Library)]
        public static partial uint xkb_compose_state_get_one_sym (nint state);

        [LibraryImport (Library)]
        public static partial int xkb_compose_state_get_utf8 (nint state, byte* buffer, nuint size);

        [LibraryImport (Library)]
        public static partial void xkb_compose_state_reset (nint state);
    }
}
