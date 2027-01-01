using System.Globalization;
using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;
using Color = System.Drawing.Color;
using RectangleF = System.Drawing.RectangleF;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>A list of applications, narrowed by typing: Enter starts one, Escape closes.</summary>
    internal sealed class Launcher : Form
    {
        private static readonly Color[] Tints = [
            Color.FromArgb (0x6f, 0xd3, 0xc1), Color.FromArgb (0x8f, 0xb8, 0xf5), Color.FromArgb (0xc3, 0xa8, 0xf0),
            Color.FromArgb (0xf0, 0xa3, 0x4a), Color.FromArgb (0xee, 0x9a, 0xb0), Color.FromArgb (0xb5, 0xd5, 0x7a)
        ];

        private readonly IReadOnlyList<DesktopEntry> _all;
        private readonly Action<DesktopEntry> _start;

        public Launcher (IReadOnlyList<DesktopEntry> applications, Action<DesktopEntry> start)
        {
            _all = applications;
            _start = start;
            Text = "Applications";
            Size = new Size (360, 440);
            KeyPreview = true;
            BackColor = System.Drawing.Color.Transparent;

            var card = new Panel ();
            card.StyleClasses.Add ("card");
            card.SetBounds (0, 0, 360, 440);
            Search = new TextBox {
                Placeholder = "Search applications", AccessibleName = "Search applications", Padding = new Padding (12, 0, 12, 0)
            };
            Search.SetBounds (12, 12, 336, 34);
            List = new ListBox { ItemHeight = 48, DrawMode = DrawMode.OwnerDrawFixed, AccessibleName = "Applications" };
            List.DrawItem += DrawApplication;
            List.SetBounds (8, 56, 344, 374);
            card.Controls.Add (List);
            card.Controls.Add (Search);
            Controls.Add (card);

            Search.TextChanged += (_, _) => Filter ();
            List.DoubleClick += (_, _) => Choose ();
            KeyDown += OnKey;
            Shown += (_, _) => Search.Focus ();
            Filter ();
        }

        public TextBox Search { get; }

        public ListBox List { get; }

        private void Filter ()
        {
            var wanted = Search.Text.Trim ();
            List.Items.Clear ();
            // Names that begin with what was typed come first.
            foreach (var entry in _all.Where (e => e.Name.Contains (wanted, StringComparison.CurrentCultureIgnoreCase))
                    .OrderBy (e => !e.Name.StartsWith (wanted, StringComparison.CurrentCultureIgnoreCase)))
                List.Items.Add (entry);
            if (List.Items.Count > 0)
                List.SelectedIndex = 0;
        }

        private void OnKey (object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
                Close ();
            else if (e.KeyCode == Keys.Enter)
                Choose ();
            else if (e.KeyCode is Keys.Up or Keys.Down && List.Items.Count > 0)
                List.SelectedIndex = Math.Clamp (List.SelectedIndex + (e.KeyCode == Keys.Up ? -1 : 1), 0, List.Items.Count - 1);
            else
                return;

            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        // A row: a tile with the name's first letter, then the name with what it is for under it. What is drawn here is in screen pixels.
        private void DrawApplication (object? sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= List.Items.Count || List.Items[e.Index] is not DesktopEntry entry)
                return;

            var graphics = e.Graphics;
            var state = graphics.Save ();
            var s = (float)List.Scaling;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var (x, y, width, height) = (e.Bounds.X / s, e.Bounds.Y / s, e.Bounds.Width / s, e.Bounds.Height / s);
            graphics.ScaleTransform (s, s);

            if ((e.State & DrawItemState.Selected) != 0) {
                using var raised = new SolidBrush (Palette.Current.Raised);
                Shapes.FillRounded (graphics, raised, x + 2, y + 1, width - 4, height - 2, 9);
            }

            // The same application keeps the same colour.
            var tint = Tints[entry.Name.Sum (c => c) % Tints.Length];
            using (var tile = new SolidBrush (tint))
                Shapes.FillRounded (graphics, tile, x + 10, y + (height - 26) / 2, 26, 26, 8);

            using var font = new Majorsilence.Forms.Drawing.Font (List.Font.FontFamily, 10);
            using var letter = new SolidBrush (Color.FromArgb (0x0c, 0x1a, 0x1a));
            using var words = new SolidBrush (Palette.Current.Words);
            using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
            using var left = new StringFormat { LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter };
            var first = entry.Name.Length > 0 ? StringInfo.GetNextTextElement (entry.Name).ToUpper (CultureInfo.CurrentCulture) : string.Empty;
            graphics.DrawString (first, font, letter, new RectangleF (x + 10, y + (height - 26) / 2, 26, 26), middle);
            if (entry.Description.Length == 0) {
                graphics.DrawString (entry.Name, font, words, new RectangleF (x + 48, y, width - 54, height), left);
            } else {
                using var small = new Majorsilence.Forms.Drawing.Font (List.Font.FontFamily, 8.5f);
                using var faint = new SolidBrush (Palette.Current.Faint);
                graphics.DrawString (entry.Name, font, words, new RectangleF (x + 48, y + 5, width - 54, 20), left);
                graphics.DrawString (entry.Description, small, faint, new RectangleF (x + 48, y + 25, width - 54, 17), left);
            }

            graphics.Restore (state);
        }

        private void Choose ()
        {
            if (List.SelectedItem is not DesktopEntry entry)
                return;

            Close ();
            _start (entry);
        }
    }
}
