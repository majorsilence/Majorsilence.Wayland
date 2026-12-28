using SkiaSharp;
using Majorsilence.Shell;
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

        // The colours the drawing was made in.
        private Palette? _palette;

        private readonly SKColor? _color;
        private readonly string? _path;
        private readonly bool _fill;
        // What was made for each size of screen: the file scaled to fit, or the whole of a drawing; null for neither.
        private readonly Dictionary<(SKSizeI Pixels, double Scale), SKBitmap?> _all = new ();

        /// <param name="color">A plain colour, or what surrounds the picture; null for the desktop's own.</param>
        /// <param name="path">A picture file, in the middle of the screen.</param>
        /// <param name="fill">The picture covers the screen, trimmed where its shape differs.</param>
        public Wallpaper (Color? color, string? path, bool fill = false)
        {
            _color = color is { } given ? new SKColor (given.R, given.G, given.B) : null;
            _path = path;
            _fill = fill;
        }

        // Draws it over a whole output, on a canvas in the output's own pixels. "keep" holds on to the drawing:
        // worth its memory where the processor would otherwise redo it every frame.
        public void Draw (SKCanvas canvas, SKSizeI pixels, double scale, bool keep)
        {
            if (_palette != Palette.Current) {
                _palette = Palette.Current;
                Dispose ();
            }

            if (!_all.TryGetValue ((pixels, scale), out var made)) {
                made = _path is not null ? Load (_path, pixels, _fill) : null;
                if (made is null && _color is null && keep)
                    made = Drawn (pixels, scale);
                _all[(pixels, scale)] = made;
            }

            if (_path is not null && made is not null) {
                canvas.Clear (_color ?? Palette.Current.Ink.ToSk ());
                canvas.DrawBitmap (made, (pixels.Width - made.Width) / 2, (pixels.Height - made.Height) / 2, SKSamplingOptions.Default);
            } else if (_color is { } plain)
                canvas.Clear (plain);
            else if (made is not null)
                canvas.DrawBitmap (made, 0, 0, SKSamplingOptions.Default);
            else
                Dusk (canvas, pixels, scale);
        }

        /// <summary>Lets go of what was made for sizes that no screen has any more.</summary>
        public void KeepOnly (IEnumerable<(SKSizeI Pixels, double Scale)> sizes)
        {
            foreach (var size in _all.Keys.Except (sizes).ToArray ()) {
                _all.Remove (size, out var made);
                made?.Dispose ();
            }
        }

        public void Dispose () => KeepOnly ([]);

        // Scaled once to the size it is shown at, so that a photograph's own size is not held on to.
        private static SKBitmap? Load (string path, SKSizeI pixels, bool fill)
        {
            using var whole = SKBitmap.Decode (path);
            if (whole is null) {
                Console.Error.WriteLine ($"The wallpaper {path} could not be read.");
                return null;
            }

            var (across, down) = ((float) pixels.Width / whole.Width, (float) pixels.Height / whole.Height);
            var fit = fill ? Math.Max (across, down) : Math.Min (across, down);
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
            using (var shader = SKShader.CreateLinearGradient (new SKPoint (0, 0), new SKPoint (0, height), [Palette.Current.Zenith.ToSk (), Palette.Current.Horizon.ToSk ()], SKShaderTileMode.Clamp))
            using (var sky = new SKPaint { Shader = shader, IsDither = true })
                canvas.DrawRect (0, 0, width, height, sky);

            var (x, y) = (width * 0.78f, height * 1.08f);
            var step = Math.Max (width, height) * 0.085f;
            using var ring = new SKPaint { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 1.5f * (float) scale };
            for (var i = 1; i <= Rings; i++) {
                // Fainter the further it has come.
                ring.Color = Palette.Current.Mark.ToSk ().WithAlpha ((byte) (58 - i * 5));
                canvas.DrawCircle (x, y, i * step, ring);
            }
        }
    }
}
