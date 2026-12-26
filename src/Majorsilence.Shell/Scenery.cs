using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;
using Color = System.Drawing.Color;
using Rectangle = System.Drawing.Rectangle;

namespace Majorsilence.Shell
{
    /// <summary>
    /// The desktop's own picture: dusk, with rings spreading from below one corner, as quiet does from where a
    /// sound has stopped.
    /// </summary>
    internal sealed class Scenery : Control
    {
        private const int Rings = 9;

        private static readonly Color Zenith = Color.FromArgb (0x12, 0x17, 0x26), Horizon = Color.FromArgb (0x1f, 0x4a, 0x57);

        protected override void OnPaint (PaintEventArgs e)
        {
            base.OnPaint (e);
            // Painting is in the screen's own pixels, however the screen is scaled.
            var (width, height) = (ScaledWidth, ScaledHeight);
            if (width <= 0 || height <= 0)
                return;

            var graphics = e.Graphics;
            using (var sky = new LinearGradientBrush (new Rectangle (0, 0, width, height), Zenith, Horizon, LinearGradientMode.Vertical))
                graphics.FillRectangle (sky, 0, 0, width, height);

            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var (x, y) = (width * 0.78f, height * 1.08f);
            var step = Math.Max (width, height) * 0.085f;
            for (var i = 1; i <= Rings; i++) {
                // Fainter the further it has come.
                using var pen = new Pen (Color.FromArgb (58 - i * 5, 0x6f, 0xd3, 0xc1), 1.5f * (float)Scaling);
                graphics.DrawEllipse (pen, x - i * step, y - i * step, 2 * i * step, 2 * i * step);
            }
        }
    }
}
