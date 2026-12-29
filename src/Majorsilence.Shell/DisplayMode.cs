using System.Globalization;

namespace Majorsilence.Shell
{
    /// <summary>A size and rate a monitor can be driven at. Written as "1920x1080@60".</summary>
    internal readonly record struct DisplayMode (int Width, int Height, int Refresh)
    {
        /// <inheritdoc/>
        public override string ToString () => string.Create (CultureInfo.InvariantCulture, $"{Width}x{Height}@{Refresh}");

        public static DisplayMode? Parse (string text)
        {
            var parts = text.Split ('x', '@');
            return parts.Length == 3
                && int.TryParse (parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var width)
                && int.TryParse (parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var height)
                && int.TryParse (parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var refresh)
                ? new DisplayMode (width, height, refresh) : null;
        }
    }

    /// <summary>The main monitor and how it can be driven.</summary>
    /// <param name="Name">The connector, such as eDP-1.</param>
    /// <param name="Modes">The largest first.</param>
    /// <param name="Mode">The one in use.</param>
    /// <param name="Trying">The one in use is to be undone unless it is kept.</param>
    /// <param name="Screens">Every monitor from left to right, the main one first.</param>
    internal sealed record ScreenState (string Name, IReadOnlyList<DisplayMode> Modes, DisplayMode Mode, bool Trying, IReadOnlyList<string> Screens);
}
