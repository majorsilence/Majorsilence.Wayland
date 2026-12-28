using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using Rectangle = System.Drawing.Rectangle;

namespace Majorsilence.Shell
{
    /// <summary>A button that shows the picture it chooses, with a ring round the one chosen.</summary>
    internal sealed class WallpaperTile : Button
    {
        private Image? _picture;

        /// <summary>The file it stands for, or empty for the desktop's own.</summary>
        public string Path { get; set; } = string.Empty;

        public bool Chosen { get; set; }

        /// <summary>Takes a small PNG to show, or null for words alone.</summary>
        public void Show (byte[]? png)
        {
            _picture?.Dispose ();
            _picture = png is null ? null : Image.FromStream (new MemoryStream (png));
            Invalidate ();
        }

        protected override void OnPaint (PaintEventArgs e)
        {
            base.OnPaint (e);
            var inset = (int) (3 * Scaling);
            if (_picture is not null)
                e.Graphics.DrawImage (_picture, new Rectangle (inset, inset, ScaledWidth - 2 * inset, ScaledHeight - 2 * inset));
            if (!Chosen)
                return;

            using var ring = new Pen (Palette.Current.Mark, 3 * (float) Scaling);
            e.Graphics.DrawRectangle (ring, inset / 2, inset / 2, ScaledWidth - inset, ScaledHeight - inset);
        }

        protected override void Dispose (bool disposing)
        {
            if (disposing)
                _picture?.Dispose ();
            base.Dispose (disposing);
        }
    }
}
