using Majorsilence.Forms;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>
    /// What is shown the first time the desktop starts: the keys worth knowing, and how it should look.
    /// </summary>
    internal sealed class WelcomeWindow : Form
    {
        private const int Width_ = 440, Pad = 20, Line = 26, Keys_ = 150;

        private readonly Action<Settings> _changed;
        private int _top = Pad;

        public WelcomeWindow (Settings settings, Action<Settings> changed)
        {
            Current = settings;
            _changed = changed;
            Text = "Welcome";

            Heading ("Keys worth knowing");
            foreach (var does in (Shortcut[]) [Shortcut.Launcher, Shortcut.Terminal, Shortcut.Overview, Shortcut.Settings, Shortcut.Close, Shortcut.Lock])
                // One that has been taken away is not promised.
                if (settings.Keys.TryGetValue (does, out var chord))
                    Key (chord.ToString (), Shortcuts.Name (does));
            Key ("Alt+Tab", "Choose a window");
            Key ("Print", "Screenshot; with Shift, part of the screen");
            Say ("Drag a window to an edge of the screen to snap it there.", Pad, Width_ - 2 * Pad, "muted");
            _top += Line + 8;

            Heading ("Looks");
            foreach (var mode in Enum.GetValues<Appearance> ()) {
                var button = Choice (mode.ToString (), Pad + (int) mode * 84, 78);
                button.Click += (_, _) => Change (Current with { Appearance = mode });
                Modes[mode] = button;
            }

            _top += 40;
            for (var i = 0; i < Accent.All.Count; i++) {
                var accent = Accent.All[i];
                var swatch = new Swatch (accent);
                swatch.SetBounds (Pad + i * 40, _top, 28, 28);
                swatch.Click += (_, _) => Change (Current with { Accent = accent.Name });
                Controls.Add (swatch);
                Accents[accent.Name] = swatch;
            }

            _top += 48;
            Done = Choice ("Get started", Width_ - Pad - 130, 130);
            Done.Click += (_, _) => Close ();
            _top += 36;
            ClientSize = new Size (Width_, _top + Pad);
            Show (Current);
        }

        public Settings Current { get; private set; }

        public Dictionary<Appearance, Button> Modes { get; } = new ();

        public Dictionary<string, Swatch> Accents { get; } = new ();

        public Button Done { get; }

        /// <summary>The colours have changed under it.</summary>
        public void Recolour ()
        {
            Show (Current);
            Invalidate (true);
        }

        private void Change (Settings settings)
        {
            Current = settings;
            _changed (settings);
            Show (settings);
        }

        private void Show (Settings settings)
        {
            foreach (var (mode, button) in Modes) {
                var chosen = (settings.Appearance ?? Appearance.Dark) == mode;
                button.StyleClasses.Remove ("current");
                if (chosen)
                    button.StyleClasses.Add ("current");
                button.AccessibleName = chosen ? $"{mode}, chosen" : mode.ToString ();
                button.Invalidate ();
            }

            foreach (var (name, swatch) in Accents) {
                swatch.Chosen = name == (settings.Accent ?? Accent.All[0].Name);
                swatch.AccessibleName = swatch.Chosen ? $"{name}, chosen" : name;
                swatch.Invalidate ();
            }
        }

        private GlyphButton Choice (string text, int left, int width)
        {
            var button = new GlyphButton (Glyph.None) { Text = text };
            button.StyleClasses.Add ("chip");
            button.SetBounds (left, _top, width, 30);
            Controls.Add (button);
            return button;
        }

        private void Heading (string text)
        {
            Say (text, Pad, Width_ - 2 * Pad, "heading");
            _top += Line + 4;
        }

        private void Key (string keys, string does)
        {
            Say (keys, Pad, Keys_, "heading");
            Say (does, Pad + Keys_, Width_ - 2 * Pad - Keys_, "muted");
            _top += Line;
        }

        private void Say (string text, int left, int width, string style)
        {
            var label = new Label { Text = text, TextAlign = ContentAlignment.MiddleLeft };
            label.StyleClasses.Add (style);
            label.SetBounds (left, _top, width, Line);
            Controls.Add (label);
        }
    }
}
