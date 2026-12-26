using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>What of the frame around a window is at a point.</summary>
    internal enum FramePart
    {
        None,
        Title,
        Minimize,
        Maximize,
        Close,
        Edge
    }

    /// <summary>
    /// The title bar the compositor draws for applications that would rather not draw their own, and the few
    /// unseen pixels around such a window that resize it.
    /// </summary>
    internal static class TitleBar
    {
        public const int Height = 28;
        private const int Margin = 6;

        // Whichever font has the letters: on a sparse system the "default" one can turn out to have none.
        private static readonly SKTypeface typeface = SKFontManager.Default.MatchCharacter ('a') ?? SKTypeface.Default;

        /// <param name="window">The window's contents, on the output; the bar lies just above.</param>
        /// <param name="x">The point, across.</param>
        /// <param name="y">The point, down.</param>
        /// <param name="resizable">False for a window that fills the screen.</param>
        public static (FramePart Part, XdgToplevelResizeEdge Edges) At (SKRectI window, double x, double y, bool resizable)
        {
            var top = window.Top - Height;
            if (x >= window.Left && x < window.Right && y >= top && y < window.Top) {
                // Square buttons at the right: close, maximize beside it, and then minimize.
                var fromRight = window.Right - x;
                var part = fromRight <= Height ? FramePart.Close : fromRight <= 2 * Height ? FramePart.Maximize
                    : fromRight <= 3 * Height ? FramePart.Minimize : FramePart.Title;
                return (part, XdgToplevelResizeEdge.None);
            }

            if (!resizable || x < window.Left - Margin || x >= window.Right + Margin || y < top - Margin || y >= window.Bottom + Margin)
                return default;

            var edges = (x < window.Left ? (uint) XdgToplevelResizeEdge.Left : 0)
                | (x >= window.Right ? (uint) XdgToplevelResizeEdge.Right : 0)
                | (y < top ? (uint) XdgToplevelResizeEdge.Top : 0)
                | (y >= window.Bottom ? (uint) XdgToplevelResizeEdge.Bottom : 0);
            return edges == 0 ? default : (FramePart.Edge, (XdgToplevelResizeEdge) edges);
        }

        public static void Draw (SKCanvas canvas, SKRectI window, string title, bool active, bool urgent = false, SKBitmap? icon = null)
        {
            var bar = SKRect.Create (window.Left, window.Top - Height, window.Width, Height);
            using var paint = new SKPaint { Color = urgent ? new SKColor (0xf5, 0x9e, 0x0b) : active ? new SKColor (0xf0, 0xf0, 0xf0) : new SKColor (0xc8, 0xc8, 0xc8) };
            canvas.DrawRect (bar, paint);

            paint.Color = new SKColor (0x20, 0x20, 0x20);
            paint.IsAntialias = true;
            using var font = new SKFont (typeface, 14);
            canvas.Save ();
            canvas.ClipRect (new SKRect (bar.Left, bar.Top, bar.Right - 3 * Height, bar.Bottom));
            var left = bar.Left + 10;
            if (icon is not null) {
                using var image = SKImage.FromPixels (icon.PeekPixels ());
                canvas.DrawImage (image, SKRect.Create (left, bar.Top + 6, 16, 16), new SKSamplingOptions (SKFilterMode.Linear, SKMipmapMode.Linear));
                left += 22;
            }

            canvas.DrawText (title, left, bar.Top + 19, SKTextAlign.Left, font, paint);
            canvas.Restore ();

            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = 1.5f;
            var (cx, cy) = (bar.Right - Height / 2f, bar.MidY);
            canvas.DrawLine (cx - 5, cy - 5, cx + 5, cy + 5, paint);
            canvas.DrawLine (cx - 5, cy + 5, cx + 5, cy - 5, paint);
            cx -= Height;
            canvas.DrawRect (SKRect.Create (cx - 5, cy - 5, 10, 10), paint);
            cx -= Height;
            canvas.DrawLine (cx - 5, cy + 5, cx + 5, cy + 5, paint);
        }
    }
}
