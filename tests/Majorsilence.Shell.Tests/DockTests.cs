using System.Diagnostics;
using Majorsilence.Compositor;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using SkiaSharp;
using Xunit;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell.Tests
{
    public sealed class DockTests : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory ("wl-dock");

        public void Dispose () => _directory.Delete (recursive: true);

        private string Write (string name, string content)
        {
            var path = Path.Combine (_directory.FullName, name);
            File.WriteAllText (path, content);
            return path;
        }

        private string Picture (string name, SKColor colour)
        {
            using var bitmap = new SKBitmap (48, 48);
            bitmap.Erase (colour);
            var path = Path.Combine (_directory.FullName, name);
            using var file = File.Create (path);
            bitmap.Encode (file, SKEncodedImageFormat.Png, 100);
            return path;
        }

        [Fact]
        public void AWindowIsKnownByItsDesktopFile ()
        {
            var icon = Picture ("red.png", SKColors.Red);
            Write ("org.example.Viewer.desktop", $"[Desktop Entry]\nName=Viewer\nIcon={icon}\n");
            Write ("odd.desktop", $"[Desktop Entry]\nName=Claimed\nStartupWMClass=Strange\nIcon={icon}\n");
            var icons = new AppIcons ([_directory.FullName]);

            Assert.Equal ("Viewer", icons.Find ("org.example.viewer").Name);
            Assert.Equal ("Viewer", icons.Find ("Viewer").Name);
            Assert.Equal ("Claimed", icons.Find ("strange").Name);
            Assert.Equal (SKColors.Red, icons.Find ("Viewer").Icon!.GetPixel (10, 10));
            Assert.Null (icons.Find ("unheard-of").Icon);
        }

        [Fact]
        public void AnSvgIconIsDrawn ()
        {
            var path = Write ("blue.svg", "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"10\" height=\"10\"><rect width=\"10\" height=\"10\" fill=\"#0000ff\"/></svg>");

            using var picture = IconPictures.Load (path);

            // Where there is no librsvg there is no picture, and the panel shows the initial.
            if (picture is not null)
                Assert.Equal (SKColors.Blue, picture.GetPixel (32, 32));
        }

        [Fact]
        public void TheDockShowsIconsAndSaysWhatTheyAreUnderThePointer ()
        {
            using var host = new CompositorHost (800, 600);
            PanelLink link = null!;
            host.Do (compositor => link = new PanelLink (compositor));
            using var unlink = new Unlink (host, () => link.Dispose ());
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();

            var icon = Picture ("red.png", SKColors.Red);
            // The test's windows go by the name of the test program.
            var name = Process.GetCurrentProcess ().ProcessName;
            var icons = new AppIcons ([_directory.FullName]);
            using var desktop = new Desktop (Color.Black, null, () => [], _ => { }, windows: link, icons: icons);
            desktop.Show ();

            void Until (Func<bool> condition)
            {
                var clock = Stopwatch.StartNew ();
                while (!condition ()) {
                    Assert.True (clock.Elapsed < TimeSpan.FromSeconds (10), "Timed out.");
                    backend.DoEvents ();
                    Thread.Sleep (5);
                }
            }

            var window = new Majorsilence.Forms.Form { Text = "Holiday photos", Size = new System.Drawing.Size (200, 150) };
            window.Show ();
            Until (() => desktop.Tasks!.Windows.Count == 1 && desktop.Tasks.Windows.Values.First ().Width > 0);
            var appId = link.Current.Windows[0].AppId;
            Assert.NotEmpty (appId);
            var button = (DockButton) desktop.Tasks!.Windows.Values.Single ();
            Assert.Equal (button.Width, button.Height);

            var (x, y) = (desktop.Tasks.Left + button.Left + button.Width / 2, desktop.Tasks.Top + button.Top + button.Height / 2);
            host.Do (compositor => compositor.Seat.PointerMoved (x, y));
            Until (() => desktop.Tip is not null);
            Assert.Equal ("Holiday photos", desktop.Tip!.Heading);
            // Under its icon, not off at the side.
            var box = SKRectI.Empty;
            Until (() => {
                host.Do (compositor => box = compositor.Layers.Last ().Box);
                return box.Height == desktop.Tip.Height;
            });
            Assert.InRange (box.MidX, (int) x - 1, (int) x + 1);
            if (Environment.GetEnvironmentVariable ("DOCK_PICTURE") is { } path) {
                for (var i = 0; i < 60; i++) {
                    backend.DoEvents ();
                    Thread.Sleep (10);
                }

                host.Do (compositor => {
                    using var file = File.Create (path);
                    compositor.Picture.Encode (file, SKEncodedImageFormat.Png, 100);
                });
            }

            host.Do (compositor => compositor.Seat.PointerMoved (400, 500));
            Until (() => desktop.Tip is null);
            Assert.Empty (host.Failures);
        }

        private sealed class Unlink (CompositorHost host, Action dispose) : IDisposable
        {
            public void Dispose () => host.Do (_ => dispose ());
        }
    }
}
