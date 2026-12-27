using SkiaSharp;

namespace Majorsilence.Compositor
{
    internal static class PaletteColors
    {
        public static SKColor ToSk (this System.Drawing.Color color) => new (color.R, color.G, color.B, color.A);
    }
}
