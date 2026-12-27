using Majorsilence.Forms;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>The bubble that says what an icon in the dock is, while the pointer is over it.</summary>
    internal sealed class DockTip : Form
    {
        private const int Narrowest = 90, Widest = 360, Line = 20, Pad = 10;
        // Near enough, per character, to size the bubble by: what does not fit ends in an ellipsis.
        private const double Character = 7.6;

        public DockTip (string application, string title)
        {
            Heading = application.Length > 0 ? application : title;
            Detail = title == Heading ? string.Empty : title;
            Text = Heading;
            BackColor = System.Drawing.Color.Transparent;

            var width = (int) Math.Clamp (Math.Max (Heading.Length, Detail.Length) * Character + 2 * Pad + 4, Narrowest, Widest);
            var height = (Detail.Length > 0 ? 2 : 1) * Line + Pad;
            var card = new Panel ();
            card.StyleClasses.Add ("card");
            card.SetBounds (0, 0, width, height);
            Add (card, Heading, "heading", Pad / 2, width);
            if (Detail.Length > 0)
                Add (card, Detail, "muted", Pad / 2 + Line, width);
            Controls.Add (card);
            Size = new Size (width, height);
        }

        public string Heading { get; }

        public string Detail { get; }

        private static void Add (Panel card, string text, string style, int top, int width)
        {
            var label = new Label { Text = TaskList.Verbatim (text), AutoEllipsis = true, TextAlign = ContentAlignment.MiddleCenter };
            label.StyleClasses.Add (style);
            label.SetBounds (Pad, top, width - 2 * Pad, Line);
            card.Controls.Add (label);
        }
    }
}
