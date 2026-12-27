using Majorsilence.Forms;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>A tray icon's menu, drawn by us from what its program says is in it.</summary>
    internal sealed class TrayMenu : Form
    {
        public const int Width_ = 260;
        private const int Row = 32, Rule = 9, Pad = 8;

        private readonly Panel _card = new ();
        private readonly ITray _tray;
        // Ours, after the program's own lines.
        private const int Quit = -1, ForceQuit = -2, Own = -3;

        public TrayMenu (ITray tray, TrayItem item, IReadOnlyList<TrayEntry> entries)
        {
            // Ours go under whatever it offers; one that only draws its own menu gets a line that asks for it.
            if (item.Quits)
                entries = [
                    .. entries.Count > 0 ? entries : [new (Own, "Open its menu")],
                    new (0, string.Empty, Separator: true), new (Quit, "Close"), new (ForceQuit, "Force close")
                ];
            _tray = tray;
            Tray = item;
            Text = item.Title;
            KeyPreview = true;
            BackColor = System.Drawing.Color.Transparent;
            _card.StyleClasses.Add ("card");
            Controls.Add (_card);
            Fill (entries);
            KeyDown += OnKey;
            Shown += (_, _) => Items.FirstOrDefault (b => b.Enabled)?.Focus ();
        }

        public TrayItem Tray { get; }

        /// <summary>The lines that can be chosen, top first.</summary>
        public List<Button> Items { get; } = new ();

        private void Fill (IReadOnlyList<TrayEntry> entries)
        {
            foreach (var old in _card.Controls.ToArray ()) {
                _card.Controls.Remove (old);
                old.Dispose ();
            }

            Items.Clear ();
            var top = Pad;
            foreach (var entry in entries) {
                if (entry.Separator) {
                    var rule = new Panel ();
                    rule.StyleClasses.Add ("rule");
                    rule.SetBounds (Pad * 2, top + Rule / 2, Width_ - 4 * Pad, 1);
                    _card.Controls.Add (rule);
                    top += Rule;
                    continue;
                }

                var text = (entry.Checked ? "✓ " : string.Empty) + entry.Label + (entry.Submenu ? "  ›" : string.Empty);
                var button = new GlyphButton (Glyph.None) {
                    Text = TaskList.Verbatim (text), Enabled = entry.Enabled, AutoEllipsis = true,
                    TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding (10, 0, 0, 0)
                };
                button.StyleClasses.Add ("row");
                button.SetBounds (Pad, top, Width_ - 2 * Pad, Row - 2);
                button.Click += async (_, _) => {
                    // What cannot be undone is asked about first.
                    if (entry.Id == ForceQuit && !button.StyleClasses.Contains ("danger")) {
                        button.Text = "Unsaved work is lost. Close?";
                        button.StyleClasses.Add ("danger");
                        return;
                    }

                    if (entry.Id is Quit or ForceQuit) {
                        Close ();
                        await _tray.QuitAsync (Tray, entry.Id == ForceQuit);
                        return;
                    }

                    if (entry.Id == Own) {
                        Close ();
                        _tray.ContextMenu (Tray);
                        return;
                    }

                    if (entry.Submenu) {
                        // The lines under it take the menu's place.
                        var under = await _tray.MenuAsync (Tray, entry.Id);
                        if (!IsDisposed && under.Count > 0)
                            Fill (under);
                        return;
                    }

                    Close ();
                    _tray.Choose (Tray, entry.Id);
                };
                _card.Controls.Add (button);
                Items.Add (button);
                top += Row;
            }

            Size = new Size (Width_, top + Pad);
            _card.SetBounds (0, 0, Width_, top + Pad);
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
