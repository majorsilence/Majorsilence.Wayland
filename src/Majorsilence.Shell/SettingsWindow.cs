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
        private const int Width_ = 520, Row = 34, Pad = 20, Label_ = 190, Second = 420;
        private static readonly int[] Waits = [0, 1, 2, 5, 10, 15, 30, 60];

        private readonly Action<Settings> _changed;
        private readonly Action<Action<Chord?>?>? _capture;
        private int _top = Pad;
        private readonly Preferences _machine;
        private Action<Preferences> _showMachine = static _ => { };
        private Shortcut? _awaiting;

        /// <param name="capture">
        /// Asks for the next keys pressed, or with null stops asking. Without it shortcuts are only shown.
        /// </param>
        /// <param name="machine">What of the screen, pointer and keyboard can be changed, and how it was started.</param>
        public SettingsWindow (Settings settings, Action<Settings> changed, Action<Action<Chord?>?>? capture,
            Preferences? machine = null)
        {
            _machine = machine ?? new Preferences ();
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

            var height = Math.Max (_top, Computer ()) + Pad;
            ClientSize = new Size (Width_ + Second, height);
            FormClosed += (_, _) => StopAwaiting ();
            Show (Current);
        }

        public Settings Current { get; private set; }

        /// <summary>The controls for the screen, pointer and keyboard, by what they change.</summary>
        public Dictionary<string, Control> Devices { get; } = new ();

        public Dictionary<PanelPosition, Button> Positions { get; } = new ();

        public Dictionary<Shortcut, Button> Bindings { get; } = new ();

        public Dictionary<Appearance, Button> Modes { get; } = new ();

        public Dictionary<string, Swatch> Accents { get; } = new ();

        /// <summary>The colours have changed under it.</summary>
        public void Recolour ()
        {
            Show (Current);
            Invalidate (true);
        }

        public Button Smaller { get; }

        public Button Larger { get; }

        public Label SizeValue { get; }

        public Button Fainter { get; }

        public Button Solider { get; }

        public Label OpacityValue { get; }

        public Button Floating { get; }

        public TextBox Calendar { get; }

        // The second column, for what this computer can change. Returns where it ends.
        private int Computer ()
        {
            var top = Pad;
            var shows = new List<Action<Preferences>> ();
            void Title (string text)
            {
                var label = new Label { Text = text };
                label.StyleClasses.Add ("heading");
                label.SetBounds (Width_, top + 4, Second - Pad, 24);
                Controls.Add (label);
                top += Row;
            }

            void Named (string text)
            {
                var label = new Label { Text = text, TextAlign = ContentAlignment.MiddleLeft };
                label.StyleClasses.Add ("muted");
                label.SetBounds (Width_, top, 170, Row - 6);
                Controls.Add (label);
            }

            Button Press (string key, string text, int left, int width)
            {
                var button = new GlyphButton (Glyph.None) { Text = text };
                button.StyleClasses.Add ("chip");
                button.SetBounds (Width_ + left, top, width, Row - 6);
                Controls.Add (button);
                Devices[key] = button;
                return button;
            }

            void Change_ (Func<Preferences, Preferences> change)
                => Change (Current with { Preferences = change (Current.Preferences) });

            Preferences Now () => Current.Preferences.Over (_machine);

            void Steps (string key, string name, Func<Preferences, string> say, Func<Preferences, int, Preferences> step)
            {
                Named (name);
                var less = Press (key + ".less", "−", 180, 36);
                less.Click += (_, _) => Change_ (p => step (p, -1));
                var value = new Label { TextAlign = ContentAlignment.MiddleCenter };
                value.SetBounds (Width_ + 220, top, 96, Row - 6);
                Controls.Add (value);
                Devices[key] = value;
                var more = Press (key + ".more", "+", 320, 36);
                more.Click += (_, _) => Change_ (p => step (p, 1));
                shows.Add (now => {
                    value.Text = say (now);
                    // The one pressed says what it has come to.
                    less.AccessibleName = $"{name}, less, now {value.Text}";
                    more.AccessibleName = $"{name}, more, now {value.Text}";
                });
                top += Row;
            }

            void OnOff (string key, string name, Func<Preferences, bool?> read, Func<Preferences, bool, Preferences> write)
            {
                Named (name);
                var button = Press (key, string.Empty, 180, 72);
                button.Click += (_, _) => Change_ (p => write (p, read (Now ()) != true));
                shows.Add (now => {
                    button.Text = read (now) == true ? "On" : "Off";
                    button.AccessibleName = $"{name}: {button.Text}";
                    Mark (button, read (now) == true);
                });
                top += Row;
            }

            static string Wait (int? minutes) => minutes is null or 0 ? "Never" : minutes == 1 ? "1 minute" : $"{minutes} minutes";

            // The next of the usual waits in that direction, never being the longest of them.
            static int Next (int minutes, int way)
            {
                var at = minutes == 0 ? int.MaxValue : minutes;
                var usual = Waits.Select (w => w == 0 ? int.MaxValue : w).Order ().ToArray ();
                var next = way > 0 ? usual.FirstOrDefault (w => w > at, int.MaxValue) : usual.LastOrDefault (w => w < at, usual[0]);
                return next == int.MaxValue ? 0 : next;
            }

            Title ("Appearance");
            Named ("Mode");
            foreach (var mode in Enum.GetValues<Appearance> ()) {
                var button = new GlyphButton (Glyph.None) { Text = mode.ToString () };
                button.StyleClasses.Add ("chip");
                button.SetBounds (Width_ + 180 + (int) mode * 76, top, 72, Row - 6);
                button.Click += (_, _) => Change (Current with { Appearance = mode });
                Controls.Add (button);
                Modes[mode] = button;
            }

            top += Row;
            Named ("Accent");
            for (var i = 0; i < Accent.All.Count; i++) {
                var accent = Accent.All[i];
                var swatch = new Swatch (accent);
                swatch.SetBounds (Width_ + 180 + i % 5 * 40, top + i / 5 * Row, 28, 28);
                swatch.Click += (_, _) => Change (Current with { Accent = accent.Name });
                Controls.Add (swatch);
                Accents[accent.Name] = swatch;
            }

            top += 2 * Row;

            if (_machine.Scale is not null) {
                Title ("Screen");
                Steps ("scale", "Size of everything", p => $"{p.Scale}%", (p, way) => p with {
                    Scale = Math.Clamp ((p.Scale ?? _machine.Scale ?? 100) + way * Preferences.ScaleStep,
                        Preferences.SmallestScale, Preferences.LargestScale)
                });
            }

            if (_machine.BlankAfter is not null) {
                Steps ("blank", "Screen off after", p => Wait (p.BlankAfter),
                    (p, way) => p with { BlankAfter = Next (p.BlankAfter ?? _machine.BlankAfter ?? 0, way) });
                Steps ("lock", "Lock after", p => Wait (p.LockAfter),
                    (p, way) => p with { LockAfter = Next (p.LockAfter ?? _machine.LockAfter ?? 0, way) });
            }

            if (_machine.Speed is not null) {
                Title ("Mouse and touchpad");
                Steps ("speed", "Pointer speed", p => $"{p.Speed:+0;-0;0}", (p, way) => p with {
                    Speed = Math.Clamp ((p.Speed ?? _machine.Speed ?? 0) + way * 2, -Preferences.FastestPointer, Preferences.FastestPointer)
                });
                OnOff ("tap", "Tap to click", p => p.Tap, (p, on) => p with { Tap = on });
                OnOff ("natural", "Natural scrolling", p => p.NaturalScroll, (p, on) => p with { NaturalScroll = on });
            }

            if (_machine.Layout is not null) {
                Title ("Keyboard");
                Named ("Layouts");
                var layout = new TextBox { Text = Now ().Layout ?? string.Empty };
                layout.SetBounds (Width_ + 180, top, Second - 180 - Pad, Row - 6);
                // Taken when finished with: half a name is no layout.
                void Take ()
                {
                    var typed = layout.Text.Replace (" ", string.Empty, StringComparison.Ordinal);
                    Change_ (p => p with { Layout = typed.Length > 0 ? typed : null });
                }
                layout.KeyDown += (_, e) => {
                    if (e.KeyCode == Keys.Enter) {
                        e.Handled = e.SuppressKeyPress = true;
                        Take ();
                    }
                };
                layout.LostFocus += (_, _) => Take ();
                Controls.Add (layout);
                Devices["layout"] = layout;
                top += Row;
                var hint = new Label { Text = "Such as us or us,de, then Enter" };
                hint.StyleClasses.Add ("muted");
                hint.SetBounds (Width_ + 180, top - 4, Second - 180, 20);
                Controls.Add (hint);
                top += 20;
            }

            if (_machine.StickyKeys is not null)
                OnOff ("sticky", "Sticky keys", p => p.StickyKeys, (p, on) => p with { StickyKeys = on });

            _showMachine = chosen => {
                foreach (var show in shows)
                    show (chosen.Over (_machine));
            };
            return top;
        }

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
            down.AccessibleName = $"{name}, less";
            down.Click += (_, _) => less ();
            var value = new Label { TextAlign = ContentAlignment.MiddleCenter };
            value.SetBounds (Label_ + 40, _top, 72, Row - 6);
            Controls.Add (value);
            var up = Choice ("+", Label_ + 116, 36);
            up.AccessibleName = $"{name}, more";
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
            foreach (var (mode, button) in Modes) {
                var chosen = mode == (settings.Appearance ?? Appearance.Dark);
                button.AccessibleName = chosen ? $"Mode: {mode}, chosen" : $"Mode: {mode}";
                Mark (button, chosen);
            }

            foreach (var (name, swatch) in Accents) {
                swatch.Chosen = name == (settings.Accent ?? Accent.Own);
                swatch.AccessibleName = $"Accent: {(name == Accent.Own ? "Tide" : char.ToUpperInvariant (name[0]) + name[1..])}{(swatch.Chosen ? ", chosen" : "")}";
                swatch.Invalidate ();
            }

            _showMachine (settings.Preferences);
            foreach (var (position, button) in Positions)
                Mark (button, position == settings.Position);
            SizeValue.Text = settings.Size.ToString (System.Globalization.CultureInfo.CurrentCulture);
            OpacityValue.Text = $"{settings.Opacity}%";
            Floating.Text = settings.Floating ? "On" : "Off";
            Floating.AccessibleName = $"Floating panel: {Floating.Text}";
            Mark (Floating, settings.Floating);
            foreach (var (does, button) in Bindings) {
                button.Text = _awaiting == does ? "Press the keys…" : settings.Keys.TryGetValue (does, out var keys) ? keys.ToString () : "None";
                button.AccessibleName = $"{Shortcuts.Name (does)}: {button.Text}";
                Mark (button, _awaiting == does);
            }
        }
    }
}
