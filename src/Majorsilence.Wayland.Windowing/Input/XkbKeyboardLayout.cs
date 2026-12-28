using System.Text;

namespace Majorsilence.Wayland.Windowing.Input
{
    /// <summary><see cref="IKeyboardLayout"/> on the system's libxkbcommon, with its compose tables.</summary>
    public sealed unsafe class XkbKeyboardLayout : IKeyboardLayout
    {
        // XKB key codes are the evdev ones offset by 8, an inheritance from X11.
        private const uint Offset = 8;

        private readonly nint _context;
        private readonly nint _composeTable;
        private readonly nint _compose;
        private nint _keymap;
        private nint _state;
        private uint _group;
        private bool _disposed;

        /// <summary>Creates a layout with no keymap yet.</summary>
        public XkbKeyboardLayout ()
        {
            _context = XkbNative.xkb_context_new (0);
            if (_context == 0)
                throw new InvalidOperationException ("libxkbcommon could not create a context.");

            // A locale without a compose table is normal; dead keys then do nothing.
            var locale = First ("LC_ALL", "LC_CTYPE", "LANG") ?? "C";
            _composeTable = XkbNative.xkb_compose_table_new_from_locale (_context, locale, 0);
            if (_composeTable != 0)
                _compose = XkbNative.xkb_compose_state_new (_composeTable, 0);

            static string? First (params ReadOnlySpan<string> names)
            {
                foreach (var name in names)
                    if (Environment.GetEnvironmentVariable (name) is { Length: > 0 } value)
                        return value;
                return null;
            }
        }

        /// <inheritdoc/>
        public Modifiers Modifiers {
            get {
                if (_state == 0)
                    return Modifiers.None;

                var result = Modifiers.None;
                Check ("Shift", Modifiers.Shift);
                Check ("Control", Modifiers.Control);
                Check ("Mod1", Modifiers.Alt);
                Check ("Mod4", Modifiers.Super);
                Check ("Lock", Modifiers.CapsLock);
                Check ("Mod2", Modifiers.NumLock);
                return result;

                void Check (string name, Modifiers modifier)
                {
                    if (XkbNative.xkb_state_mod_name_is_active (_state, name, XkbNative.StateModsEffective) == 1)
                        result |= modifier;
                }
            }
        }

        /// <inheritdoc/>
        public void LoadKeymap (ReadOnlySpan<byte> keymap)
        {
            ObjectDisposedException.ThrowIf (_disposed, this);

            var length = keymap.IndexOf ((byte) 0);
            if (length >= 0)
                keymap = keymap.Slice (0, length);

            nint loaded;
            fixed (byte* text = keymap)
                loaded = XkbNative.xkb_keymap_new_from_buffer (_context, text, (nuint) keymap.Length, XkbNative.KeymapFormatTextV1, 0);
            if (loaded == 0)
                throw new InvalidOperationException ("libxkbcommon rejected the compositor's keymap.");

            ReleaseKeymap ();
            _keymap = loaded;
            _state = XkbNative.xkb_state_new (loaded);
        }

        /// <inheritdoc/>
        public void UpdateModifiers (uint depressed, uint latched, uint locked, uint group)
        {
            _group = group;
            if (_state != 0)
                _ = XkbNative.xkb_state_update_mask (_state, depressed, latched, locked, 0, 0, group);
        }

        /// <inheritdoc/>
        public string? Label (uint keyCode, bool shift)
        {
            if (_keymap == 0)
                return null;

            // A state of its own, so that asking changes nothing about what is being typed.
            var state = XkbNative.xkb_state_new (_keymap);
            // Shift is the first of the modifiers in every keymap.
            _ = XkbNative.xkb_state_update_mask (state, shift ? 1u : 0, 0, 0, 0, 0, _group);
            var text = stackalloc byte[64];
            var length = XkbNative.xkb_state_key_get_utf8 (state, keyCode + Offset, text, 64);
            XkbNative.xkb_state_unref (state);
            return Printable (text, Math.Min (length, 63));
        }

        /// <inheritdoc/>
        public KeyTranslation Translate (uint keyCode, bool compose)
        {
            if (_state == 0)
                return default;

            var key = keyCode + Offset;
            var symbol = XkbNative.xkb_state_key_get_one_sym (_state, key);

            if (compose && _compose != 0 && XkbNative.xkb_compose_state_feed (_compose, symbol) == 1) {
                var status = XkbNative.xkb_compose_state_get_status (_compose);
                if (status == XkbNative.ComposeComposing)
                    return new KeyTranslation (symbol, null);

                if (status == XkbNative.ComposeComposed) {
                    var buffer = stackalloc byte[64];
                    var composedLength = XkbNative.xkb_compose_state_get_utf8 (_compose, buffer, 64);
                    var composed = XkbNative.xkb_compose_state_get_one_sym (_compose);
                    XkbNative.xkb_compose_state_reset (_compose);
                    return new KeyTranslation (composed != 0 ? composed : symbol, Printable (buffer, Math.Min (composedLength, 63)));
                }

                if (status != XkbNative.ComposeNothing) {   // cancelled
                    XkbNative.xkb_compose_state_reset (_compose);
                    return new KeyTranslation (symbol, null);
                }
            }

            var text = stackalloc byte[64];
            var length = XkbNative.xkb_state_key_get_utf8 (_state, key, text, 64);
            return new KeyTranslation (symbol, Printable (text, Math.Min (length, 63)));
        }

        /// <inheritdoc/>
        public bool Repeats (uint keyCode) => _keymap != 0 && XkbNative.xkb_keymap_key_repeats (_keymap, keyCode + Offset) == 1;

        /// <inheritdoc/>
        public void ResetCompose ()
        {
            if (_compose != 0)
                XkbNative.xkb_compose_state_reset (_compose);
        }

        /// <inheritdoc/>
        public void Dispose ()
        {
            if (_disposed)
                return;

            _disposed = true;
            ReleaseKeymap ();
            if (_compose != 0)
                XkbNative.xkb_compose_state_unref (_compose);
            if (_composeTable != 0)
                XkbNative.xkb_compose_table_unref (_composeTable);
            XkbNative.xkb_context_unref (_context);
        }

        // Enter, Escape, Ctrl+A and the like produce control characters, which are keys rather than text.
        private static string? Printable (byte* utf8, int length)
        {
            if (length <= 0)
                return null;

            var text = Encoding.UTF8.GetString (utf8, length);
            return char.IsControl (text[0]) ? null : text;
        }

        private void ReleaseKeymap ()
        {
            if (_state != 0)
                XkbNative.xkb_state_unref (_state);
            if (_keymap != 0)
                XkbNative.xkb_keymap_unref (_keymap);
            (_state, _keymap) = (0, 0);
        }
    }
}
