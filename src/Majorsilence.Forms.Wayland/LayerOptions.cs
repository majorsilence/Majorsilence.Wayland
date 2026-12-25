using Majorsilence.Wayland.Windowing;

namespace Majorsilence.Forms.Wayland
{
    /// <summary>
    /// Where a form goes when it is part of the desktop rather than a window: see
    /// <see cref="WaylandApplication.ShowAsLayer"/> and <see cref="LayerSurface"/>.
    /// </summary>
    public sealed record LayerOptions
    {
        /// <summary>What it is, for the compositor.</summary>
        public required string Name { get; init; }

        /// <summary>Where it sits among the windows.</summary>
        public Layer Layer { get; init; } = Layer.Top;

        /// <summary>The screen edges it is held against; to two opposite ones, it is stretched between them.</summary>
        public Edges Anchor { get; init; }

        /// <summary>Space between it and those edges.</summary>
        public Margins Margin { get; init; }

        /// <summary>How much room windows should leave it; -1 to cover the whole screen.</summary>
        public int ExclusiveZone { get; init; }

        /// <summary>Whether it takes the keyboard.</summary>
        public KeyboardInteractivity Keyboard { get; init; }
    }
}
