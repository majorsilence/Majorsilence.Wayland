using System.Diagnostics;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Xunit;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell.Tests
{
    public sealed class WelcomeTests
    {
        [Fact]
        public void TheWelcomeIsShownOnceAndItsChoicesAreKept ()
        {
            var file = Path.GetTempFileName ();
            using var host = new CompositorHost (1280, 800);
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();
            try {
                Desktop Start () => new (Color.Black, null, () => [], _ => { }, settings: Settings.Load (file), save: s => s.Save (file));
                using (var desktop = Start ()) {
                    desktop.Show ();
                    desktop.Welcome ();
                    var welcome = desktop.WelcomeOpen!;
                    welcome.Modes[Appearance.Light].PerformClick ();
                    welcome.Accents[Accent.All[1].Name].PerformClick ();
                    if (Environment.GetEnvironmentVariable ("PANEL_PICTURES") is { } folder) {
                        var clock = Stopwatch.StartNew ();
                        while (clock.ElapsedMilliseconds < 800) {
                            backend.DoEvents ();
                            Thread.Sleep (5);
                        }

                        host.Do (compositor => {
                            using var picture = File.Create (Path.Combine (folder, "welcome.png"));
                            compositor.Picture.Encode (picture, SkiaSharp.SKEncodedImageFormat.Png, 100);
                        });
                    }

                    welcome.Done.PerformClick ();
                    backend.DoEvents ();
                    Assert.Null (desktop.WelcomeOpen);
                }

                var kept = Settings.Load (file);
                Assert.Equal ((true, Appearance.Light, Accent.All[1].Name), (kept.Welcomed, kept.Appearance, kept.Accent));
                using var again = Start ();
                again.Welcome ();
                Assert.Null (again.WelcomeOpen);
            } finally {
                File.Delete (file);
                Look.Apply (new Palette (true, Accent.All[0]));
            }
        }
    }
}
