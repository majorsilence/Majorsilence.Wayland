using SkiaSharp;

namespace Majorsilence.Compositor
{
    // The screens. There is one for now; what places a window asks which one, so that there can be more.
    internal sealed partial class Compositor
    {
        private readonly List<Output> _outputs = new ();

        public IReadOnlyList<Output> Outputs => _outputs;

        /// <summary>
        /// The screen for what is not yet placed by screen: panels, the lock screen, the overlays, the picture
        /// and what captures it.
        /// </summary>
        public Output PrimaryOutput => _outputs[0];

        /// <summary>The screen a point is on, or the nearest to one that is on none.</summary>
        public Output OutputAt (SKPointI point) => _outputs[Nearest (_outputs.Select (o => o.Bounds).ToList (), point)];

        /// <summary>Which of the areas a point is in, or else is closest to.</summary>
        internal static int Nearest (IReadOnlyList<SKRectI> areas, SKPointI point)
        {
            var (best, away) = (0, long.MaxValue);
            for (var i = 0; i < areas.Count; i++) {
                var area = areas[i];
                // Its right and bottom edges are the next screen's left and top.
                long dx = Math.Max (Math.Max (area.Left - point.X, point.X - (area.Right - 1)), 0);
                long dy = Math.Max (Math.Max (area.Top - point.Y, point.Y - (area.Bottom - 1)), 0);
                if (dx * dx + dy * dy < away)
                    (best, away) = (i, dx * dx + dy * dy);
            }

            return best;
        }
    }
}
