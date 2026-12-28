using Majorsilence.Shell;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>A window shown small, under its name: how one is offered to be chosen.</summary>
    internal static class WindowCard
    {
        public const int Caption = 24;

        private static readonly SKTypeface typeface = SKFontManager.Default.MatchCharacter ('a') ?? SKTypeface.Default;

        public static void Draw (SKCanvas canvas, Toplevel window, SKRectI card)
        {
            using var paint = new SKPaint { Color = Palette.Current.Bar.ToSk (), IsAntialias = true };
            canvas.DrawRoundRect (card.Left, card.Top, card.Width, card.Height, 10, 10, paint);

            canvas.Save ();
            canvas.ClipRect (SKRect.Create (card.Left, card.Top, card.Width, card.Height));
            paint.Color = Palette.Current.Words.ToSk ();
            FallbackText.Draw (canvas, window.Title.Length > 0 ? window.Title : window.AppId, card.Left + 8, card.Top + 16, typeface, 13, paint);
            Picture (canvas, window, new SKRect (card.Left + 6, card.Top + Caption, card.Right - 6, card.Bottom - 6));
            canvas.Restore ();
        }

        // What the window shows, made to fit in the middle of the room there is.
        private static void Picture (SKCanvas canvas, Toplevel window, SKRect room)
        {
            var geometry = window.Geometry;
            if (geometry.Width <= 0 || geometry.Height <= 0 || room.Width <= 0 || room.Height <= 0)
                return;

            var scale = Math.Min (1f, Math.Min (room.Width / geometry.Width, room.Height / geometry.Height));
            canvas.Save ();
            canvas.Translate (room.MidX - geometry.Width * scale / 2, room.MidY - geometry.Height * scale / 2);
            canvas.Scale (scale);
            canvas.ClipRect (SKRect.Create (geometry.Width, geometry.Height));
            window.Surface.Draw (canvas, -geometry.Left, -geometry.Top);
            canvas.Restore ();
        }
    }
}
