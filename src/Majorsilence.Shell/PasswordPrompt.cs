using Majorsilence.Forms;
using Color = System.Drawing.Color;
using Point = System.Drawing.Point;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>Asks for a password so that something may be done.</summary>
    internal sealed class PasswordPrompt : Form
    {
        private const int Across = 420, Pad = 22;

        private readonly Label _prompt, _told;
        private TaskCompletionSource<string?>? _waiting;

        public PasswordPrompt (Authorization asked)
        {
            Text = "Authentication";
            KeyPreview = true;
            BackColor = Color.Transparent;
            Size = new Size (Across, 236);
            var card = new Panel ();
            card.StyleClasses.Add ("card");
            card.SetBounds (0, 0, Across, 236);

            var message = new Label { Text = TaskList.Verbatim (asked.Message), Multiline = true };
            message.SetBounds (Pad, Pad - 6, Across - 2 * Pad, 62);
            var who = new Label { Text = TaskList.Verbatim ($"Password for {asked.User}") };
            who.StyleClasses.Add ("muted");
            _prompt = who;
            _prompt.SetBounds (Pad, 86, Across - 2 * Pad, 22);
            Password = new TextBox { PasswordChar = '•', Padding = new Padding (10, 0, 10, 0) };
            Password.SetBounds (Pad, 112, Across - 2 * Pad, 36);
            _told = new Label ();
            _told.StyleClasses.Add ("muted");
            _told.SetBounds (Pad, 152, Across - 2 * Pad, 22);

            Allow = new Button { Text = "Allow" };
            Allow.StyleClasses.Add ("primary");
            Allow.SetBounds (Across - Pad - 110, 184, 110, 34);
            Allow.Click += (_, _) => Answer ();
            Cancel = new Button { Text = "Cancel" };
            Cancel.StyleClasses.Add ("action");
            Cancel.SetBounds (Across - Pad - 228, 184, 110, 34);
            Cancel.Click += (_, _) => Close ();

            foreach (var control in new Control[] { message, _prompt, Password, _told, Allow, Cancel })
                card.Controls.Add (control);
            Controls.Add (card);

            Shown += (_, _) => Password.Focus ();
            KeyDown += OnKey;
            FormClosed += (_, _) => _waiting?.TrySetResult (null);
        }

        public TextBox Password { get; }

        public Button Allow { get; }

        public Button Cancel { get; }

        /// <summary>What it has been told to say under the box.</summary>
        public string Told => _told.Text;

        /// <summary>True while it wants an answer.</summary>
        public bool Waiting => _waiting is { Task.IsCompleted: false };

        /// <summary>The next thing typed, or null if it is closed instead.</summary>
        public Task<string?> AskAsync (string prompt, bool echo)
        {
            // Plain "Password:" says less than whose it is.
            if (!prompt.StartsWith ("Password", StringComparison.OrdinalIgnoreCase))
                _prompt.Text = TaskList.Verbatim (prompt.Trim ().TrimEnd (':'));
            Password.PasswordChar = echo ? '\0' : '•';
            Password.Text = string.Empty;
            Password.Enabled = Allow.Enabled = true;
            Password.Focus ();
            _waiting = new TaskCompletionSource<string?> (TaskCreationOptions.RunContinuationsAsynchronously);
            return _waiting.Task;
        }

        public void Tell (string text) => _told.Text = TaskList.Verbatim (text);

        private void Answer ()
        {
            if (!Waiting || Password.Text.Length == 0)
                return;

            var typed = Password.Text;
            Password.Text = string.Empty;
            Password.Enabled = Allow.Enabled = false;
            Tell ("Checking...");
            _waiting!.TrySetResult (typed);
        }

        private void OnKey (object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
                Close ();
            else if (e.KeyCode == Keys.Enter && !Cancel.Focused)
                Answer ();
            else
                return;

            e.Handled = true;
            e.SuppressKeyPress = true;
        }
    }
}
