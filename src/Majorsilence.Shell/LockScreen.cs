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
        private readonly Label _message;
        private bool _checking;

        /// <param name="check">Says whether a password is right.</param>
        public LockScreen (Func<string, Task<bool>> check)
        {
            _check = check;
            Text = "Locked";
            BackColor = Color.FromArgb (0x11, 0x18, 0x27);
            KeyPreview = true;

            _message = new Label {
                Text = "Enter your password",
                Size = new Size (320, 28),
                ForeColor = Color.White,
                BackColor = BackColor,
                TextAlign = ContentAlignment.MiddleCenter
            };
            Password = new TextBox { Size = new Size (320, 30), PasswordChar = '*' };
            Controls.Add (_message);
            Controls.Add (Password);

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

        private void Centre ()
        {
            var (x, y) = ((ClientSize.Width - Password.Width) / 2, ClientSize.Height / 2);
            _message.Location = new Point (x, y - 40);
            Password.Location = new Point (x, y);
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
