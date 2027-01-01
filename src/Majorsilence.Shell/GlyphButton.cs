using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell
{
    /// <summary>The pictures on the desktop's buttons, drawn rather than loaded.</summary>
    internal enum Glyph { None, Applications, Power, Lock, Sleep, LogOut, Restart, Close, Settings, Speaker, Wifi, Bluetooth, Bell, Keyboard, User, Back, Forward, Up, List, NewFolder, More, Find }

    /// <summary>
    /// A button with something drawn on it: a picture, in its middle if it has no text and otherwise before it,
    /// or the mark of the window in front.
    /// </summary>
    internal class GlyphButton : Button
    {
        private const float Picture = 16;

        public GlyphButton (Glyph glyph) => Glyph = glyph;

        public Glyph Glyph { get; }

        /// <summary>How much of the picture to light: waves of the speaker, arcs of the Wi-Fi fan; 0 to 3.</summary>
        public int Level { get; set; } = 3;

        /// <summary>Struck through: muted, or switched off.</summary>
        public bool Struck { get; set; }

        protected override void OnPaint (PaintEventArgs e)
        {
            base.OnPaint (e);
            var graphics = e.Graphics;
            var state = graphics.Save ();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            // The window in front is marked under its name.
            if (CssClass.Contains ("chip", StringComparison.Ordinal) && CssClass.Contains ("current", StringComparison.Ordinal)) {
                using var mark = new SolidBrush (Palette.Current.Mark);
                Shapes.FillRounded (graphics, mark, (Width - 12) / 2f, Height - 3, 12, 3, 1.5f);
            }

            if (Glyph != Glyph.None) {
                var x = Text.Length == 0 ? (Width - Picture) / 2 : 12;
                // The same colour as the words, whatever state the button is in.
                var colour = CurrentStyle.GetForegroundColor ();
                Draw (graphics, Glyph, x, (Height - Picture) / 2, Enabled ? colour : Color.FromArgb (80, colour), Level, Struck);
            }

            graphics.Restore (state);
        }

        // In a box 16 across.
        private static void Draw (Graphics graphics, Glyph glyph, float x, float y, Color colour, int level, bool struck)
        {
            using var pen = new Pen (colour, 1.6f);
            using var brush = new SolidBrush (colour);
            switch (glyph) {
                case Glyph.Applications:
                    for (var i = 0; i < 3; i++)
                        for (var j = 0; j < 3; j++)
                            graphics.FillEllipse (brush, x + 1 + i * 5.5f, y + 1 + j * 5.5f, 3, 3);
                    break;
                case Glyph.Power:
                    graphics.DrawArc (pen, x + 2, y + 3, 12, 12, -60, 300);
                    graphics.DrawLine (pen, x + 8, y + 1, x + 8, y + 8);
                    break;
                case Glyph.Lock:
                    graphics.DrawArc (pen, x + 4.5f, y + 1, 7, 9, 180, 180);
                    graphics.DrawRectangle (pen, x + 3, y + 7, 10, 8);
                    break;
                case Glyph.Sleep:
                    graphics.DrawArc (pen, x + 2, y + 2, 12, 12, 30, 260);
                    graphics.DrawArc (pen, x + 6, y - 1, 11, 11, 80, 115);
                    break;
                case Glyph.LogOut:
                    graphics.DrawLine (pen, x + 2, y + 2, x + 8, y + 2);
                    graphics.DrawLine (pen, x + 2, y + 2, x + 2, y + 14);
                    graphics.DrawLine (pen, x + 2, y + 14, x + 8, y + 14);
                    graphics.DrawLine (pen, x + 6, y + 8, x + 15, y + 8);
                    graphics.DrawLine (pen, x + 11.5f, y + 4.5f, x + 15, y + 8);
                    graphics.DrawLine (pen, x + 11.5f, y + 11.5f, x + 15, y + 8);
                    break;
                case Glyph.Restart:
                    graphics.DrawArc (pen, x + 2, y + 2, 12, 12, 0, 290);
                    graphics.DrawLine (pen, x + 14, y + 2, x + 14, y + 6.5f);
                    graphics.DrawLine (pen, x + 9.5f, y + 6.5f, x + 14, y + 6.5f);
                    break;
                case Glyph.Settings:
                    graphics.DrawEllipse (pen, x + 4.5f, y + 4.5f, 7, 7);
                    for (var i = 0; i < 8; i++) {
                        var (sin, cos) = MathF.SinCos (i * MathF.PI / 4);
                        graphics.DrawLine (pen, x + 8 + 4.5f * cos, y + 8 + 4.5f * sin, x + 8 + 7 * cos, y + 8 + 7 * sin);
                    }

                    break;
                case Glyph.Speaker:
                    graphics.FillRectangle (brush, x + 1, y + 5.5f, 3, 5);
                    for (var i = 0; i < 5; i++)
                        graphics.DrawLine (pen, x + 4 + i, y + 5.5f - i, x + 4 + i, y + 10.5f + i);
                    for (var i = 0; i < (struck ? 0 : level); i++)
                        graphics.DrawArc (pen, x + 7 - i * 2.5f, y + 5 - i * 2.5f, 5 + i * 5, 6 + i * 5, -40, 80);
                    break;
                case Glyph.Wifi: {
                    using var faint = new Pen (Color.FromArgb (colour.A / 3, colour), 1.6f);
                    graphics.FillEllipse (brush, x + 6.5f, y + 11.5f, 3, 3);
                    for (var i = 1; i <= 3; i++)
                        graphics.DrawArc (i <= level && !struck ? pen : faint, x + 8 - i * 3.5f, y + 13 - i * 3.5f, i * 7, i * 7, 225, 90);
                    break;
                }
                case Glyph.Bell:
                    graphics.DrawArc (pen, x + 3.5f, y + 2, 9, 9, 180, 180);
                    graphics.DrawLine (pen, x + 3.5f, y + 6.5f, x + 3.5f, y + 10);
                    graphics.DrawLine (pen, x + 12.5f, y + 6.5f, x + 12.5f, y + 10);
                    graphics.DrawLine (pen, x + 3.5f, y + 10, x + 2, y + 12);
                    graphics.DrawLine (pen, x + 12.5f, y + 10, x + 14, y + 12);
                    graphics.DrawLine (pen, x + 2, y + 12, x + 14, y + 12);
                    graphics.DrawArc (pen, x + 6, y + 11.5f, 4, 4, 20, 140);
                    // Silenced, or with something missed.
                    if (struck)
                        graphics.DrawLine (pen, x + 2, y + 2, x + 14, y + 14);
                    if (level > 0) {
                        using var dot = new SolidBrush (Palette.Current.Mark);
                        graphics.FillEllipse (dot, x + 10, y, 6, 6);
                    }

                    break;
                case Glyph.User:
                    graphics.DrawEllipse (pen, x + 5, y + 1.5f, 6, 6);
                    graphics.DrawArc (pen, x + 2, y + 10, 12, 10, 180, 180);
                    break;
                case Glyph.Keyboard:
                    graphics.DrawRectangle (pen, x + 1, y + 4, 14, 9);
                    for (var i = 0; i < 4; i++)
                        graphics.FillRectangle (brush, x + 3.5f + i * 2.7f, y + 6, 1.6f, 1.6f);
                    graphics.DrawLine (pen, x + 4.5f, y + 10.5f, x + 11.5f, y + 10.5f);
                    break;
                case Glyph.Bluetooth:
                    graphics.DrawLine (pen, x + 8, y + 1, x + 8, y + 15);
                    graphics.DrawLine (pen, x + 8, y + 1, x + 12, y + 4.5f);
                    graphics.DrawLine (pen, x + 12, y + 4.5f, x + 4, y + 11.5f);
                    graphics.DrawLine (pen, x + 4, y + 4.5f, x + 12, y + 11.5f);
                    graphics.DrawLine (pen, x + 12, y + 11.5f, x + 8, y + 15);
                    break;
                case Glyph.Back:
                    graphics.DrawLine (pen, x + 10, y + 3, x + 5, y + 8);
                    graphics.DrawLine (pen, x + 5, y + 8, x + 10, y + 13);
                    break;
                case Glyph.Forward:
                    graphics.DrawLine (pen, x + 6, y + 3, x + 11, y + 8);
                    graphics.DrawLine (pen, x + 11, y + 8, x + 6, y + 13);
                    break;
                case Glyph.Up:
                    graphics.DrawLine (pen, x + 8, y + 3, x + 8, y + 14);
                    graphics.DrawLine (pen, x + 3.5f, y + 7.5f, x + 8, y + 3);
                    graphics.DrawLine (pen, x + 12.5f, y + 7.5f, x + 8, y + 3);
                    break;
                case Glyph.List:
                    for (var i = 0; i < 3; i++) {
                        graphics.FillEllipse (brush, x + 1, y + 2.5f + i * 4.5f, 2.4f, 2.4f);
                        graphics.DrawLine (pen, x + 5.5f, y + 3.7f + i * 4.5f, x + 15, y + 3.7f + i * 4.5f);
                    }

                    break;
                case Glyph.NewFolder:
                    graphics.DrawLine (pen, x + 1, y + 13, x + 1, y + 3);
                    graphics.DrawLine (pen, x + 1, y + 3, x + 6, y + 3);
                    graphics.DrawLine (pen, x + 6, y + 3, x + 7.5f, y + 5);
                    graphics.DrawLine (pen, x + 7.5f, y + 5, x + 15, y + 5);
                    graphics.DrawLine (pen, x + 15, y + 5, x + 15, y + 13);
                    graphics.DrawLine (pen, x + 15, y + 13, x + 1, y + 13);
                    graphics.DrawLine (pen, x + 8, y + 6.8f, x + 8, y + 11.4f);
                    graphics.DrawLine (pen, x + 5.7f, y + 9.1f, x + 10.3f, y + 9.1f);
                    break;
                case Glyph.Find:
                    graphics.DrawEllipse (pen, x + 1.5f, y + 1.5f, 9, 9);
                    graphics.DrawLine (pen, x + 9.3f, y + 9.3f, x + 14.5f, y + 14.5f);
                    break;
                case Glyph.More:
                    for (var i = 0; i < 3; i++)
                        graphics.FillEllipse (brush, x + 6.7f, y + 2 + i * 4.8f, 2.6f, 2.6f);
                    break;
                case Glyph.Close:
                    graphics.DrawLine (pen, x + 4, y + 4, x + 12, y + 12);
                    graphics.DrawLine (pen, x + 12, y + 4, x + 4, y + 12);
                    break;
            }

            if (struck)
                graphics.DrawLine (pen, x + 1, y + 1, x + 15, y + 15);
        }
    }
}
