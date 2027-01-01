using System.Diagnostics;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // What makes windows look as though they lie over one another: rounded corners, shadows, and a short
    // arrival. Off unless asked for, so that what is drawn is exactly what applications sent.
    internal sealed partial class Compositor
    {
        public const float WindowRadius = 10;

        public bool Effects { get; set; }
    }

    internal static class Effect
    {
        private static readonly TimeSpan Arrival = TimeSpan.FromMilliseconds (160);

        // A wide soft shadow below, which is what says how far above the rest something is.
        public static void Shadow (SKCanvas canvas, SKRect over, float radius, bool near)
        {
            using var blur = SKMaskFilter.CreateBlur (SKBlurStyle.Normal, near ? 11 : 7);
            using var paint = new SKPaint { Color = new SKColor (0, 0, 0, near ? (byte) 0x78 : (byte) 0x48), IsAntialias = true, MaskFilter = blur };
            over.Offset (0, near ? 7 : 4);
            canvas.DrawRoundRect (over, radius, radius, paint);
        }

        /// <summary>Whether something that appeared then is still on its way.</summary>
        public static bool Arriving (long appeared) => appeared != 0 && Stopwatch.GetElapsedTime (appeared) < Arrival;

        /// <summary>
        /// Begins drawing something that appeared a moment ago, faded and not yet in place. Returns what to
        /// restore the canvas to, and whether there is more of the arrival to come.
        /// </summary>
        // appeared is when it did, or 0 for something that is simply there.
        public static (int Restore, bool Moving) Arrive (SKCanvas canvas, long appeared, SKRect place, float grow, float drop)
        {
            var restore = canvas.SaveCount;
            var at = appeared == 0 ? 1 : Stopwatch.GetElapsedTime (appeared) / Arrival;
            if (at >= 1)
                return (restore, false);

            // Quick at first, then settling.
            var eased = 1 - MathF.Pow (1 - (float) at, 3);
            using var fade = new SKPaint { Color = SKColors.White.WithAlpha ((byte) (255 * eased)) };
            canvas.SaveLayer (fade);
            var size = 1 - grow * (1 - eased);
            canvas.Translate (place.MidX, place.MidY - drop * (1 - eased));
            canvas.Scale (size);
            canvas.Translate (-place.MidX, -place.MidY);
            return (restore, true);
        }
    }
}
