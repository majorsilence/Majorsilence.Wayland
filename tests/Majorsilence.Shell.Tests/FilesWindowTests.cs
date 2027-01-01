using System.Diagnostics;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Majorsilence.Shell.Files;
using SkiaSharp;
using Xunit;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell.Tests
{
    // The file window and the desktop's icons on the real compositor. One test: the Forms backend is the whole process's.
    [System.Runtime.Versioning.SupportedOSPlatform ("linux")]
    public sealed class FilesWindowTests : IDisposable
    {
        private const uint Left = 0x110, Right = 0x111;
        private const uint Escape = 1, Backspace = 14, F = 33, X = 45, C = 46, V = 47, B = 48, Enter = 28, Delete = 111, F2 = 60;
        private const uint Shift = 1, Control = 4;

        private readonly string _root = Directory.CreateTempSubdirectory ("files").FullName;

        public void Dispose () => Directory.Delete (_root, recursive: true);

        private string Make (string path, string text = "words")
        {
            var full = Path.Combine (_root, path);
            Directory.CreateDirectory (Path.GetDirectoryName (full)!);
            File.WriteAllText (full, text);
            return full;
        }

        [Fact]
        public void FilesAreFoundOpenedMovedAndThrownAwayFromTheWindowAndTheDesktop ()
        {
            using var host = new CompositorHost (1000, 700);
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();

            FilesWindow? shown = null;
            string Now () => shown is null ? "" : $"{shown.At}: {shown.Status}; {string.Join (", ", shown.View.Items.Select (i => i.Name))}; chosen {string.Join (", ", shown.View.Picked.Select (i => i.Name))}";

            void Until (Func<bool> condition, string what = "")
            {
                var clock = Stopwatch.StartNew ();
                while (!condition ()) {
                    Assert.True (clock.Elapsed < TimeSpan.FromSeconds (10), $"Timed out. {what} {Now ()}");
                    backend.DoEvents ();
                    Thread.Sleep (5);
                }
            }

            // Keys go where the compositor sends them, which follows a new window a moment after it is shown.
            bool InFront (string title) => host.Invoke (() => host.Compositor.Active?.Title == title);

            void Press (double x, double y, uint button = Left, int times = 1) => host.Do (compositor => {
                compositor.Seat.PointerMoved (x, y);
                for (var i = 0; i < times; i++) {
                    compositor.Seat.PointerButton (button, true);
                    compositor.Seat.PointerButton (button, false);
                }
            });

            // Modifiers are said apart from the keys that make them, as xkbcommon works them out.
            void Type (uint held, params uint[] keys) => host.Do (compositor => {
                compositor.Seat.Modifiers (held, 0, 0, 0);
                foreach (var key in keys) {
                    compositor.Seat.Key (key, true);
                    compositor.Seat.Key (key, false);
                }

                compositor.Seat.Modifiers (0, 0, 0, 0);
            });

            // To look at, where asked for.
            void Picture (string name)
            {
                if (Environment.GetEnvironmentVariable ("PANEL_PICTURES") is not { Length: > 0 } folder)
                    return;
                var clock = Stopwatch.StartNew ();
                Until (() => clock.ElapsedMilliseconds > 700);
                host.Do (compositor => {
                    using var file = File.Create (Path.Combine (folder, name + ".png"));
                    compositor.Picture.Encode (file, SKEncodedImageFormat.Png, 100);
                });
            }

            Make ("home/Documents/Letters/one.txt");
            Make ("home/Projects/plan.md");
            foreach (var name in new[] { "Budget 2026.xlsx", "a.txt", "b.txt", "song.mp3", "A rather long name for a holiday film, second part.mp4", "backup.tar.gz", "notes" })
                Make ("home/" + name);
            using (var drawn = new SKBitmap (600, 400)) {
                using (var canvas = new SKCanvas (drawn))
                    canvas.Clear (SKColors.Orange);
                using var png = drawn.Encode (SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes (Path.Combine (_root, "home/sunset.png"), png.ToArray ());
            }

            var home = Path.Combine (_root, "home");
            var desk = Path.Combine (_root, "home/Desktop");
            Directory.CreateDirectory (desk);
            Make ("home/Desktop/todo.txt");
            Make ("home/Desktop/editor.desktop", "[Desktop Entry]\nType=Application\nName=Editor\nExec=editor --new\n");
            var trash = new Trash (Path.Combine (_root, "Trash"), () => []);
            var started = new List<string> ();
            string? Start (ProcessStartInfo start)
            {
                started.Add (string.Join (' ', start.ArgumentList.Prepend (start.FileName)));
                return null;
            }

            FilesOptions? saved = null;
            var opened = new List<string> ();
            using var desktop = new Desktop (Color.FromArgb (0x22, 0x66, 0x44), null, () => [], _ => { }, settings: new Settings (), save: _ => { },
                desktopIcons: () => new DesktopIcons (desk, new FileWork (trash, q => q.Show (), Start, e => e.StartInfo ("term")), opened.Add, () => { }));
            desktop.Show ();
            var icons = desktop.Icons!;
            Until (() => icons.View.Items.Count == 4 && icons.View.Height > 400, "icons");
            Assert.Equal (["Home", "Trash", "Editor", "todo.txt"], icons.View.Items.Select (i => i.Name));
            Until (() => icons.Width == FileView.Cell + 16, "narrow");
            // Beside the icons there is only wallpaper.
            var green = new SKColor (0x22, 0x66, 0x44);
            Until (() => host.Pixel (62, Desktop.PanelHeight + 40) != green && host.Pixel (200, 100) == green, "drawn");
            Picture ("files-desktop");

            (double, double) Middle (FileView view, string name, double left, double top)
            {
                var bounds = view.BoundsOf (view.Items.ToList ().FindIndex (i => i.Name == name));
                return (left + bounds.X + bounds.Width / 2.0, top + bounds.Y + 35);
            }

            void OnIcon (string name, uint button = Left, int times = 1)
            {
                var (x, y) = Middle (icons.View, name, 0, Desktop.PanelHeight);
                Press (x, y, button, times);
            }

            OnIcon ("Home", times: 2);
            Until (() => opened.Count == 1, "home opened");
            Assert.Equal (Places.Home, opened[0]);
            OnIcon ("todo.txt", times: 2);
            Until (() => started.Count == 1, "todo opened");
            Assert.Equal ("xdg-open " + Path.Combine (desk, "todo.txt"), started[0]);

            // A menu, which a click elsewhere closes, and the keyboard for what is chosen.
            OnIcon ("todo.txt", Right);
            Picture ("files-desktop-menu");
            Until (() => host.Invoke (() => host.Compositor.Grab is not null), "menu");
            Press (700, 500);
            Until (() => host.Invoke (() => host.Compositor.Grab is null), "menu closed");
            icons.View.Choose ([]);
            OnIcon ("todo.txt");
            Until (() => icons.View.Picked is [{ Name: "todo.txt" }], "chosen");
            Type (0, Delete);
            Until (() => icons.View.Items.Count == 3, "thrown away");
            Assert.Equal (Path.Combine (desk, "todo.txt"), Assert.Single (trash.List ()).Original);
            // What another program puts there appears by itself.
            Make ("home/Desktop/arrived.txt");
            Until (() => icons.View.Items.Any (i => i.Name == "arrived.txt"), "arrived");

            using var window = new FilesWindow (trash, Start, e => e.StartInfo ("term"), new FilesOptions (), o => saved = o);
            shown = window;
            window.Begin (home, []);
            window.Show ();
            Until (() => window.View.Items.Count == 11, "listed");
            Until (() => host.Invoke (() => host.Compositor.Toplevels.Any (w => w.Bounds.Width > 800)), "window up");
            Picture ("files-window");

            (double Left, double Top) At () => host.Invoke (() => {
                var bounds = host.Compositor.Toplevels.First (w => w.Bounds.Width > 800).Bounds;
                return ((double) bounds.Left + window.View.Left, (double) bounds.Bottom - window.ClientSize.Height + window.View.Top);
            });

            void On (string name, uint button = Left, int times = 1)
            {
                var (left, top) = At ();
                var (x, y) = Middle (window.View, name, left, top);
                Press (x, y, button, times);
            }

            // Into a folder and back up, which chooses where it came from.
            On ("Projects", times: 2);
            Until (() => window.View.Items is [{ Name: "plan.md" }], "in Projects");
            Assert.True (window.Back.Enabled);
            Type (0, Backspace);
            Until (() => window.View.Picked is [{ Name: "Projects" }], "back up");

            // Copied and pasted: a second one, chosen, and the first as it was.
            On ("a.txt");
            Until (() => window.View.Picked is [{ Name: "a.txt" }], "a.txt");
            Type (Control, C, V);
            Until (() => window.View.Picked is [{ Name: "a (2).txt" }], "pasted");
            // Given another name; the box begins with the old one's stem chosen.
            Type (0, F2);
            Until (() => Majorsilence.Forms.Application.OpenForms.OfType<AskWindow> ().Any (a => a.Name_!.Focused) && InFront ("Rename"), "asked");
            Picture ("files-rename");
            Type (0, X, B, Enter);
            Until (() => window.View.Picked is [{ Name: "xb.txt" }] && InFront ("home"), "renamed");

            // Cut here and pasted there.
            Type (Control, X);
            Until (() => window.View.Faint.Count == 1, "cut");
            On ("Documents", times: 2);
            Until (() => window.View.Items is [{ Name: "Letters" }], "in Documents");
            Type (Control, V);
            Until (() => window.View.Items.Count == 2, "moved");
            Assert.False (File.Exists (Path.Combine (home, "xb.txt")));
            Assert.Equal ("words", File.ReadAllText (Path.Combine (home, "Documents/xb.txt")));

            // Found from above, wherever it is.
            Type (0, Backspace);
            Until (() => window.View.Items.Count == 11, "home again");
            Type (Control, F);
            Until (() => window.Search.Focused, "search");
            Type (0, X, B);
            Until (() => window.View.Items is [{ Name: "xb.txt" }], "found");
            Type (0, Escape);
            Until (() => window.View.Items.Count == 11, "search over");

            // Several with Shift, dragged into a folder.
            On ("a.txt");
            Until (() => window.View.Picked.Count == 1, "one");
            host.Do (c => c.Seat.Modifiers (Shift, 0, 0, 0));
            On ("b.txt");
            host.Do (c => c.Seat.Modifiers (0, 0, 0, 0));
            Until (() => window.View.Picked.Count >= 2, "several");
            window.View.Choose ([Path.Combine (home, "a.txt"), Path.Combine (home, "b.txt")]);
            var (l, t) = At ();
            var (from, to) = (Middle (window.View, "b.txt", l, t), Middle (window.View, "Projects", l, t));
            host.Do (c => {
                c.Seat.PointerMoved (from.Item1, from.Item2);
                c.Seat.PointerButton (Left, true);
                c.Seat.PointerMoved (from.Item1 - 20, from.Item2 - 5);
                c.Seat.PointerMoved (to.Item1, to.Item2);
                c.Seat.PointerButton (Left, false);
            });
            Until (() => File.Exists (Path.Combine (home, "Projects/b.txt")) && File.Exists (Path.Combine (home, "Projects/a.txt")), "dragged");
            Until (() => window.View.Items.Count == 9, "gone from here");

            // The list, by name backwards.
            window.Layout_.PerformClick ();
            Assert.Equal (FileLayout.List, saved!.Layout);
            Picture ("files-list");
            Look.Apply (new Palette (false, Accent.Named ("blue")));
            window.Recolour ();
            Assert.Equal (Palette.Current.Ink, window.View.BackColor);
            // A colour chosen in the settings is taken up by a window that is open.
            var settings = Path.Combine (Directory.CreateDirectory (Path.Combine (home, ".chosen")).FullName, "settings");
            window.Follow (Path.GetDirectoryName (settings)!, () => Palette.For (Settings.Load (settings), null));
            new Settings { Appearance = Appearance.Light, Accent = "#ff8800" }.Save (settings);
            Until (() => Palette.Current.Accent.Name == "#ff8800", "the accent");
            new Settings { Appearance = Appearance.Light, Accent = "orange" }.Save (settings);
            Until (() => Palette.Current.Accent.Name == "orange", "another accent");
            window.View.Arrangement = FileLayout.Icons;
            Picture ("files-light");

            // For good only after asking, and not if the answer is no, which is what Enter means here.
            On ("notes");
            Until (() => window.View.Picked is [{ Name: "notes" }], "notes");
            Type (Shift, Delete);
            Until (() => Majorsilence.Forms.Application.OpenForms.OfType<AskWindow> ().Any (a => a.No.Focused) && InFront ("Delete for good?"), "asked to delete");
            Picture ("files-delete");
            Type (0, Escape);
            Until (() => !Majorsilence.Forms.Application.OpenForms.OfType<AskWindow> ().Any () && InFront ("home"), "not deleted");
            Assert.True (File.Exists (Path.Combine (home, "notes")));

            // The trash, and out of it.
            window.Go (Places.Trash);
            Until (() => window.View.Items is [{ Name: "todo.txt" }], "trash");
            window.Work.Restore (window.View.Items);
            Until (() => File.Exists (Path.Combine (desk, "todo.txt")) && window.View.Items.Count == 0, "put back");
            Picture ("files-trash");
            window.Close ();
            Look.Apply (new Palette (true, Accent.All[0]));
        }
    }
}
