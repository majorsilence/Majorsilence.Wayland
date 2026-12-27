using Majorsilence.Forms;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>
    /// The desktop's settings: where the panel is and how it looks, what the clock opens, and the shortcuts.
    /// Everything takes effect as it is chosen.
    /// </summary>
    internal sealed class SettingsWindow : Form
    {
        private const int Width_ = 520, Row = 34, Pad = 20, Label_ = 190;

        private readonly Action<Settings> _changed;
        private readonly Action<Action<Chord?>?>? _capture;
        private int _top = Pad;
        private Shortcut? _awaiting;

        /// <param name="capture">
        /// Asks for the next keys pressed, or with null stops asking. Without it shortcuts are only shown.
        /// </param>
        public SettingsWindow (Settings settings, Action<Settings> changed, Action<Action<Chord?>?>? capture)
        {
            Current = settings;
            _changed = changed;
            _capture = capture;
            Text = "Settings";

            Heading ("Panel");
            foreach (var position in Enum.GetValues<PanelPosition> ()) {
                var button = Choice (position.ToString (), Label_ + (int) position * 76, 72);
                button.Click += (_, _) => Change (Current with { Position = position });
                Positions[position] = button;
            }

            Caption ("Position");
            _top += Row;
            (Smaller, SizeValue, Larger) = Stepper ("Size",
                () => Change (Current with { Size = Math.Max (Settings.SmallestPanel, Current.Size - 4) }),
                () => Change (Current with { Size = Math.Min (Settings.LargestPanel, Current.Size + 4) }));
            (Fainter, OpacityValue, Solider) = Stepper ("Opacity",
                () => Change (Current with { Opacity = Math.Max (Settings.FaintestPanel, Current.Opacity - 10) }),
                () => Change (Current with { Opacity = Math.Min (100, Current.Opacity + 10) }));
            Floating = Choice (string.Empty, Label_, 72);
            Floating.Click += (_, _) => Change (Current with { Floating = !Current.Floating });
            Caption ("Floating");
            _top += Row;

            Heading ("Clock");
            Calendar = new TextBox { Text = settings.Calendar, Placeholder = "Your calendar application" };
            Calendar.SetBounds (Label_, _top, Width_ - Label_ - Pad, Row - 6);
            Calendar.TextChanged += (_, _) => Change (Current with { Calendar = Calendar.Text.Trim () });
            Controls.Add (Calendar);
            Caption ("A click opens");
            _top += Row;
            var hint = new Label { Text = "Empty for your system's, or a command to run" };
            hint.StyleClasses.Add ("muted");
            hint.SetBounds (Label_, _top - 4, Width_ - Label_, 20);
            Controls.Add (hint);
            _top += 20;

            Heading ("Shortcuts");
            foreach (var does in Shortcuts.Listed) {
                var button = Choice (string.Empty, Label_, 200);
                button.Enabled = capture is not null;
                button.Click += (_, _) => Await (does);
                Bindings[does] = button;
                Caption (Shortcuts.Name (does));
                _top += Row;
            }

            var reset = Choice ("Restore the shortcuts", Label_, 200);
            reset.Click += (_, _) => Change (Current with { Keys = Shortcuts.Defaults () });
            _top += Row;

            Size = new Size (Width_, _top + Pad);
            FormClosed += (_, _) => StopAwaiting ();
            Show (Current);
        }

        public Settings Current { get; private set; }

        public Dictionary<PanelPosition, Button> Positions { get; } = new ();

        public Dictionary<Shortcut, Button> Bindings { get; } = new ();

        public Button Smaller { get; }

        public Button Larger { get; }

        public Label SizeValue { get; }

        public Button Fainter { get; }

        public Button Solider { get; }

        public Label OpacityValue { get; }

        public Button Floating { get; }

        public TextBox Calendar { get; }

        private void Heading (string text)
        {
            var label = new Label { Text = text };
            label.StyleClasses.Add ("heading");
            label.SetBounds (Pad, _top + 4, Width_ - 2 * Pad, 24);
            Controls.Add (label);
            _top += Row;
        }

        private void Caption (string text)
        {
            var label = new Label { Text = text, TextAlign = ContentAlignment.MiddleLeft };
            label.StyleClasses.Add ("muted");
            label.SetBounds (Pad, _top, Label_ - Pad, Row - 6);
            Controls.Add (label);
        }

        private GlyphButton Choice (string text, int left, int width)
        {
            var button = new GlyphButton (Glyph.None) { Text = text };
            button.StyleClasses.Add ("chip");
            button.SetBounds (left, _top, width, Row - 6);
            Controls.Add (button);
            return button;
        }

        private (Button, Label, Button) Stepper (string name, Action less, Action more)
        {
            var down = Choice ("−", Label_, 36);
            down.Click += (_, _) => less ();
            var value = new Label { TextAlign = ContentAlignment.MiddleCenter };
            value.SetBounds (Label_ + 40, _top, 72, Row - 6);
            Controls.Add (value);
            var up = Choice ("+", Label_ + 116, 36);
            up.Click += (_, _) => more ();
            Caption (name);
            _top += Row;
            return (down, value, up);
        }

        private void Change (Settings settings)
        {
            if (settings == Current)
                return;

            Current = settings;
            Show (settings);
            _changed (settings);
        }

        private void Await (Shortcut does)
        {
            _awaiting = does;
            Show (Current);
            // Heard on the compositor's thread.
            var here = Majorsilence.Forms.Backends.Platform.Backend;
            _capture?.Invoke (keys => here.Post (() => {
                if (IsDisposed || _awaiting != does)
                    return;

                _awaiting = null;
                if (keys is { } chord)
                    Change (Current.Bind (does, chord));
                Show (Current);
            }));
        }

        private void StopAwaiting ()
        {
            if (_awaiting is null)
                return;

            _awaiting = null;
            _capture?.Invoke (null);
        }

        private static void Mark (Button button, bool chosen)
        {
            button.StyleClasses.Remove ("current");
            if (chosen)
                button.StyleClasses.Add ("current");
        }

        private void Show (Settings settings)
        {
            foreach (var (position, button) in Positions)
                Mark (button, position == settings.Position);
            SizeValue.Text = settings.Size.ToString (System.Globalization.CultureInfo.CurrentCulture);
            OpacityValue.Text = $"{settings.Opacity}%";
            Floating.Text = settings.Floating ? "On" : "Off";
            Mark (Floating, settings.Floating);
            foreach (var (does, button) in Bindings) {
                button.Text = _awaiting == does ? "Press the keys…" : settings.Keys.TryGetValue (does, out var keys) ? keys.ToString () : "None";
                Mark (button, _awaiting == does);
            }
        }
    }
}
