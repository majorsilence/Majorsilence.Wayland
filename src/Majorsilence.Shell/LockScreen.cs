using System.Diagnostics;
using System.Globalization;
using Majorsilence.Forms;
using Color = System.Drawing.Color;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>What covers a screen while the session is locked: a box for the password.</summary>
    internal sealed class LockScreen : Form
    {
        private const int Gap = 8;
        private const string Prompt = "Enter your password", ShutDownText = "Shut down";
        // Not left asking for whoever next touches the keyboard.
        private static readonly TimeSpan AskFor = TimeSpan.FromSeconds (10);
        private readonly Func<string, Task<bool>> _check;
        private readonly Label _message, _time, _date;
        private readonly Func<uint, bool, string?>? _label;
        private bool _checking;
        private long _asked;

        /// <param name="check">Says whether a password is right.</param>
        /// <param name="label">
        /// What a key types, with or without Shift. Without it there is no on-screen keyboard.
        /// </param>
        public LockScreen (Func<string, Task<bool>> check, Func<uint, bool, string?>? label = null)
        {
            _check = check;
            _label = label;
            Text = "Locked";
            Look.Apply ();
            KeyPreview = true;

            var sky = new Scenery { Dock = DockStyle.Fill };
            _time = new Label { Size = new Size (420, 104), TextAlign = ContentAlignment.MiddleCenter };
            _time.StyleClasses.Add ("hero");
            _date = new Label { Size = new Size (420, 30), TextAlign = ContentAlignment.MiddleCenter };
            _date.StyleClasses.Add ("date");
            _message = new Label { Text = Prompt, Size = new Size (420, 28), TextAlign = ContentAlignment.MiddleCenter };
            _message.StyleClasses.Add ("muted");
            Password = new TextBox { Size = new Size (280, 36), PasswordChar = '•', TextAlign = HorizontalAlignment.Center,
                Padding = new Padding (12, 0, 12, 0) };
            foreach (var control in new Control[] { _time, _date, _message, Password }) {
                control.BackColor = Color.Transparent;
                sky.Controls.Add (control);
            }

            Password.ResetBackColor ();
            if (label is not null) {
                KeyboardToggle = new GlyphButton (Glyph.Keyboard) { AccessibleName = "On-screen keyboard", Size = new Size (44, 34) };
                KeyboardToggle.Click += (_, _) => ToggleKeyboard ();
                sky.Controls.Add (KeyboardToggle);
                Keyboard = new KeyBoard { Visible = false };
                Keyboard.Typed += Typed;
                Keyboard.Hidden += ToggleKeyboard;
                sky.Controls.Add (Keyboard);
            }

            SwitchUser = Extra (sky, Glyph.User, "Switch user");
            ShutDown = Extra (sky, Glyph.Power, ShutDownText);

            Controls.Add (sky);

            var clock = new Majorsilence.Forms.Timer { Interval = 1000 };
            clock.Tick += (_, _) => {
                Tell ();
                if (_asked != 0 && Stopwatch.GetElapsedTime (_asked) >= AskFor)
                    StopAsking ();
            };
            clock.Start ();
            FormClosed += (_, _) => clock.Dispose ();
            Tell ();

            SizeChanged += (_, _) => Centre ();
            Shown += (_, _) => {
                Centre ();
                Password.Focus ();
            };
            Password.GotFocus += (_, _) => StopAsking ();
            KeyDown += OnKey;
            // Nothing closes a lock screen but the right password, on this monitor or another.
            FormClosing += (_, e) => e.Cancel = !Accepted && !Released;
        }

        public TextBox Password { get; }

        /// <summary>Shows and hides the on-screen keyboard.</summary>
        public Button? KeyboardToggle { get; }

        public KeyBoard? Keyboard { get; }

        /// <summary>Goes to the login screen, leaving this session locked. Hidden until offered.</summary>
        public Button SwitchUser { get; }

        /// <summary>Asks to be chosen a second time. Hidden until offered.</summary>
        public Button ShutDown { get; }

        /// <summary>What it is telling the user.</summary>
        public string Message => _message.Text;

        /// <summary>True once the right password has been given.</summary>
        public bool Accepted { get; private set; }

        /// <summary>It is no longer needed: the password was given on another monitor, or there is no lock after all.</summary>
        public bool Released { get; set; }

        /// <summary>The right password has been given.</summary>
        public event Action? Unlocked;

        /// <summary>Shows a button for each thing that can be done without the password.</summary>
        public void Offer (LockActions actions)
        {
            if (actions.SwitchUser is { } switchUser && !SwitchUser.Visible) {
                SwitchUser.Visible = true;
                SwitchUser.Click += async (_, _) => {
                    Password.Focus ();
                    await Do (switchUser, "Going to the login screen...", Prompt);
                };
            }

            if (actions.ShutDown is { } shutDown && !ShutDown.Visible) {
                ShutDown.Visible = true;
                ShutDown.Click += async (_, _) => {
                    if (_asked == 0) {
                        _asked = Stopwatch.GetTimestamp ();
                        ShutDown.Text = "Shut down now?";
                        ShutDown.StyleClasses.Add ("danger");
                        _message.Text = "Work that is not saved will be lost";
                        return;
                    }

                    StopAsking ();
                    await Do (shutDown, "Shutting down...", "Shutting down...");
                };
            }

            Centre ();
        }

        private static GlyphButton Extra (Scenery sky, Glyph glyph, string text)
        {
            var button = new GlyphButton (glyph) { Text = text, Size = new Size (150, 34), TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding (40, 0, 0, 0), Visible = false };
            sky.Controls.Add (button);
            return button;
        }

        private async Task Do (Func<Task<string?>> act, string doing, string done)
        {
            _message.Text = doing;
            _message.Text = await act () ?? done;
        }

        private void StopAsking ()
        {
            if (_asked == 0)
                return;

            _asked = 0;
            ShutDown.Text = ShutDownText;
            ShutDown.StyleClasses.Remove ("danger");
            _message.Text = Prompt;
            Password.Focus ();
        }

        private void Tell ()
        {
            _time.Text = DateTime.Now.ToString ("HH:mm", CultureInfo.CurrentCulture);
            _date.Text = DateTime.Now.ToString ("dddd d MMMM", CultureInfo.CurrentCulture);
        }

        private void Centre ()
        {
            // Everything moves up to stay clear of the keyboard.
            var below = Keyboard is { Visible: true } ? KeyBoard.Height_ + 2 * Gap : 0;
            // But the clock is never pushed off the top.
            var (x, y) = (ClientSize.Width / 2, Math.Max (190, (ClientSize.Height - below) / 2));
            _time.Location = new Point (x - _time.Width / 2, y - 190);
            _date.Location = new Point (x - _date.Width / 2, y - 84);
            Password.Location = new Point (x - Password.Width / 2, y + 20);
            _message.Location = new Point (x - _message.Width / 2, y + 66);
            if (KeyboardToggle is { } toggle)
                toggle.Location = new Point (x - toggle.Width / 2, y + 104);
            // Either side of the keyboard's button.
            SwitchUser.Location = new Point (x - 22 - Gap - SwitchUser.Width, y + 104);
            ShutDown.Location = new Point (x + 22 + Gap, y + 104);
            if (Keyboard is { } keyboard)
                keyboard.Location = new Point (x - keyboard.Width / 2, ClientSize.Height - KeyBoard.Height_ - Gap);
        }

        private void ToggleKeyboard ()
        {
            var keyboard = Keyboard!;
            // Read when asked for: the layout may have been changed since the screen locked.
            keyboard.Label (KeyBoard.Characters.ToDictionary (code => code,
                code => (_label! (code, false) ?? string.Empty, _label (code, true) ?? string.Empty)));
            keyboard.Visible = !keyboard.Visible;
            Centre ();
            Password.Focus ();
        }

        // Straight into the box: there is nothing else here to type into.
        private async void Typed (uint code, uint modifiers)
        {
            const uint Escape = 1, Backspace = 14, Enter = 28, Space = 57, Shift = 1;
            Password.Focus ();
            if (code == Escape)
                Password.Text = string.Empty;
            else if (code == Backspace)
                Password.Text = Password.Text.Length > 0 ? Password.Text[..^1] : string.Empty;
            else if (code == Enter)
                await Try ();
            else if (code == Space)
                Password.Text += " ";
            else if (KeyBoard.Characters.Contains (code))
                Password.Text += _label! (code, (modifiers & Shift) != 0);
        }

        private async void OnKey (object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) {
                Password.Text = string.Empty;
                StopAsking ();
            } else if (e.KeyCode == Keys.Enter && !SwitchUser.Focused && !ShutDown.Focused) {
                e.Handled = true;
                e.SuppressKeyPress = true;
                await Try ();
            }
        }

        private async Task Try ()
        {
            if (_checking || Password.Text.Length == 0)
                return;

            _checking = true;
            var password = Password.Text;
            Password.Text = string.Empty;
            _message.Text = "Checking...";
            bool right;
            try {
                right = await _check (password);
            } catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or IOException) {
                Console.Error.WriteLine ($"Could not check the password: {ex.Message}");
                right = false;
            }

            _checking = false;
            if (right) {
                Accepted = true;
                Unlocked?.Invoke ();
            } else {
                _message.Text = "That is not it. Try again";
            }
        }
    }
}
