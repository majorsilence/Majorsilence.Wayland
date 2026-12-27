using System.Diagnostics;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using SkiaSharp;
using Xunit;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell.Tests
{
    // The shell on the real compositor. One test: the Forms backend is the whole process's.
    public sealed class DesktopTests
    {
        private const uint Left = 0x110;
        private const uint Escape = 1, E = 18, T = 20, Enter = 28, Down = 108;

        [Fact]
        public void ThePanelOpensALauncherThatStartsWhatIsTyped ()
        {
            using var host = new CompositorHost (800, 600);
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();

            DesktopEntry[] applications = [new ("Editor", ["editor"], false), new ("Terminal", ["term"], false), new ("Text Viewer", ["view"], false)];
            var started = new List<string> ();
            var loggedOut = 0;
            using var desktop = new Desktop (Color.FromArgb (0x22, 0x66, 0x44), null, () => applications, e => started.Add (e.Name),
                new SessionActions (LogOut: () => loggedOut++));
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

            void Click (double x, double y) => host.Do (compositor => {
                compositor.Seat.PointerMoved (x, y);
                compositor.Seat.PointerButton (Left, true);
                compositor.Seat.PointerButton (Left, false);
            });

            void Type (params uint[] keys) => host.Do (compositor => {
                foreach (var key in keys) {
                    compositor.Seat.Key (key, true);
                    compositor.Seat.Key (key, false);
                }
            });

            var wallpaper = new SKColor (0x22, 0x66, 0x44);
            var panel = new SKColor (0x14, 0x19, 0x22);
            Until (() => host.Pixel (400, 599) == wallpaper && host.Pixel (400, 4) == panel);
            Assert.Equal (new System.Drawing.Size (800, 600), desktop.Wallpaper!.Size);
            Assert.Equal (new System.Drawing.Size (800, Desktop.PanelHeight), desktop.Panel.Size);
            Assert.Equal (wallpaper, host.Pixel (400, Desktop.PanelHeight));

            // Open, and close again from the keyboard.
            Click (26, 18);
            Until (() => desktop.Launcher is not null && host.Pixel (200, 300) != wallpaper);
            Until (() => desktop.Launcher!.Search.Focused);
            Type (Escape);
            Until (() => desktop.Launcher is null && host.Pixel (200, 300) == wallpaper);

            // Typing narrows the list; the arrows choose within it.
            Click (26, 18);
            Until (() => desktop.Launcher is not null && desktop.Launcher.Search.Focused && host.Pixel (200, 300) != wallpaper);
            Type (T, E);
            Until (() => desktop.Launcher!.Search.Text == "te");
            Assert.Equal (new[] { "Terminal", "Text Viewer" }, desktop.Launcher!.List.Items.Cast<object> ().Select (i => i.ToString ()));
            Type (Down, Enter);
            Until (() => desktop.Launcher is null);

            Assert.Equal (new[] { "Text Viewer" }, started);

            // The power button, at the right of the panel, offers only what it was given.
            Click (776, 18);
            Until (() => desktop.Menu is not null && host.Pixel (680, 61) != wallpaper);
            var item = Assert.Single (desktop.Menu!.Items);
            Assert.Equal ("Log out", item.Text);

            // Once asks, and twice does it.
            Click (680, 61);
            Until (() => item.Text == "Log out now?");
            Assert.Equal (0, loggedOut);
            Click (680, 61);
            // Gone from the screen too, or the next one would seem to be there before it is.
            Until (() => desktop.Menu is null && host.Pixel (600, 61) == wallpaper);
            Assert.Equal (1, loggedOut);

            Click (776, 18);
            // The menu's own colour: an old frame can still have something of the last one where its words were.
            Until (() => desktop.Menu?.Items[0].Focused == true && host.Pixel (600, 61) == new SKColor (0x1c, 0x23, 0x30));
            Type (Escape);
            Until (() => desktop.Menu is null);
            Assert.Empty (host.Failures);
        }

        [Fact]
        public void ThePanelListsTheWindowsAndSwitchesBetweenThemAndTheWorkspaces ()
        {
            using var host = new CompositorHost (800, 600);
            using var link = new Disposer (host);
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();

            using var desktop = new Desktop (Color.Black, null, () => [], _ => { }, windows: link.Link);
            desktop.Show ();
            var tasks = desktop.Tasks!;

            void Until (Func<bool> condition)
            {
                var clock = Stopwatch.StartNew ();
                while (!condition ()) {
                    Assert.True (clock.Elapsed < TimeSpan.FromSeconds (10), "Timed out.");
                    backend.DoEvents ();
                    Thread.Sleep (5);
                }
            }

            void Click (Majorsilence.Forms.Button button, uint with = Left)
            {
                var at = button.PointToScreen (new System.Drawing.Point (button.Width / 2, button.Height / 2));
                var from = desktop.Panel.PointToScreen (System.Drawing.Point.Empty);
                host.Do (compositor => {
                    // The panel is at the top left of the output.
                    compositor.Seat.PointerMoved (at.X - from.X, at.Y - from.Y);
                    compositor.Seat.PointerButton (with, true);
                    compositor.Seat.PointerButton (with, false);
                });
            }

            Majorsilence.Forms.Form Window (string title)
            {
                var form = new Majorsilence.Forms.Form { Text = title, Size = new System.Drawing.Size (200, 150) };
                form.Show ();
                return form;
            }

            Until (() => tasks.Workspaces.Count == 4);
            Assert.Empty (tasks.Windows);

            using var first = Window ("First");
            Until (() => tasks.Windows.Count == 1);
            using var second = Window ("Second");
            Until (() => tasks.Windows.Count == 2);
            Assert.Equal (["First", "Second"], link.Link.Current.Windows.Select (w => w.Title));
            Assert.True (link.Link.Current.Windows[1].Active);

            // Listed in the order they opened, whichever is on top.
            Click (tasks.Windows[link.Link.Current.Windows[0].Id]);
            Until (() => link.Link.Current.Windows[0].Active);
            Assert.Equal (["First", "Second"], link.Link.Current.Windows.Select (w => w.Title));

            Until (() => tasks.Workspaces[1].Width > 0);
            Click (tasks.Workspaces[1]);
            Until (() => link.Link.Current.Workspace == 1 && tasks.Windows.Count == 0);
            Assert.Equal (1, link.Link.Current.Occupied);

            Click (tasks.Workspaces[0]);
            Until (() => tasks.Windows.Count == 2);

            // A brightness key: a word on where it now is, which then goes by itself.
            host.Do (compositor => compositor.Adjust (LevelKind.Brightness, 40));
            Until (() => desktop.Level is not null);
            Assert.Equal ("Brightness 40%", desktop.Level!.Message);
            Until (() => desktop.Level is null);

            // The right button asks what to do with a window, and does not also switch to it.
            var active = link.Link.Current.Windows.Single (w => w.Active).Id;
            var id = link.Link.Current.Windows.Single (w => !w.Active).Id;
            Until (() => tasks.Windows[id].Width > 0);
            Click (tasks.Windows[id], 0x111);
            Until (() => desktop.WindowMenu is not null);
            Assert.Equal (["Minimize", "Close", "Force close"], desktop.WindowMenu!.Items.Select (b => b.Text));
            Assert.Equal (active, link.Link.Current.Windows.Single (w => w.Active).Id);

            desktop.WindowMenu.Items[0].PerformClick ();
            Until (() => desktop.WindowMenu is null && link.Link.Current.Windows.Single (w => w.Id == id).Minimized);
            Until (() => tasks.Windows[id].Width > 0);
            Click (tasks.Windows[id], 0x111);
            Until (() => desktop.WindowMenu is not null);
            Assert.Equal ("Show", desktop.WindowMenu!.Items[0].Text);

            // Forcing asks first. The window is this program's own, so it is only closed, never killed.
            desktop.WindowMenu.Items[2].PerformClick ();
            Assert.NotNull (desktop.WindowMenu);
            var closed = false;
            (id == link.Link.Current.Windows[0].Id ? first : second).FormClosed += (_, _) => closed = true;
            desktop.WindowMenu!.Items[2].PerformClick ();
            Until (() => closed && tasks.Windows.Count == 1);
            Assert.Empty (host.Failures);
        }

        // Made and unmade on the compositor's thread, before the compositor goes.
        private sealed class Disposer (CompositorHost host) : IDisposable
        {
            public Majorsilence.Compositor.PanelLink Link { get; } = host.Invoke (() => new Majorsilence.Compositor.PanelLink (host.Compositor));

            public void Dispose () => host.Do (_ => Link.Dispose ());
        }
    }
}
