using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>The arithmetic of tiling: columns of windows that between them fill an area.</summary>
    internal static class TileGrid
    {
        /// <summary>The least a tile is made by sizing it, where there is the room.</summary>
        public const int Smallest = 80;

        /// <summary>How many windows go in each column.</summary>
        public static int[] Columns (Majorsilence.Shell.TileLayout layout, int windows)
        {
            if (windows == 0)
                return [];

            switch (layout) {
                case Majorsilence.Shell.TileLayout.Columns:
                    return Enumerable.Repeat (1, windows).ToArray ();
                case Majorsilence.Shell.TileLayout.Grid:
                    var columns = (int) Math.Ceiling (Math.Sqrt (windows));
                    // The fuller columns are the later ones, so that the first window has the most room.
                    return Enumerable.Range (0, columns).Select (c => windows / columns + (c >= columns - windows % columns ? 1 : 0)).ToArray ();
                default:
                    return windows == 1 ? [1] : [1, windows - 1];
            }
        }

        /// <summary>Divides a length among weights, with a gap between each two and at both ends.</summary>
        public static (int From, int To)[] Divide (int from, int to, int gap, IReadOnlyList<double> weights)
        {
            // On a small area the gaps give way before the windows do.
            var count = weights.Count;
            gap = Math.Clamp (gap, 0, Math.Max (0, (to - from - count) / (count + 1)));
            var room = to - from - gap * (count + 1);
            var (all, before) = (weights.Sum (), 0.0);
            var parts = new (int, int)[count];
            for (var i = 0; i < count; i++) {
                // Each edge rounded by itself, so that no error adds up and the last ends where it should.
                var start = from + gap * (i + 1) + (int) Math.Round (room * before / all);
                before += weights[i];
                parts[i] = (start, from + gap * (i + 1) + (int) Math.Round (room * before / all));
            }

            return parts;
        }

        /// <summary>
        /// Moves the edge between two neighbours, which keep what they have between them.
        /// </summary>
        /// <param name="first">The one before the edge: its weight, and its length as it is.</param>
        /// <param name="second">The one after it.</param>
        /// <param name="length">What the first is to be.</param>
        public static (double First, double Second) Share ((double Weight, int Length) first, (double Weight, int Length) second, int length)
        {
            var (weight, both) = (first.Weight + second.Weight, first.Length + second.Length);
            if (both <= 0)
                return (first.Weight, second.Weight);

            var least = Math.Min (Smallest, both / 2);
            var part = weight * Math.Clamp (length, least, both - least) / both;
            return (part, weight - part);
        }
    }
}
