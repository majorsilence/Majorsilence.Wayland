using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell.Files
{
    /// <summary>The pictures of files and folders, drawn in the desktop's colours at whatever size is wanted.</summary>
    internal static class FilePicture
    {
        /// <param name="side">The square it is drawn in.</param>
        /// <param name="label">What sort of file, for a page large enough to say so.</param>
        public static void Draw (Graphics graphics, FileKind kind, float x, float y, float side, string label = "")
        {
            var state = graphics.Save ();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            // Drawn on a square of 48.
            graphics.TranslateTransform (x, y);
            graphics.ScaleTransform (side / 48, side / 48);
            switch (kind) {
                case FileKind.Folder or FileKind.Home:
                    Folder (graphics, kind == FileKind.Home);
                    break;
                case FileKind.Trash:
                    Bin (graphics);
                    break;
                case FileKind.Drive:
                    Fill (graphics, Color.FromArgb (0x8d, 0x9a, 0xaf), 5, 14, 38, 21, 5);
                    Fill (graphics, Color.FromArgb (0x5f, 0x6c, 0x82), 5, 25, 38, 10, 5);
                    Fill (graphics, Palette.Current.Mark, 34, 28, 4, 4, 2);
                    break;
                default:
                    Page (graphics, kind, side >= 40 ? label : string.Empty);
                    break;
            }

            graphics.Restore (state);
        }

        private static void Fill (Graphics graphics, Color colour, float x, float y, float width, float height, float radius)
        {
            using var brush = new SolidBrush (colour);
            Shapes.FillRounded (graphics, brush, x, y, width, height, radius);
        }

        private static Color Mix (Color one, Color other, float much)
            => Color.FromArgb ((int) (one.R + (other.R - one.R) * much), (int) (one.G + (other.G - one.G) * much), (int) (one.B + (other.B - one.B) * much));

        private static void Folder (Graphics graphics, bool home)
        {
            var front = Palette.Current.Mark;
            var back = Mix (front, Color.Black, 0.28f);
            Fill (graphics, back, 4, 8, 20, 12, 4);
            Fill (graphics, back, 4, 12, 40, 26, 4);
            Fill (graphics, front, 4, 17, 40, 23, 4);
            Fill (graphics, Mix (front, Color.White, 0.25f), 6, 17, 36, 1.4f, 0.7f);
            if (!home)
                return;

            using var pen = new Pen (Mix (front, Color.Black, 0.6f), 2.4f);
            graphics.DrawLine (pen, 16, 29, 24, 22);
            graphics.DrawLine (pen, 24, 22, 32, 29);
            graphics.DrawLine (pen, 18.5f, 28, 18.5f, 35);
            graphics.DrawLine (pen, 18.5f, 35, 29.5f, 35);
            graphics.DrawLine (pen, 29.5f, 35, 29.5f, 28);
        }

        private static void Bin (Graphics graphics)
        {
            var body = Color.FromArgb (0x8d, 0x9a, 0xaf);
            Fill (graphics, body, 12, 15, 24, 27, 4);
            Fill (graphics, Mix (body, Color.White, 0.3f), 9, 10, 30, 5, 2.5f);
            Fill (graphics, body, 19, 6, 10, 5, 2.5f);
            using var pen = new Pen (Mix (body, Color.Black, 0.35f), 2);
            foreach (var across in (float[]) [18.5f, 24, 29.5f])
                graphics.DrawLine (pen, across, 21, across, 36);
        }

        private static void Page (Graphics graphics, FileKind kind, string label)
        {
            var paper = Color.FromArgb (0xf4, 0xf6, 0xfa);
            using (var brush = new SolidBrush (paper))
            using (var path = new GraphicsPath ()) {
                path.AddLine (11, 4, 29, 4);
                path.AddLine (29, 4, 39, 14);
                path.AddLine (39, 14, 39, 44);
                path.AddLine (39, 44, 11, 44);
                path.CloseFigure ();
                graphics.FillPath (brush, path);
                // An edge, or it is lost on a light window.
                using var edge = new Pen (Color.FromArgb (0xb4, 0xbe, 0xcd), 1);
                graphics.DrawPath (edge, path);
            }

            var tint = kind switch {
                FileKind.Text => Color.FromArgb (0x4a, 0x86, 0xd8),
                FileKind.Picture => Color.FromArgb (0x3a, 0xa0, 0x6b),
                FileKind.Sound => Color.FromArgb (0xc0, 0x62, 0xb4),
                FileKind.Video => Color.FromArgb (0xd8, 0x5a, 0x5a),
                FileKind.Archive => Color.FromArgb (0xc9, 0x8a, 0x2c),
                FileKind.Application => Color.FromArgb (0x6b, 0x67, 0xd1),
                _ => Color.FromArgb (0x7a, 0x87, 0x9b)
            };
            using (var fold = new SolidBrush (Mix (paper, tint, 0.45f)))
            using (var path = new GraphicsPath ()) {
                path.AddLine (29, 4, 39, 14);
                path.AddLine (39, 14, 29, 14);
                path.CloseFigure ();
                graphics.FillPath (fold, path);
            }

            if (label.Length is 0 or > 4) {
                for (var i = 0; i < 4; i++)
                    Fill (graphics, Mix (paper, tint, 0.55f), 16, 20 + i * 5, i == 3 ? 10 : 18, 2, 1);
                return;
            }

            Fill (graphics, tint, 7, 26, 30, 12, 3);
            using var font = new Font ("sans-serif", 6, FontStyle.Bold);
            using var white = new SolidBrush (Color.White);
            using var middle = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap };
            graphics.DrawString (label.ToUpperInvariant (), font, white, new System.Drawing.RectangleF (7, 26, 30, 12), middle);
        }
    }
}
