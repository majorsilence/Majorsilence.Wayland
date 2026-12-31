using Majorsilence.Forms;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell.Files
{
    /// <summary>Asks for a name, or whether to go ahead.</summary>
    internal sealed class AskWindow : Form
    {
        private const int Across = 400, Pad = 20;

        private readonly Action<string> _yes;
        private readonly Label? _wrong;

        /// <param name="yes">What the button that goes ahead says.</param>
        /// <param name="then">Given what was typed, or nothing if nothing was asked for.</param>
        /// <param name="name">What the box begins with; null for no box.</param>
        /// <param name="danger">There is no way back.</param>
        public AskWindow (string title, string question, string yes, Action<string> then, string? name = null, bool danger = false)
        {
            _yes = then;
            Text = title;
            KeyPreview = true;
            var message = new Label { Text = TaskList.Verbatim (question), Multiline = true };
            message.SetBounds (Pad, Pad - 4, Across - 2 * Pad, name is null ? 66 : 24);
            Controls.Add (message);
            var top = Pad + (name is null ? 70 : 28);
            if (name is not null) {
                Name_ = new TextBox { Text = name, Padding = new Padding (10, 0, 10, 0) };
                Name_.SetBounds (Pad, top, Across - 2 * Pad, 36);
                Controls.Add (Name_);
                _wrong = new Label ();
                _wrong.StyleClasses.Add ("muted");
                _wrong.SetBounds (Pad, top + 40, Across - 2 * Pad, 22);
                Controls.Add (_wrong);
                top += 68;
            }

            Yes = new Button { Text = yes };
            Yes.StyleClasses.Add (danger ? "danger" : "primary");
            Yes.SetBounds (Across - Pad - 130, top, 130, 34);
            Yes.Click += (_, _) => Go ();
            No = new Button { Text = "Cancel" };
            No.StyleClasses.Add ("action");
            No.SetBounds (Across - Pad - 238, top, 100, 34);
            No.Click += (_, _) => Close ();
            Controls.Add (Yes);
            Controls.Add (No);
            ClientSize = new Size (Across, top + 34 + Pad);
            Shown += (_, _) => {
                if (Name_ is null) {
                    // Not the one that cannot be undone.
                    (danger ? No : Yes).Focus ();
                    return;
                }

                Name_.Focus ();
                // The extension is seldom what is to be changed.
                Name_.Select (0, Path.GetFileNameWithoutExtension (name) is { Length: > 0 } stem ? stem.Length : name!.Length);
            };
            KeyDown += (_, e) => {
                if (e.KeyCode == Keys.Escape)
                    Close ();
                else if (e.KeyCode == Keys.Enter && !No.Focused)
                    Go ();
                else
                    return;
                e.Handled = e.SuppressKeyPress = true;
            };
        }

        public TextBox? Name_ { get; }

        public Button Yes { get; }

        public Button No { get; }

        private void Go ()
        {
            var name = Name_?.Text.Trim () ?? string.Empty;
            if (Name_ is not null && FileOperations.Wrong (name) is { } wrong) {
                _wrong!.Text = wrong;
                return;
            }

            Close ();
            _yes (name);
        }
    }
}
