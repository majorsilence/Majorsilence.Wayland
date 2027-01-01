using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;

namespace Majorsilence.Shell
{
    /// <summary>A button that is the colour it chooses, with a ring round the one chosen.</summary>
    /// <param name="accent">What it chooses; null for any colour, which looks like a rainbow.</param>
    internal sealed class Swatch (Accent? accent) : Button
    {
        /// <summary>The colour of the person's own in the middle of the rainbow, once there is one.</summary>
        public Accent? Own { get; set; }

        public bool Chosen { get; set; }

        protected override void OnPaint (PaintEventArgs e)
        {
            base.OnPaint (e);
            var graphics = e.Graphics;
            var state = graphics.Save ();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            if (accent is null)
                for (var hue = 0; hue < 360; hue += 30) {
                    using var part = new SolidBrush (new Hsv (hue, 0.75f, 0.95f).ToColor ());
                    // A little over the next, or the ground would show between them.
                    graphics.FillPie (part, 6f, 6f, Width - 12f, Height - 12f, hue, hue < 330 ? 32 : 30);
                }

            if ((accent ?? Own) is { } shown) {
                var inside = accent is null ? 10 : 6;
                using var fill = new SolidBrush (Palette.Current.Dark ? shown.OnDark : shown.OnLight);
                graphics.FillEllipse (fill, inside, inside, Width - 2 * inside, Height - 2 * inside);
            }

            if (Chosen) {
                using var ring = new Pen (Palette.Current.Words, 2);
                graphics.DrawEllipse (ring, 2, 2, Width - 4, Height - 4);
            }

            graphics.Restore (state);
        }
    }
}
