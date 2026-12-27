using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell
{
    /// <summary>What the panel's things sit on: as solid as was chosen, and rounded when it floats.</summary>
    internal sealed class PanelSurface : Panel
    {
        private readonly Color _colour;
        private readonly float _radius;

        public PanelSurface (Color colour, float radius)
        {
            _colour = colour;
            _radius = radius;
            BackColor = Color.Transparent;
        }

        protected override void OnPaint (PaintEventArgs e)
        {
            var graphics = e.Graphics;
            var state = graphics.Save ();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using var fill = new SolidBrush (_colour);
            // Painting is in the screen's own pixels.
            if (_radius > 0)
                Shapes.FillRounded (graphics, fill, 0, 0, ScaledWidth, ScaledHeight, _radius * (float) Scaling);
            else
                graphics.FillRectangle (fill, 0, 0, ScaledWidth, ScaledHeight);
            graphics.Restore (state);
            base.OnPaint (e);
        }
    }
}
