using System.Globalization;
using Majorsilence.Forms;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>What opens from the panel's bell: the notifications that were missed, and whether to be disturbed.</summary>
    internal sealed class NotificationMenu : Form
    {
        public const int Width_ = 340;
        private const int Row = 34, Pad = 8, Entry = 52, Listed = 6;

        private readonly Panel _card = new ();
        private readonly NotificationPopups _notices;
        private readonly Action<bool> _quiet;

        /// <param name="quiet">Turns not being disturbed on or off.</param>
        public NotificationMenu (NotificationPopups notices, Action<bool> quiet)
        {
            _notices = notices;
            _quiet = quiet;
            Text = "Notifications";
            KeyPreview = true;
            BackColor = System.Drawing.Color.Transparent;
            _card.StyleClasses.Add ("card");
            Controls.Add (_card);
            Fill ();
            _notices.Changed += Refresh_;
            FormClosed += (_, _) => _notices.Changed -= Refresh_;
            KeyDown += (_, e) => {
                if (e.KeyCode == Keys.Escape)
                    Close ();
            };
        }

        /// <summary>The switch for not being disturbed.</summary>
        public Button Quiet { get; private set; } = null!;

        /// <summary>The missed ones listed, newest first. A click on one puts it away.</summary>
        public List<Button> Entries { get; } = new ();

        /// <summary>Puts them all away, while there are any.</summary>
        public Button? ClearAll { get; private set; }

        private void Refresh_ ()
        {
            if (!IsDisposed)
                Fill ();
        }

        private void Fill ()
        {
            foreach (var old in _card.Controls.ToArray ()) {
                _card.Controls.Remove (old);
                old.Dispose ();
            }

            Entries.Clear ();
            ClearAll = null;
            var top = Pad;
            Quiet = Line (_notices.Quiet ? "✓ Do not disturb" : "Do not disturb", ref top);
            Quiet.Click += (_, _) => _quiet (!_notices.Quiet);

            var missed = _notices.History;
            if (missed.Count == 0) {
                Say ("Nothing missed", "muted", Pad + 10, top + 6, Width_ - 2 * Pad - 20, 22);
                top += Row;
            }

            foreach (var (notification, at) in missed.Take (Listed)) {
                var title = notification.Summary.Length > 0 ? notification.Summary : notification.App;
                var entry = new GlyphButton (Glyph.None) {
                    AccessibleName = $"{title}. {notification.Body}"
                };
                entry.StyleClasses.Add ("row");
                entry.SetBounds (Pad, top, Width_ - 2 * Pad, Entry - 2);
                entry.Click += (_, _) => _notices.Forget (notification.Id);
                // What is written on it is part of it: a click on the words is a click on the button.
                void Write (string text, string style, int y, int x, int width)
                {
                    var label = Say (text, style, x, y, width, 20, entry);
                    label.Click += (_, _) => _notices.Forget (notification.Id);
                }

                Write (title, "heading", 5, 10, Width_ - 2 * Pad - 76);
                Write (at.ToString ("t", CultureInfo.CurrentCulture), "muted", 5, Width_ - 2 * Pad - 62, 56);
                Write (notification.Body.ReplaceLineEndings (" "), "muted", 27, 10, Width_ - 2 * Pad - 20);
                _card.Controls.Add (entry);
                Entries.Add (entry);
                top += Entry;
            }

            if (missed.Count > Listed) {
                Say (string.Create (CultureInfo.CurrentCulture, $"and {missed.Count - Listed} older"), "muted", Pad + 10, top, 200, 22);
                top += 24;
            }

            if (missed.Count > 0) {
                ClearAll = Line ("Clear all", ref top);
                ClearAll.Click += (_, _) => _notices.Clear ();
            }

            Size = new Size (Width_, top + Pad);
            _card.SetBounds (0, 0, Width_, top + Pad);
        }

        private Label Say (string text, string style, int x, int y, int width, int height, Control? within = null)
        {
            var label = new Label { UseMnemonic = false, Text = text, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
            label.StyleClasses.Add (style);
            label.SetBounds (x, y, width, height);
            (within ?? _card).Controls.Add (label);
            return label;
        }

        private GlyphButton Line (string text, ref int top)
        {
            var button = new GlyphButton (Glyph.None) { Text = text, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding (10, 0, 0, 0) };
            button.StyleClasses.Add ("row");
            button.SetBounds (Pad, top, Width_ - 2 * Pad, Row - 2);
            _card.Controls.Add (button);
            top += Row;
            return button;
        }
    }
}
