using Majorsilence.Forms;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>A line of such a menu; with a <paramref name="Question"/>, it asks before it acts.</summary>
    internal sealed record MenuAction (string Text, Action Act, string? Question = null);

    /// <summary>A short menu of things to do, such as with a window from the dock.</summary>
    internal sealed class ActionMenu : Form
    {
        public const int Width_ = 232;
        private const int Row = 34, Pad = 8;

        private Button? _asking;
        private string? _asked;

        public ActionMenu (string title, IReadOnlyList<MenuAction> actions)
        {
            Text = title;
            KeyPreview = true;
            BackColor = System.Drawing.Color.Transparent;
            var card = new Panel ();
            card.StyleClasses.Add ("card");
            var top = Pad;
            foreach (var action in actions) {
                var button = new GlyphButton (Glyph.None) {
                    Text = action.Text, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding (10, 0, 0, 0)
                };
                button.StyleClasses.Add ("row");
                button.SetBounds (Pad, top, Width_ - 2 * Pad, Row - 2);
                button.Click += (_, _) => Choose (button, action);
                card.Controls.Add (button);
                Items.Add (button);
                top += Row;
            }

            Size = new Size (Width_, top + Pad);
            card.SetBounds (0, 0, Width_, top + Pad);
            Controls.Add (card);
            KeyDown += OnKey;
        }

        public List<Button> Items { get; } = new ();

        private void Choose (Button button, MenuAction action)
        {
            if (action.Question is { } question && _asking != button) {
                // The one asked before goes back to how it was.
                if (_asking is not null) {
                    _asking.Text = _asked!;
                    _asking.StyleClasses.Remove ("danger");
                }

                (_asking, _asked) = (button, action.Text);
                button.Text = question;
                button.StyleClasses.Add ("danger");
                return;
            }

            Close ();
            action.Act ();
        }

        private void OnKey (object? sender, KeyEventArgs e)
        {
            var at = Items.FindIndex (b => b.Focused);
            if (e.KeyCode == Keys.Escape)
                Close ();
            else if (e.KeyCode is Keys.Up or Keys.Down && Items.Count > 0)
                Items[(Math.Max (at, 0) + (e.KeyCode == Keys.Up ? Items.Count - 1 : 1)) % Items.Count].Focus ();
            else
                return;

            e.Handled = true;
        }
    }
}
