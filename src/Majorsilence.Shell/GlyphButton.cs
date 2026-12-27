using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell
{
    /// <summary>The pictures on the desktop's buttons, drawn rather than loaded.</summary>
    internal enum Glyph { None, Applications, Power, Lock, Sleep, LogOut, Restart, Close, Settings }

    /// <summary>
    /// A button with something drawn on it: a picture, in its middle if it has no text and otherwise before it,
    /// or the mark of the window in front.
    /// </summary>
    internal class GlyphButton : Button
    {
        private const float Picture = 16;

        public GlyphButton (Glyph glyph) => Glyph = glyph;

        public Glyph Glyph { get; }

        protected override void OnPaint (PaintEventArgs e)
        {
            base.OnPaint (e);
            var graphics = e.Graphics;
            var state = graphics.Save ();
            // Painting is in the screen's own pixels; this draws in the desktop's.
            graphics.ScaleTransform ((float)Scaling, (float)Scaling);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            // The window in front is marked under its name.
            if (CssClass.Contains ("chip", StringComparison.Ordinal) && CssClass.Contains ("current", StringComparison.Ordinal)) {
                using var mark = new SolidBrush (Color.FromArgb (0x6f, 0xd3, 0xc1));
                Shapes.FillRounded (graphics, mark, (Width - 18) / 2f, Height - 4, 18, 3, 1.5f);
            }

            if (Glyph != Glyph.None) {
                var x = Text.Length == 0 ? (Width - Picture) / 2 : 12;
                // The same colour as the words, whatever state the button is in.
                Draw (graphics, Glyph, x, (Height - Picture) / 2, CurrentStyle.GetForegroundColor ());
            }

            graphics.Restore (state);
        }

        // In a box 16 across.
        private static void Draw (Graphics graphics, Glyph glyph, float x, float y, Color colour)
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
                case Glyph.Close:
                    graphics.DrawLine (pen, x + 4, y + 4, x + 12, y + 12);
                    graphics.DrawLine (pen, x + 12, y + 4, x + 4, y + 12);
                    break;
            }
        }
    }
}
