using System.Diagnostics;
using Majorsilence.Compositor;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Xunit;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell.Tests
{
    public sealed class PanelSettingsTests
    {
        [Fact]
        public void ThePanelGoesWhereItIsPutAndTheKeysAreAsChosen ()
        {
            using var host = new CompositorHost (800, 600);
            PanelLink link = null!;
            host.Do (compositor => link = new PanelLink (compositor));
            using var unlink = new Unlink (host, () => link.Dispose ());
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();

            var saved = new List<Settings> ();
            using var desktop = new Desktop (Color.Black, null, () => [
                new ("Calendar", ["a"], false, "Access and manage your calendars"), new ("Plain", ["b"], false),
                new ("Typography", ["c"], false, "Look at every font there is, and a good deal more than fits in one line here")
            ], _ => { }, windows: link,
                battery: () => "On battery 80%", save: saved.Add);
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

            void Settle ()
            {
                for (var i = 0; i < 60; i++) {
                    backend.DoEvents ();
                    Thread.Sleep (10);
                }
            }

            void Picture (string name)
            {
                if (Environment.GetEnvironmentVariable ("PANEL_PICTURES") is not { } folder)
                    return;

                Settle ();
                host.Do (compositor => {
                    using var file = File.Create (Path.Combine (folder, name + ".png"));
                    compositor.Picture.Encode (file, SkiaSharp.SKEncodedImageFormat.Png, 100);
                });
            }

            SkiaSharp.SKRectI Work ()
            {
                var area = SkiaSharp.SKRectI.Empty;
                host.Do (compositor => area = compositor.WorkArea);
                return area;
            }

            Until (() => Work () == new SkiaSharp.SKRectI (0, 36, 800, 600));

            // A shortcut of the desktop's own.
            var asked = new List<Shortcut> ();
            link.Asked += asked.Add;
            void Press (uint key, uint modifiers) => host.Do (compositor => {
                compositor.Seat.Modifiers (modifiers, 0, 0, 0);
                compositor.Seat.Key (key, true);
                compositor.Seat.Key (key, false);
                compositor.Seat.Modifiers (0, 0, 0, 0);
            });

            Press (30, Chord.Super);
            Until (() => asked.Count == 1);
            Assert.Equal (Shortcut.Launcher, asked[0]);

            desktop.OpenSettings ();
            var window = desktop.SettingsOpen!;
            Until (() => window.Visible);
            Picture ("settings");

            // New keys are taken from what is pressed, and then do what they were given to.
            window.ShowPage (SettingsPage.Shortcuts);
            window.Bindings[Shortcut.Calendar].PerformClick ();
            // Asking crosses to the compositor's thread.
            Settle ();
            Press (37, Chord.Control | Chord.Alt);
            Until (() => saved.Count == 1);
            Assert.Equal ("Ctrl+Alt+K", saved[0].Keys[Shortcut.Calendar].ToString ());
            Settle ();
            Press (37, Chord.Control | Chord.Alt);
            Until (() => asked.Count == 2);
            Assert.Equal (Shortcut.Calendar, asked[1]);

            window.ShowPage (SettingsPage.General);
            window.Positions[PanelPosition.Bottom].PerformClick ();
            Until (() => Work () == new SkiaSharp.SKRectI (0, 0, 800, 564));
            Picture ("bottom");

            window.Positions[PanelPosition.Left].PerformClick ();
            Until (() => Work () == new SkiaSharp.SKRectI (44, 0, 800, 600));
            Picture ("left");

            window.Positions[PanelPosition.Right].PerformClick ();
            window.Floating.PerformClick ();
            window.Larger.PerformClick ();
            window.Larger.PerformClick ();
            window.Larger.PerformClick ();
            window.Fainter.PerformClick ();
            window.Fainter.PerformClick ();
            window.Fainter.PerformClick ();
            // 48 wide and 8 off the edge.
            Until (() => Work () == new SkiaSharp.SKRectI (0, 0, 744, 600));
            Picture ("floating-right");

            window.Positions[PanelPosition.Top].PerformClick ();
            Until (() => Work () == new SkiaSharp.SKRectI (0, 56, 800, 600));
            Picture ("floating-top");

            window.Close ();
            Until (() => desktop.SettingsOpen is null);
            desktop.ToggleLauncher ();
            Settle ();
            Picture ("launcher");
            desktop.ToggleLauncher ();
            Until (() => desktop.Launcher is null);
            Assert.Empty (host.Failures);
        }

        private sealed class Unlink (CompositorHost host, Action dispose) : IDisposable
        {
            public void Dispose () => host.Do (_ => dispose ());
        }
    }
}
