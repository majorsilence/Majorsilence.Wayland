using Majorsilence.Forms;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>The keys themselves, which say what is pressed and leave the typing to whoever holds them.</summary>
    internal sealed class KeyBoard : Panel
    {
        public const int Height_ = 252;
        private const int Key = 46, Gap = 4, Pad = 8, Unit = 52;

        // Each key by the kernel's number for it, how many keys wide, and what is on it if not a character.
        private static readonly (uint Code, double Wide, string? Name)[][] Rows = [
            [(1, 1, "Esc"), (2, 1, null), (3, 1, null), (4, 1, null), (5, 1, null), (6, 1, null), (7, 1, null), (8, 1, null),
                (9, 1, null), (10, 1, null), (11, 1, null), (12, 1, null), (13, 1, null), (14, 1.5, "⌫")],
            [(15, 1.5, "Tab"), (16, 1, null), (17, 1, null), (18, 1, null), (19, 1, null), (20, 1, null), (21, 1, null),
                (22, 1, null), (23, 1, null), (24, 1, null), (25, 1, null), (26, 1, null), (27, 1, null), (43, 1, null)],
            [(58, 1.75, "Caps"), (30, 1, null), (31, 1, null), (32, 1, null), (33, 1, null), (34, 1, null), (35, 1, null),
                (36, 1, null), (37, 1, null), (38, 1, null), (39, 1, null), (40, 1, null), (28, 1.75, "Enter")],
            [(42, 2.25, "Shift"), (44, 1, null), (45, 1, null), (46, 1, null), (47, 1, null), (48, 1, null), (49, 1, null),
                (50, 1, null), (51, 1, null), (52, 1, null), (53, 1, null), (103, 1, "↑"), (111, 1.25, "Del")],
            [(29, 1.5, "Ctrl"), (125, 1.25, "Super"), (56, 1.25, "Alt"), (57, 6.5, "Space"), (105, 1, "←"), (108, 1, "↓"),
                (106, 1, "→"), (0, 1, "Hide")]
        ];

        // Held for the next key only, as sticky keys are: there is one pointer, and no holding two.
        private static readonly Dictionary<uint, uint> Modifiers = new () { [42] = 1, [29] = 4, [56] = 8, [125] = 64 };

        private IReadOnlyDictionary<uint, (string Plain, string Shifted)> _letters = new Dictionary<uint, (string, string)> ();
        private uint _held;

        public KeyBoard ()
        {
            StyleClasses.Add ("card");
            Size = new Size ((int) (Rows.Max (r => r.Sum (k => k.Wide)) * Unit) + 2 * Pad, Height_);
            var top = Pad;
            foreach (var row in Rows) {
                double left = Pad;
                foreach (var (code, wide, name) in row) {
                    var button = new GlyphButton (Glyph.None) { Text = name ?? string.Empty };
                    button.StyleClasses.Add ("chip");
                    button.SetBounds ((int) left, top, (int) (wide * Unit) - Gap, Key - Gap);
                    button.Click += (_, _) => Press (code);
                    Controls.Add (button);
                    KeyButtons[code] = button;
                    left += wide * Unit;
                }

                top += Key;
            }
        }

        /// <summary>A key was pressed: the kernel's number for it, and the mask of the modifiers held for it.</summary>
        public event Action<uint, uint>? Typed;

        /// <summary>The key that puts the keyboard away was pressed.</summary>
        public event Action? Hidden;

        public Dictionary<uint, Button> KeyButtons { get; } = new ();

        /// <summary>The keys with characters on them, as the keyboard's layout has them.</summary>
        public static IReadOnlyList<uint> Characters { get; }
            = Rows.SelectMany (r => r).Where (k => k.Name is null).Select (k => k.Code).ToArray ();

        public void Label (IReadOnlyDictionary<uint, (string Plain, string Shifted)> letters)
        {
            _letters = letters;
            Relabel ();
        }

        private void Press (uint code)
        {
            if (code == 0) {
                Hidden?.Invoke ();
                return;
            }

            if (Modifiers.TryGetValue (code, out var modifier)) {
                _held ^= modifier;
                Relabel ();
                return;
            }

            Typed?.Invoke (code, _held);
            if (_held != 0) {
                _held = 0;
                Relabel ();
            }
        }

        private void Relabel ()
        {
            foreach (var (code, button) in KeyButtons) {
                if (_letters.TryGetValue (code, out var letter))
                    // An "&" would be taken for the mark of a shortcut key.
                    button.Text = TaskList.Verbatim ((_held & 1) != 0 ? letter.Shifted : letter.Plain);
                if (Modifiers.TryGetValue (code, out var modifier)) {
                    var held = (_held & modifier) != 0;
                    button.StyleClasses.Remove ("current");
                    if (held)
                        button.StyleClasses.Add ("current");
                    button.AccessibleName = held ? $"{button.Text}, held" : button.Text;
                }
            }
        }
    }

    /// <summary>
    /// A keyboard to click. Its keys go wherever a real keyboard's would, as it never takes the keyboard from the
    /// window being typed in.
    /// </summary>
    internal sealed class OnScreenKeyboard : Form
    {
        /// <param name="type">Presses a key with some modifiers held: its number, then their mask.</param>
        public OnScreenKeyboard (Action<uint, uint> type)
        {
            Text = "On-screen keyboard";
            Board = new KeyBoard ();
            Board.Typed += type;
            Board.Hidden += Close;
            Size = Board.Size;
            Controls.Add (Board);
        }

        public KeyBoard Board { get; }

        public Dictionary<uint, Button> KeyButtons => Board.KeyButtons;

        public void Label (IReadOnlyDictionary<uint, (string Plain, string Shifted)> letters) => Board.Label (letters);
    }
}
