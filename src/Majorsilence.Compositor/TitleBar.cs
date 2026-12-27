using Majorsilence.Shell;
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

        public static SKColor ActiveBar => Palette.Current.Bar.ToSk ();

        public static SKColor InactiveBar => Palette.Current.BarAway.ToSk ();

        public static readonly SKColor UrgentBar = new (0xf0, 0xa3, 0x4a);

        // Whichever font has the letters: on a sparse system the "default" one can turn out to have none.
        private static readonly SKTypeface typeface = SKFontManager.Default.MatchFamily ("Ubuntu Sans")
            ?? SKFontManager.Default.MatchCharacter ('a') ?? SKTypeface.Default;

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

        // hovered is the button the pointer is over, if any.
        public static void Draw (SKCanvas canvas, SKRectI window, string title, bool active, bool urgent = false, SKBitmap? icon = null,
            FramePart hovered = FramePart.None)
        {
            var bar = SKRect.Create (window.Left, window.Top - Height, window.Width, Height);
            using var paint = new SKPaint { Color = urgent ? UrgentBar : active ? ActiveBar : InactiveBar };
            canvas.DrawRect (bar, paint);

            var ink = urgent ? new SKColor (0x2a, 0x1a, 0x05) : active ? Palette.Current.Words.ToSk () : Palette.Current.Faint.ToSk ();
            paint.Color = ink;
            paint.IsAntialias = true;
            canvas.Save ();
            canvas.ClipRect (new SKRect (bar.Left, bar.Top, bar.Right - 3 * Height, bar.Bottom));
            var left = bar.Left + 12;
            if (icon is not null) {
                using var image = SKImage.FromPixels (icon.PeekPixels ());
                canvas.DrawImage (image, SKRect.Create (left, bar.Top + 6, 16, 16), new SKSamplingOptions (SKFilterMode.Linear, SKMipmapMode.Linear));
                left += 22;
            }

            FallbackText.Draw (canvas, title, left, bar.Top + 19, typeface, 13, paint);
            canvas.Restore ();

            var (cx, cy) = (bar.Right - Height / 2f, bar.MidY);
            foreach (var part in (ReadOnlySpan<FramePart>) [FramePart.Close, FramePart.Maximize, FramePart.Minimize]) {
                var under = part == hovered;
                if (under) {
                    paint.Style = SKPaintStyle.Fill;
                    paint.Color = part == FramePart.Close ? new SKColor (0xee, 0x6f, 0x76) : new SKColor (0x80, 0x90, 0xb0, 0x50);
                    canvas.DrawCircle (cx, cy, 11, paint);
                }

                paint.Style = SKPaintStyle.Stroke;
                paint.StrokeWidth = 1.4f;
                paint.StrokeCap = SKStrokeCap.Round;
                paint.Color = under && part == FramePart.Close ? new SKColor (0x2b, 0x06, 0x08) : ink;
                if (part == FramePart.Close) {
                    canvas.DrawLine (cx - 4, cy - 4, cx + 4, cy + 4, paint);
                    canvas.DrawLine (cx - 4, cy + 4, cx + 4, cy - 4, paint);
                } else if (part == FramePart.Maximize) {
                    canvas.DrawRoundRect (SKRect.Create (cx - 4.5f, cy - 4.5f, 9, 9), 2, 2, paint);
                } else {
                    canvas.DrawLine (cx - 4.5f, cy + 3, cx + 4.5f, cy + 3, paint);
                }

                cx -= Height;
            }
        }
    }
}
