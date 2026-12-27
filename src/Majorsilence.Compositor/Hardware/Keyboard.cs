using System.Runtime.InteropServices;

namespace Majorsilence.Compositor.Hardware
{
    /// <summary>
    /// Keeps track of the modifiers and layout as keys go up and down, which a surrounding desktop would
    /// otherwise do, and picks out the keys that are the compositor's own.
    /// </summary>
    internal sealed unsafe partial class Keyboard : IDisposable
    {
        private const string Library = "libxkbcommon.so.0";
        private const int Depressed = 1 << 0, Latched = 1 << 1, Locked = 1 << 2, Effective = 1 << 3, Layout = 1 << 7;
        private const uint BackSpace = 0xff08;
        // What Ctrl+Alt+F1 to F12 make of those keys.
        private const uint FirstConsole = 0x1008fe01, LastConsole = 0x1008fe0c;
        // Key codes in the keymap are those of the kernel, raised by eight.
        private const uint Offset = 8;

        private readonly Seat _seat;
        private readonly HashSet<uint> _swallowed = new ();
        private readonly StickyKeys _sticky = new ();
        private nint _context, _keymap, _state;
        private (uint, uint, uint, uint) _sent;

        public Keyboard (Seat seat, byte[] keymap)
        {
            _seat = seat;
            _context = xkb_context_new (0);
            fixed (byte* text = keymap)
                _keymap = xkb_keymap_new_from_string (_context, text, 1, 0);
            _state = _keymap == 0 ? 0 : xkb_state_new (_keymap);
            if (_state == 0) {
                Dispose ();
                throw new InvalidOperationException ("libxkbcommon could not read the keymap.");
            }
        }

        /// <summary>Another layout. Keys that are down are forgotten.</summary>
        public void SetKeymap (byte[] keymap)
        {
            nint compiled;
            fixed (byte* text = keymap)
                compiled = xkb_keymap_new_from_string (_context, text, 1, 0);
            var state = compiled == 0 ? 0 : xkb_state_new (compiled);
            if (state == 0) {
                Console.Error.WriteLine ("libxkbcommon could not read the keymap.");
                if (compiled != 0)
                    xkb_keymap_unref (compiled);
                return;
            }

            xkb_state_unref (_state);
            xkb_keymap_unref (_keymap);
            (_keymap, _state) = (compiled, state);
            _sent = default;
            _seat.Modifiers (0, 0, 0, 0);
        }

        /// <summary>Ctrl+Alt+Backspace: the way out when nothing on screen offers one.</summary>
        public event Action? QuitRequested;

        /// <summary>Ctrl+Alt+F1 and its neighbours, with the number of the console asked for.</summary>
        public event Action<uint>? SwitchRequested;

        /// <summary>Modifiers tapped by themselves stay down for the next key.</summary>
        public bool Sticky { set => _sticky.Enabled = value; }

        /// <summary>A key, by its Linux input event code.</summary>
        public void Key (uint code, bool pressed)
        {
            foreach (var (heard, down) in _sticky.Take (code, pressed))
                Deliver (heard, down);
        }

        private void Deliver (uint code, bool pressed)
        {
            if (pressed) {
                var symbol = xkb_state_key_get_one_sym (_state, code + Offset);
                if (symbol is >= FirstConsole and <= LastConsole) {
                    _swallowed.Add (code);
                    SwitchRequested?.Invoke (symbol - FirstConsole + 1);
                } else if (symbol == BackSpace && IsHeld ("Control"u8) && IsHeld ("Mod1"u8)) {
                    _swallowed.Add (code);
                    QuitRequested?.Invoke ();
                }
            }

            // A screen reader's key is as if never pressed: Caps Lock does not then lock.
            var kept = false;
            if (!_swallowed.Contains (code))
                kept = _seat.Key (code, pressed);
            else if (!pressed)
                _swallowed.Remove (code);
            if (!kept)
                _ = xkb_state_update_key (_state, code + Offset, pressed ? 1 : 0);

            // A client hears of the key first, and then of what it did to the modifiers.
            var now = (xkb_state_serialize_mods (_state, Depressed), xkb_state_serialize_mods (_state, Latched),
                xkb_state_serialize_mods (_state, Locked), xkb_state_serialize_layout (_state, Layout));
            if (now != _sent) {
                _sent = now;
                _seat.Modifiers (now.Item1, now.Item2, now.Item3, now.Item4);
            }
        }

        public void Dispose ()
        {
            if (_state != 0)
                xkb_state_unref (_state);
            if (_keymap != 0)
                xkb_keymap_unref (_keymap);
            if (_context != 0)
                xkb_context_unref (_context);
            _state = _keymap = _context = 0;
        }

        private bool IsHeld (ReadOnlySpan<byte> modifier)
        {
            fixed (byte* name = modifier)
                return xkb_state_mod_name_is_active (_state, name, Effective) > 0;
        }

        [LibraryImport (Library)]
        private static partial nint xkb_context_new (int flags);

        [LibraryImport (Library)]
        private static partial void xkb_context_unref (nint context);

        [LibraryImport (Library)]
        private static partial nint xkb_keymap_new_from_string (nint context, byte* text, int format, int flags);

        [LibraryImport (Library)]
        private static partial void xkb_keymap_unref (nint keymap);

        [LibraryImport (Library)]
        private static partial nint xkb_state_new (nint keymap);

        [LibraryImport (Library)]
        private static partial void xkb_state_unref (nint state);

        [LibraryImport (Library)]
        private static partial int xkb_state_update_key (nint state, uint key, int direction);

        [LibraryImport (Library)]
        private static partial uint xkb_state_key_get_one_sym (nint state, uint key);

        [LibraryImport (Library)]
        private static partial uint xkb_state_serialize_mods (nint state, int components);

        [LibraryImport (Library)]
        private static partial uint xkb_state_serialize_layout (nint state, int components);

        [LibraryImport (Library)]
        private static partial int xkb_state_mod_name_is_active (nint state, byte* name, int type);
    }
}
