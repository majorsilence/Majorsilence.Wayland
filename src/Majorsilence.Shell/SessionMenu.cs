using Majorsilence.Forms;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>What the desktop can do about the session; what is null is not offered.</summary>
    internal sealed record SessionActions (
        Action? Lock = null, Action? Sleep = null, Action? LogOut = null, Action? Restart = null, Action? ShutDown = null,
        Action? Settings = null)
    {
        public bool Any => Settings is not null || Lock is not null || Sleep is not null || LogOut is not null || Restart is not null || ShutDown is not null;
    }

    /// <summary>
    /// The menu under the panel's power button. What ends the session asks to be chosen a second time.
    /// </summary>
    internal sealed class SessionMenu : Form
    {
        private const int Width_ = 232, Row = 38, Pad = 8;

        private Button? _asking;
        private string? _asked;

        public SessionMenu (SessionActions actions)
        {
            Text = "Session";
            KeyPreview = true;
            BackColor = System.Drawing.Color.Transparent;

            var card = new Panel ();
            card.StyleClasses.Add ("card");
            var top = Pad;
            Offer (card, "Settings", Glyph.Settings, actions.Settings, null, ref top);
            Offer (card, "Lock", Glyph.Lock, actions.Lock, null, ref top);
            Offer (card, "Sleep", Glyph.Sleep, actions.Sleep, null, ref top);
            Offer (card, "Log out", Glyph.LogOut, actions.LogOut, "Log out now?", ref top);
            Offer (card, "Restart", Glyph.Restart, actions.Restart, "Restart now?", ref top);
            Offer (card, "Shut down", Glyph.Power, actions.ShutDown, "Shut down now?", ref top);

            Size = new Size (Width_, top + Pad);
            card.SetBounds (0, 0, Width_, top + Pad);
            Controls.Add (card);
            KeyDown += OnKey;
            Shown += (_, _) => Items.FirstOrDefault ()?.Focus ();
        }

        /// <summary>The choices, top first.</summary>
        public List<Button> Items { get; } = new ();

        private void Offer (Panel card, string text, Glyph glyph, Action? act, string? question, ref int top)
        {
            if (act is null)
                return;

            var button = new GlyphButton (glyph) { Text = text, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding (40, 0, 0, 0) };
            button.StyleClasses.Add ("row");
            button.SetBounds (Pad, top, Width_ - 2 * Pad, Row - 4);
            button.Click += (_, _) => {
                if (question is not null && _asking != button) {
                    // The one asked before goes back to how it was.
                    if (_asking is not null) {
                        _asking.Text = _asked!;
                        _asking.StyleClasses.Remove ("danger");
                    }

                    (_asking, _asked) = (button, text);
                    button.Text = question;
                    button.StyleClasses.Add ("danger");
                    return;
                }

                Close ();
                act ();
            };
            card.Controls.Add (button);
            Items.Add (button);
            top += Row;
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
