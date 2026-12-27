using SkiaSharp;
using Xunit;
using Color = System.Drawing.Color;

namespace Majorsilence.Compositor.Tests
{
    public sealed class WallpaperTests : IDisposable
    {
        private readonly CompositorHost _host = new (400, 200);

        public void Dispose () => _host.Dispose ();

        // Drawing follows on the compositor's next frame.
        private void Shows (int x, int y, SKColor color)
            => Assert.True (SpinWait.SpinUntil (() => _host.Pixel (x, y) == color, TimeSpan.FromSeconds (5)), $"{_host.Pixel (x, y)}, not {color}");

        [Fact]
        public void APlainColourCoversTheScreenAndItsNewSize ()
        {
            _host.Do (compositor => compositor.Wallpaper = new Wallpaper (Color.FromArgb (0x22, 0x66, 0x44), null));
            Shows (399, 199, new SKColor (0x22, 0x66, 0x44));

            _host.Do (compositor => compositor.Resize (600, 300));
            Shows (599, 299, new SKColor (0x22, 0x66, 0x44));
        }

        [Fact]
        public void TheDesktopsOwnDarkensTowardsTheTop ()
        {
            _host.Do (compositor => compositor.Wallpaper = new Wallpaper (null, null));

            Assert.True (SpinWait.SpinUntil (() => _host.Pixel (1, 1).Blue is > 0x20 and < 0x2c, TimeSpan.FromSeconds (5)));
            Assert.True (_host.Pixel (1, 198).Blue > _host.Pixel (1, 1).Blue + 0x20);
        }

        [Fact]
        public void APictureIsShownWholeInTheMiddle ()
        {
            var path = Path.GetTempFileName ();
            try {
                using (var picture = new SKBitmap (10, 10)) {
                    picture.Erase (SKColors.Red);
                    using var file = File.Create (path);
                    picture.Encode (file, SKEncodedImageFormat.Png, 100);
                }

                _host.Do (compositor => compositor.Wallpaper = new Wallpaper (Color.Blue, path));

                // As tall as the screen, so as wide: the colour is left showing on either side.
                Shows (200, 100, SKColors.Red);
                Shows (101, 1, SKColors.Red);
                Shows (99, 100, SKColors.Blue);
                Shows (301, 100, SKColors.Blue);
            } finally {
                File.Delete (path);
            }
        }
    }
}
