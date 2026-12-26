using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;

namespace Majorsilence.Shell
{
    internal static class Shapes
    {
        public static void FillRounded (Graphics graphics, Brush brush, float x, float y, float width, float height, float radius)
        {
            var across = radius * 2;
            using var path = new GraphicsPath ();
            path.AddArc (x, y, across, across, 180, 90);
            path.AddArc (x + width - across, y, across, across, 270, 90);
            path.AddArc (x + width - across, y + height - across, across, across, 0, 90);
            path.AddArc (x, y + height - across, across, across, 90, 90);
            path.CloseFigure ();
            graphics.FillPath (brush, path);
        }
    }
}
