using Majorsilence.Forms;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Majorsilence.Wayland.Windowing;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell.Files
{
    /// <summary>
    /// The person's home, the trash and what is in their Desktop folder, over the wallpaper. Only as wide as the
    /// icons need: a surface the size of the screen would cost more memory than all the rest of the panel.
    /// </summary>
    internal sealed class DesktopIcons : Form
    {
        // Past this they are in the folder, and would only be in the way here.
        private const int MostColumns = 12;

        private readonly string? _folder;
        private readonly FolderWatch _watch;
        private readonly Action<string> _open;
        private ContextMenu? _menu;
        private IReadOnlyList<string> _wanted = [];
        private int _reading;

        /// <param name="folder">What is shown besides home and the trash; null for no more.</param>
        /// <param name="open">Opens a folder or the trash in the file manager.</param>
        /// <param name="settings">Opens the desktop's settings.</param>
        public DesktopIcons (string? folder, FileWork work, Action<string> open, Action settings)
        {
            (_folder, _open, Work) = (folder, open, work);
            Text = "Desktop icons";
            BackColor = System.Drawing.Color.Transparent;
            KeyPreview = true;
            View = new FileView (FileLayout.Desktop) { Dock = DockStyle.Fill, AccessibleName = "Desktop icons" };
            Controls.Add (View);
            ClientSize = new Size (Width_ (1), 400);
            View.Opened += Open;
            View.MenuWanted += at => {
                _menu?.Dispose ();
                _menu = FileMenu.Show (View, at, work, _folder, Open, ("Open in Files", () => open (_folder ?? Places.Home)), ("Settings", settings));
            };
            View.Dropped += into => {
                var paths = View.Picked.Where (Real).Select (i => i.Path).ToArray ();
                if (into.Kind == FileKind.Trash)
                    work.ToTrash (View.Picked.Where (Real).ToArray ());
                else if (paths.Length > 0)
                    work.Bring (paths, into.Path, move: true);
            };
            View.Brought += (paths, into) => {
                if (into?.Kind != FileKind.Trash && (into?.Path ?? _folder) is { } to)
                    work.Bring (paths, to, move: false);
            };
            work.Done += Read;
            KeyDown += (_, e) => {
                if (e.KeyCode == Keys.F5)
                    Read ([]);
                else
                    FileMenu.Key (e, View, work, _folder);
            };
            // As the screen or the panel changes, so does how many fit down it.
            SizeChanged += (_, _) => Fit ();
            _watch = new FolderWatch (() => Read ([]));
            _watch.Watch (folder);
            FormClosed += (_, _) => {
                _watch.Dispose ();
                work.Dispose ();
                _menu?.Dispose ();
            };
            WaylandApplication.ShowAsLayer (this, new LayerOptions {
                Name = "icons",
                Layer = Layer.Bottom,
                Anchor = Edges.Left | Edges.Top | Edges.Bottom,
                Keyboard = KeyboardInteractivity.OnDemand
            });
            Read ([]);
        }

        public FileView View { get; }

        public FileWork Work { get; }

        private static bool Real (FileItem item) => item.Kind is not (FileKind.Home or FileKind.Trash);

        private static int Width_ (int columns) => columns * FileView.Cell + 16;

        private void Read (IReadOnlyList<string> choose)
        {
            if (IsDisposed)
                return;

            if (choose.Count > 0)
                _wanted = choose;
            var (here, reading, folder) = (Platform.Backend, ++_reading, _folder);
            _ = Task.Run (() => {
                List<FileItem> items = [new (Places.Home, "Home", FileKind.Home, 0, default), new (Places.Trash, "Trash", FileKind.Trash, 0, default)];
                if (folder is not null) {
                    try {
                        items.AddRange (FileItem.Sort (FileItem.In (folder, hidden: false).Select (Named), FileOrder.Name));
                    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                        // No folder, no more icons.
                    }
                }

                here.Post (() => {
                    if (reading != _reading || IsDisposed)
                        return;

                    View.Faint = Work.Cut;
                    View.Show (items);
                    Fit ();
                    var chosen = _wanted.Intersect (items.Select (i => i.Path)).ToArray ();
                    _wanted = [];
                    if (chosen.Length > 0)
                        View.Choose (chosen);
                });
            });
        }

        // An application by its own name, not its file's.
        private static FileItem Named (FileItem item)
            => item.Path.EndsWith (".desktop", StringComparison.OrdinalIgnoreCase)
                && FileOpener.Program (item.Path, [], Environment.GetEnvironmentVariable ("LANG") ?? "en").Entry is { } entry ? item with { Name = entry.Name } : item;

        private void Fit ()
        {
            var columns = Math.Clamp ((View.Items.Count + FileView.Rows (ClientSize.Height) - 1) / FileView.Rows (ClientSize.Height), 1, MostColumns);
            if (ClientSize.Width != Width_ (columns))
                ClientSize = new Size (Width_ (columns), ClientSize.Height);
        }

        private void Open (FileItem item)
        {
            if (item.IsFolder)
                _open (item.Path);
            else
                Work.Open (item);
        }
    }
}
