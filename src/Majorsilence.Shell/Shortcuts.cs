using System.Globalization;

namespace Majorsilence.Shell
{
    /// <summary>What a shortcut key can be set to do.</summary>
    internal enum Shortcut { Terminal, Launcher, Settings, Calendar, Lock, Close, Maximize, Minimize, NextWindow, ScreenReader, ZoomIn, ZoomOut, Overview, Tile, Float }

    /// <summary>A key and what is held with it. Written as "Super+Shift+L".</summary>
    /// <param name="Modifiers">As XKB numbers them; "Super" stands for whatever the compositor's shortcuts use.</param>
    /// <param name="Key">As the kernel numbers it, which is by where the key is rather than what is on it.</param>
    internal readonly record struct Chord (uint Modifiers, uint Key)
    {
        public const uint Shift = 1, Control = 4, Alt = 8, Super = 64;

        private static readonly (uint Bit, string Name)[] Held = [(Super, "Super"), (Control, "Ctrl"), (Alt, "Alt"), (Shift, "Shift")];

        private static readonly Dictionary<uint, string> Names = new () {
            [1] = "Escape", [12] = "Minus", [13] = "Equal", [14] = "Backspace", [15] = "Tab", [26] = "LeftBracket", [27] = "RightBracket",
            [28] = "Enter", [39] = "Semicolon", [40] = "Apostrophe", [41] = "Grave", [43] = "Backslash", [51] = "Comma", [52] = "Period",
            [53] = "Slash", [57] = "Space", [87] = "F11", [88] = "F12", [99] = "Print", [102] = "Home", [103] = "Up", [104] = "PageUp",
            [105] = "Left", [106] = "Right", [107] = "End", [108] = "Down", [109] = "PageDown", [110] = "Insert", [111] = "Delete"
        };

        static Chord ()
        {
            foreach (var (first, keys) in new (uint, string)[] { (2, "1234567890"), (16, "QWERTYUIOP"), (30, "ASDFGHJKL"), (44, "ZXCVBNM") })
                for (var i = 0; i < keys.Length; i++)
                    Names[first + (uint) i] = keys[i].ToString ();
            for (var i = 1; i <= 10; i++)
                Names[58 + (uint) i] = "F" + i.ToString (CultureInfo.InvariantCulture);
        }

        /// <summary>Whether a key with these held can be a shortcut: a plain key, or a shifted one, is for typing.</summary>
        public bool Usable => (Modifiers & (Super | Control | Alt)) != 0 && Names.ContainsKey (Key);

        public static Chord? Parse (string text)
        {
            var parts = text.Split ('+', StringSplitOptions.TrimEntries);
            var modifiers = 0u;
            foreach (var part in parts[..^1]) {
                var held = Array.Find (Held, h => h.Name.Equals (part, StringComparison.OrdinalIgnoreCase));
                if (held.Name is null)
                    return null;
                modifiers |= held.Bit;
            }

            var key = Names.FirstOrDefault (n => n.Value.Equals (parts[^1], StringComparison.OrdinalIgnoreCase));
            return key.Value is not null && new Chord (modifiers, key.Key) is { Usable: true } chord ? chord : null;
        }

        /// <inheritdoc/>
        public override string ToString ()
        {
            var modifiers = Modifiers;
            return string.Join ('+', Held.Where (h => (modifiers & h.Bit) != 0).Select (h => h.Name)
                .Append (Names.GetValueOrDefault (Key) ?? Key.ToString (CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>The shortcuts as they come, and what each is called.</summary>
    internal static class Shortcuts
    {
        private static readonly (Shortcut Does, string Name, string Keys)[] All = [
            (Shortcut.Launcher, "Open the launcher", "Super+A"),
            (Shortcut.Terminal, "Open a terminal", "Super+Enter"),
            (Shortcut.Settings, "Open settings", "Super+Comma"),
            (Shortcut.Calendar, "Open the calendar", "Super+C"),
            (Shortcut.Lock, "Lock the screen", "Super+L"),
            (Shortcut.NextWindow, "Next window", "Super+Tab"),
            (Shortcut.Overview, "Show all workspaces", "Super+W"),
            (Shortcut.Close, "Close the window", "Super+Q"),
            (Shortcut.Maximize, "Maximize or restore", "Super+F"),
            (Shortcut.Minimize, "Minimize", "Super+H"),
            (Shortcut.Tile, "Tile this workspace", "Super+T"),
            (Shortcut.Float, "Float or tile the window", "Super+Shift+T"),
            (Shortcut.ScreenReader, "Screen reader on or off", "Super+Alt+S"),
            (Shortcut.ZoomIn, "Magnify", "Super+Equal"),
            (Shortcut.ZoomOut, "Magnify less", "Super+Minus")
        ];

        /// <summary>In the order to list them.</summary>
        public static IEnumerable<Shortcut> Listed => All.Select (s => s.Does);

        public static string Name (Shortcut does) => Array.Find (All, s => s.Does == does).Name;

        public static Dictionary<Shortcut, Chord> Defaults () => All.ToDictionary (s => s.Does, s => Chord.Parse (s.Keys)!.Value);
    }
}
