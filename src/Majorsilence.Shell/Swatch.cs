using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;

namespace Majorsilence.Shell
{
    /// <summary>A button that is the colour it chooses, with a ring round the one chosen.</summary>
    internal sealed class Swatch (Accent accent) : Button
    {
        public bool Chosen { get; set; }

        protected override void OnPaint (PaintEventArgs e)
        {
            base.OnPaint (e);
            var graphics = e.Graphics;
            var state = graphics.Save ();
            graphics.ScaleTransform ((float)Scaling, (float)Scaling);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var fill = new SolidBrush (Palette.Current.Dark ? accent.OnDark : accent.OnLight);
            graphics.FillEllipse (fill, 6, 6, Width - 12, Height - 12);
            if (Chosen) {
                using var ring = new Pen (Palette.Current.Words, 2);
                graphics.DrawEllipse (ring, 2, 2, Width - 4, Height - 4);
            }

            graphics.Restore (state);
        }
    }
}
