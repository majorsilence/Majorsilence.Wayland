using System.Collections.Concurrent;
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
    public sealed class WallpaperChooserTests
    {
        [Fact]
        public void APictureClickedInSettingsGoesBehindEverything ()
        {
            var directory = Directory.CreateTempSubdirectory ("wl-wallpapers");
            var picture = Path.Combine (directory.FullName, "green.png");
            using (var green = new SKBitmap (40, 40)) {
                green.Erase (SKColors.Lime);
                using var file = File.Create (picture);
                green.Encode (file, SKEncodedImageFormat.Png, 100);
            }

            File.WriteAllText (Path.Combine (directory.FullName, "notes.txt"), "not a picture");
            Assert.Equal ([picture], Wallpapers.Find ([directory.FullName, "/nowhere"]));

            using var host = new CompositorHost (1280, 800);
            var chosen = new ConcurrentQueue<string> ();
            host.Do (compositor => compositor.ChooseWallpaper = chosen.Enqueue);
            PanelLink link = null!;
            host.Do (compositor => link = new PanelLink (compositor));
            try {
                using var backend = new WaylandPlatformBackend (host.ConnectWindows);
                Platform.Backend = backend;
                backend.Initialize ();

                var saved = new List<Settings> ();
                using var window = new SettingsWindow (new Settings (), saved.Add, null, pictureFolders: [directory.FullName]);
                window.Show ();
                window.ShowPage (SettingsPage.Wallpaper);
                Assert.Equal (["The default wallpaper", "green"], window.Tiles.Where (t => t.Visible).Select (t => t.AccessibleName));
                window.Tiles[1].PerformClick ();
                Assert.Equal (picture, window.Current.Wallpaper);
                Assert.Equal (picture, saved[^1].Wallpaper);

                // Kept in the file, and told to the compositor when the desktop starts.
                var settings = Path.Combine (directory.FullName, "settings");
                saved[^1].Save (settings);
                using var desktop = new Desktop (Color.Black, null, () => [], _ => { }, windows: link, save: saved.Add,
                    settings: Settings.Load (settings));
                desktop.Show ();
                var clock = Stopwatch.StartNew ();
                while (!chosen.Contains (picture)) {
                    Assert.True (clock.Elapsed < TimeSpan.FromSeconds (10), "Timed out.");
                    backend.DoEvents ();
                    Thread.Sleep (5);
                }

                if (Environment.GetEnvironmentVariable ("PANEL_PICTURES") is { } folder) {
                    for (var i = 0; i < 100; i++) {
                        backend.DoEvents ();
                        Thread.Sleep (5);
                    }

                    host.Do (compositor => {
                        using var file = File.Create (Path.Combine (folder, "wallpaper-page.png"));
                        compositor.Picture.Encode (file, SKEncodedImageFormat.Png, 100);
                    });
                }
            } finally {
                host.Do (_ => link.Dispose ());
                directory.Delete (recursive: true);
            }
        }
    }
}
