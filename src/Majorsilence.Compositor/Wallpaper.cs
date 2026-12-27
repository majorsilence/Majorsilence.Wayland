using SkiaSharp;
using Color = System.Drawing.Color;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// What lies under everything: a picture from a file, a plain colour, or the desktop's own dusk with rings,
    /// which the lock screen shows too (<c>Scenery</c> in the shell). The compositor draws it itself, as a
    /// window the size of the screen would be held in memory several times over.
    /// </summary>
    internal sealed class Wallpaper : IDisposable
    {
        private const int Rings = 9;

        private static readonly SKColor Zenith = new (0x12, 0x17, 0x26), Horizon = new (0x1f, 0x4a, 0x57), Ink = new (0x14, 0x19, 0x22);

        private readonly SKColor? _color;
        private readonly string? _path;
        // What was last made, and for what size of screen: the file scaled to fit, or the whole of a drawing.
        private SKBitmap? _made;
        private double _scale;
        private SKSizeI _size;

        /// <param name="color">A plain colour, or what surrounds the picture; null for the desktop's own.</param>
        /// <param name="path">A picture file, shown whole in the middle.</param>
        public Wallpaper (Color? color, string? path)
        {
            _color = color is { } given ? new SKColor (given.R, given.G, given.B) : null;
            _path = path;
        }

        // Draws it over a whole output, on a canvas in the output's own pixels. "keep" holds on to the drawing:
        // worth its memory where the processor would otherwise redo it every frame.
        public void Draw (SKCanvas canvas, SKSizeI pixels, double scale, bool keep)
        {
            if (pixels != _size || scale != _scale) {
                _scale = scale;
                _made?.Dispose ();
                _size = pixels;
                _made = _path is not null ? Load (_path, pixels) : null;
                if (_made is null && _color is null && keep)
                    _made = Drawn (pixels, scale);
            }

            if (_path is not null && _made is not null) {
                canvas.Clear (_color ?? Ink);
                canvas.DrawBitmap (_made, (pixels.Width - _made.Width) / 2, (pixels.Height - _made.Height) / 2, SKSamplingOptions.Default);
            } else if (_color is { } plain)
                canvas.Clear (plain);
            else if (_made is not null)
                canvas.DrawBitmap (_made, 0, 0, SKSamplingOptions.Default);
            else
                Dusk (canvas, pixels, scale);
        }

        public void Dispose ()
        {
            _made?.Dispose ();
            _made = null;
            _size = default;
        }

        // Scaled once to the size it is shown at, so that a photograph's own size is not held on to.
        private static SKBitmap? Load (string path, SKSizeI pixels)
        {
            using var whole = SKBitmap.Decode (path);
            if (whole is null) {
                Console.Error.WriteLine ($"The wallpaper {path} could not be read.");
                return null;
            }

            var fit = Math.Min ((float) pixels.Width / whole.Width, (float) pixels.Height / whole.Height);
            var size = new SKImageInfo (Math.Max (1, (int) (whole.Width * fit)), Math.Max (1, (int) (whole.Height * fit)));
            return whole.Resize (size, new SKSamplingOptions (SKFilterMode.Linear, SKMipmapMode.Linear));
        }

        private static SKBitmap Drawn (SKSizeI pixels, double scale)
        {
            var picture = new SKBitmap (pixels.Width, pixels.Height);
            using var canvas = new SKCanvas (picture);
            Dusk (canvas, pixels, scale);
            return picture;
        }

        private static void Dusk (SKCanvas canvas, SKSizeI pixels, double scale)
        {
            var (width, height) = (pixels.Width, pixels.Height);
            using (var shader = SKShader.CreateLinearGradient (new SKPoint (0, 0), new SKPoint (0, height), [Zenith, Horizon], SKShaderTileMode.Clamp))
            using (var sky = new SKPaint { Shader = shader, IsDither = true })
                canvas.DrawRect (0, 0, width, height, sky);

            var (x, y) = (width * 0.78f, height * 1.08f);
            var step = Math.Max (width, height) * 0.085f;
            using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * (float) scale };
            for (var i = 1; i <= Rings; i++) {
                // Fainter the further it has come.
                ring.Color = new SKColor (0x6f, 0xd3, 0xc1, (byte) (58 - i * 5));
                canvas.DrawCircle (x, y, i * step, ring);
            }
        }
    }
}
