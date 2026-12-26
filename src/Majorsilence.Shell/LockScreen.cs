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
        private readonly Func<string, Task<bool>> _check;
        private readonly Label _message, _time, _date;
        private bool _checking;

        /// <param name="check">Says whether a password is right.</param>
        public LockScreen (Func<string, Task<bool>> check)
        {
            _check = check;
            Text = "Locked";
            Look.Apply ();
            KeyPreview = true;

            var sky = new Scenery { Dock = DockStyle.Fill };
            _time = new Label { Size = new Size (420, 104), TextAlign = ContentAlignment.MiddleCenter };
            _time.StyleClasses.Add ("hero");
            _date = new Label { Size = new Size (420, 30), TextAlign = ContentAlignment.MiddleCenter };
            _date.StyleClasses.Add ("date");
            _message = new Label { Text = "Enter your password", Size = new Size (320, 28), TextAlign = ContentAlignment.MiddleCenter };
            _message.StyleClasses.Add ("muted");
            Password = new TextBox { Size = new Size (280, 36), PasswordChar = '•', TextAlign = HorizontalAlignment.Center,
                Padding = new Padding (12, 0, 12, 0) };
            foreach (var control in new Control[] { _time, _date, _message, Password }) {
                control.BackColor = Color.Transparent;
                sky.Controls.Add (control);
            }

            Password.ResetBackColor ();
            Controls.Add (sky);

            var clock = new Majorsilence.Forms.Timer { Interval = 1000 };
            clock.Tick += (_, _) => Tell ();
            clock.Start ();
            FormClosed += (_, _) => clock.Dispose ();
            Tell ();

            SizeChanged += (_, _) => Centre ();
            Shown += (_, _) => {
                Centre ();
                Password.Focus ();
            };
            KeyDown += OnKey;
            // Nothing closes a lock screen but the right password.
            FormClosing += (_, e) => e.Cancel = !Accepted;
        }

        public TextBox Password { get; }

        /// <summary>What it is telling the user.</summary>
        public string Message => _message.Text;

        /// <summary>True once the right password has been given.</summary>
        public bool Accepted { get; private set; }

        /// <summary>The right password has been given.</summary>
        public event Action? Unlocked;

        private void Tell ()
        {
            _time.Text = DateTime.Now.ToString ("HH:mm", CultureInfo.CurrentCulture);
            _date.Text = DateTime.Now.ToString ("dddd d MMMM", CultureInfo.CurrentCulture);
        }

        private void Centre ()
        {
            var (x, y) = (ClientSize.Width / 2, ClientSize.Height / 2);
            _time.Location = new Point (x - _time.Width / 2, y - 190);
            _date.Location = new Point (x - _date.Width / 2, y - 84);
            Password.Location = new Point (x - Password.Width / 2, y + 20);
            _message.Location = new Point (x - _message.Width / 2, y + 66);
        }

        private async void OnKey (object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) {
                Password.Text = string.Empty;
            } else if (e.KeyCode == Keys.Enter) {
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
