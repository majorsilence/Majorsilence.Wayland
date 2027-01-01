using System.Collections.Concurrent;
using System.Diagnostics;
using Majorsilence.Compositor;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Xunit;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell.Tests
{
    public sealed class ComputerSettingsTests
    {
        [Fact]
        public void WhatIsChosenForTheScreenPointerAndKeyboardReachesTheCompositor ()
        {
            using var host = new CompositorHost (1280, 800);
            var applied = new ConcurrentQueue<Preferences> ();
            host.Do (compositor => {
                compositor.Machine = new Preferences {
                    Layout = "gb", Tap = true, NaturalScroll = false, Speed = 0, Scale = 100, SharpX11 = true, BlankAfter = 5, LockAfter = 10
                };
                compositor.Configure = applied.Enqueue;
            });
            PanelLink link = null!;
            host.Do (compositor => link = new PanelLink (compositor));
            try {
                using var backend = new WaylandPlatformBackend (host.ConnectWindows);
                Platform.Backend = backend;
                backend.Initialize ();

                var saved = new List<Settings> ();
                using var desktop = new Desktop (Color.Black, null, () => [], _ => { }, windows: link, save: saved.Add,
                    settings: new Settings { Preferences = new Preferences { Tap = false } });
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

                // What was chosen before is in force from the start, over how the session was started.
                Until (() => !applied.IsEmpty);
                Assert.Equal (host.Compositor.Machine with { Tap = false }, applied.Last ());

                desktop.OpenSettings ();
                var window = desktop.SettingsOpen!;
                // Nothing is cut off at the foot, though the title bar takes some of the window's height.
                Assert.All (window.Sheets.Values.SelectMany (sheet => sheet.Controls.Cast<Control> ()),
                    c => Assert.True (window.Sheets[SettingsPage.General].Top + c.Bottom <= window.ClientSize.Height, $"{c.Text} ends at {c.Bottom}"));
                window.ShowPage (SettingsPage.Computer);
                void Press (string key) => ((Button) window.Devices[key]).PerformClick ();

                Press ("scale.more");
                Press ("sharp-x11");
                Press ("blank.less");
                Press ("lock.more");
                Press ("speed.more");
                Press ("natural");
                Assert.Equal (("125%", "2 minutes", "15 minutes", "+2", "On"), (window.Devices["scale"].Text,
                    window.Devices["blank"].Text, window.Devices["lock"].Text, window.Devices["speed"].Text, window.Devices["natural"].Text));
                var wanted = new Preferences {
                    Layout = "gb", Tap = false, NaturalScroll = true, Speed = 2, Scale = 125, SharpX11 = false, BlankAfter = 2, LockAfter = 15
                };
                Until (() => applied.Last () == wanted);
                Assert.Equal (wanted with { Layout = null }, saved[^1].Preferences);

                // Round past the longest wait is never, and back.
                for (var i = 0; i < 4; i++)
                    Press ("lock.more");
                Assert.Equal ("Never", window.Devices["lock"].Text);
                Press ("lock.less");
                Assert.Equal ("60 minutes", window.Devices["lock"].Text);

                // Tiling is turned on from its own page, and reaches the compositor.
                window.ShowPage (SettingsPage.Windows);
                Press ("tiling");
                Press ("tiling.layout.2");
                Press ("tiling.main.more");
                Press ("tiling.gap.less");
                Until (() => host.Invoke (() => host.Compositor.Tiling) == new Tiling { On = true, Layout = TileLayout.Grid, Main = 55, Gap = 4 });
                Assert.Equal (("On", "55%", "4"), (window.Devices["tiling"].Text, window.Devices["tiling.main"].Text, window.Devices["tiling.gap"].Text));
                if (Environment.GetEnvironmentVariable ("PANEL_PICTURES") is { } pictures) {
                    for (var i = 0; i < 60; i++) {
                        backend.DoEvents ();
                        Thread.Sleep (10);
                    }

                    host.Do (compositor => {
                        using var file = File.Create (Path.Combine (pictures, "tiling.png"));
                        compositor.Picture.Encode (file, SkiaSharp.SKEncodedImageFormat.Png, 100);
                    });
                }

                window.ShowPage (SettingsPage.Computer);
                if (Environment.GetEnvironmentVariable ("PANEL_PICTURES") is { } folder) {
                    for (var i = 0; i < 60; i++) {
                        backend.DoEvents ();
                        Thread.Sleep (10);
                    }

                    host.Do (compositor => {
                        using var file = File.Create (Path.Combine (folder, "computer.png"));
                        compositor.Picture.Encode (file, SkiaSharp.SKEncodedImageFormat.Png, 100);
                    });
                }

                Assert.Empty (host.Failures);
            } finally {
                host.Do (_ => link.Dispose ());
            }
        }
    }
}
