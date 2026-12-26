using System.Buffers.Binary;
using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland.Windowing;
using Majorsilence.Wayland.Windowing.Input;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed class CursorTests : IDisposable
    {
        private readonly CompositorHost _host = new ();
        private readonly DirectoryInfo _themes = Directory.CreateTempSubdirectory ("cursors");

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            _themes.Delete (recursive: true);
            Assert.Empty (failures);
        }

        // A cursor file with one image of a single colour, pointing with its top left pixel.
        private void Cursor (string theme, string name, int side, SKColor color)
        {
            var file = new byte[16 + 12 + 36 + 4 * side * side];
            void Word (int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian (file.AsSpan (at), value);
            Word (0, 0x72756358);
            Word (4, 16);
            Word (12, 1);
            Word (16, 0xfffd0002);
            Word (20, (uint) side);
            Word (24, 28);
            Word (28, 36);
            Word (44, (uint) side);
            Word (48, (uint) side);
            for (var i = 0; i < side * side; i++)
                Word (64 + 4 * i, (uint) color);
            var folder = _themes.CreateSubdirectory (Path.Combine (theme, "cursors"));
            File.WriteAllBytes (Path.Combine (folder.FullName, name), file);
        }

        [Fact]
        public void AThemeTakesWhatItLacksFromTheOneItInherits ()
        {
            Cursor ("parent", "left_ptr", 8, SKColors.Lime);
            File.WriteAllText (Path.Combine (_themes.CreateSubdirectory ("child").FullName, "index.theme"), "[Icon Theme]\nInherits=parent\n");
            using var theme = new CursorTheme ([_themes.FullName], "child");

            var picture = theme.Find ("default", 24);

            Assert.NotNull (picture);
            Assert.Equal (SKColors.Lime, picture.Pixels.GetPixel (7, 7));
            Assert.Null (theme.Find ("wait", 24));
        }

        [Fact]
        public void ADamagedCursorFileIsNoCursor ()
        {
            var folder = _themes.CreateSubdirectory ("broken/cursors");
            File.WriteAllBytes (Path.Combine (folder.FullName, "default"), [0x58, 0x63, 0x75, 0x72, 0xff, 0xff, 0xff, 0xff, 0, 0, 0, 0, 0xff, 0xff, 0, 0]);
            using var theme = new CursorTheme ([_themes.FullName], "broken");

            Assert.Null (theme.Find ("default", 24));
        }

        [Fact]
        public void AShapeAskedForByNameIsDrawnFromTheTheme ()
        {
            Cursor ("test", "text", 8, SKColors.Lime);
            _host.Do (compositor => compositor.Cursors = new CursorTheme ([_themes.FullName], "test"));
            var system = _host.ConnectWindows ();
            var window = system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (100, 80);
            window.Render += static frame => { };
            window.Show ();
            window.Cursor = CursorShape.Text;
            _host.Do (compositor => compositor.Seat.PointerMoved (50, 50));

            var clock = Stopwatch.StartNew ();
            while (_host.Pixel (53, 53) != SKColors.Lime) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                system.Loop.RunOnce (10);
            }
        }
    }
}
