namespace Majorsilence.Shell
{
    /// <summary>How tiled windows share a screen.</summary>
    internal enum TileLayout
    {
        /// <summary>The first at the left, and the rest above one another beside it.</summary>
        Main,

        /// <summary>Side by side.</summary>
        Columns,

        /// <summary>As near to equal squares as their number allows.</summary>
        Grid
    }

    /// <summary>Whether windows are laid out to fill the screen by themselves, and how.</summary>
    internal sealed record Tiling
    {
        public const int SmallestMain = 20, LargestMain = 80, MainStep = 5, LargestGap = 32, GapStep = 4;

        /// <summary>On every workspace, until one is switched by its shortcut.</summary>
        public bool On { get; init; }

        public TileLayout Layout { get; init; }

        /// <summary>The first window's share of the screen's width, in hundredths, with <see cref="TileLayout.Main"/>.</summary>
        public int Main { get; init; } = 50;

        /// <summary>The space between windows, and around them.</summary>
        public int Gap { get; init; } = 8;
    }
}
