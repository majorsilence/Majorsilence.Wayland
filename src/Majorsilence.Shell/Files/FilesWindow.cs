using System.Diagnostics;
using Majorsilence.Forms;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell.Files
{
    /// <summary>The file manager's window.</summary>
    internal sealed class FilesWindow : Form
    {
        private const int Top_ = 52, Side = 184, Foot = 30, Pad = 8, Item = 34, Most = 2000;

        private readonly Panel _side = new ();
        private readonly Panel _bar = new ();
        private readonly Label _status = new ();
        private FolderWatch? _settings;
        private readonly FolderWatch _watch;
        private readonly Action<FilesOptions> _save;
        private readonly Stack<string> _back = new (), _forward = new ();
        private FilesOptions _options;
        private CancellationTokenSource? _looking;
        private bool _backwards, _showing;
        private long? _toldAt;
        // What to choose once the folder has been read.
        private IReadOnlyList<string> _wanted = [];
        private ContextMenu? _menu;

        /// <param name="open">Starts a program; says what went wrong, or null.</param>
        /// <param name="program">How to start an application.</param>
        /// <param name="save">Keeps how the window is left.</param>
        public FilesWindow (Trash trash, Func<ProcessStartInfo, string?> open, Func<DesktopEntry, ProcessStartInfo> program, FilesOptions options, Action<FilesOptions> save)
        {
            (_options, _save) = (options, save);
            Text = "Files";
            KeyPreview = true;
            MinimumSize = new Size (520, 320);
            ClientSize = new Size (920, 600);
            Work = new FileWork (trash, question => WaylandApplication.ShowOver (question, this), open, program);
            Work.Told += text => Say (text);
            Work.Done += chosen => Reload (chosen);
            _watch = new FolderWatch (() => {
                if (!Work.Busy)
                    Reload ();
            });

            View = new FileView (options.Layout) { Order = options.Order };
            Back = Tool (Glyph.Back, "Back", () => Travel (_back, _forward));
            Forward = Tool (Glyph.Forward, "Forward", () => Travel (_forward, _back));
            Up = Tool (Glyph.Up, "Up", GoUp);
            Path_.Wanted += path => Go (path);
            Path_.TypeWanted += Type;
            _bar.Controls.Add (Path_);
            Typed = Box ("A folder to go to");
            Search = Box ("Search in this folder");
            Search.TextChanged += (_, _) => Reload ();
            Finder = Tool (Glyph.Find, "Search", () => Find (!Search.Visible));
            Layout_ = Tool (Glyph.List, "Icons or list", () => Set (_options with { Layout = View.Arrangement == FileLayout.Icons ? FileLayout.List : FileLayout.Icons }));
            NewFolder = Tool (Glyph.NewFolder, "New folder", () => {
                if (Folder is { } folder)
                    Work.NewFolder (folder);
            });
            More = Tool (Glyph.More, "More", () => ShowMore ());
            View.Opened += Open;
            View.Chosen += () => Say ();
            View.MenuWanted += at => {
                _menu?.Dispose ();
                _menu = FileMenu.Show (View, at, Work, Folder, Open, (options.Hidden ? "Hide hidden files" : "Show hidden files", ToggleHidden));
            };
            View.OrderWanted += order => {
                _backwards = View.Order == order && !_backwards;
                Set (_options with { Order = order });
            };
            View.Dropped += into => Work.Bring (View.Picked.Select (i => i.Path).ToArray (), into.Path, move: true);
            View.Brought += (paths, into) => {
                if ((into?.Path ?? Folder) is { } folder)
                    Work.Bring (paths, folder, move: false);
            };
            _status.StyleClasses.Add ("muted");
            Controls.Add (_bar);
            Controls.Add (_side);
            Controls.Add (View);
            Controls.Add (_status);
            SizeChanged += (_, _) => Arrange ();
            KeyDown += OnKey;
            Shown += (_, _) => View.Focus ();
            FormClosed += (_, _) => {
                _looking?.Cancel ();
                _watch.Dispose ();
                _settings?.Dispose ();
                Work.Dispose ();
                _menu?.Dispose ();
            };
            Recolour ();
            Arrange ();
        }

        public FileWork Work { get; }

        public FileView View { get; }

        public PathBar Path_ { get; } = new ();

        public Button Back { get; }

        public Button Forward { get; }

        public Button Up { get; }

        public Button Finder { get; }

        public Button Layout_ { get; }

        public Button NewFolder { get; }

        public Button More { get; }

        /// <summary>Where a path is typed, while it is.</summary>
        public TextBox Typed { get; }

        public TextBox Search { get; }

        public List<Button> Side_ { get; } = new ();

        /// <summary>Where it is, or <see cref="Places.Trash"/>.</summary>
        public string At { get; private set; } = Places.Home;

        /// <summary>The folder shown, or null for the trash.</summary>
        private string? Folder => At == Places.Trash ? null : At;

        public string Status => _status.Text;

        private GlyphButton Tool (Glyph glyph, string name, Action act)
        {
            var button = new GlyphButton (glyph) { AccessibleName = name };
            button.Click += (_, _) => act ();
            _bar.Controls.Add (button);
            return button;
        }

        private TextBox Box (string placeholder)
        {
            var box = new TextBox { Placeholder = placeholder, Padding = new Padding (10, 0, 10, 0), Visible = false };
            _bar.Controls.Add (box);
            return box;
        }

        private void Arrange ()
        {
            var (width, height) = (ClientSize.Width, ClientSize.Height);
            _bar.SetBounds (0, 0, width, Top_);
            var x = Pad;
            foreach (var button in (Button[]) [Back, Forward, Up]) {
                button.SetBounds (x, (Top_ - Item) / 2, Item, Item);
                x += Item + 2;
            }

            var end = width - Pad;
            foreach (var button in (Button[]) [More, NewFolder, Layout_, Finder]) {
                end -= Item;
                button.SetBounds (end, (Top_ - Item) / 2, Item, Item);
                end -= 2;
            }

            if (Search.Visible) {
                var room = Math.Min (240, (end - x) / 2);
                Search.SetBounds (end - room, (Top_ - Item) / 2, room - 4, Item);
                end -= room + 4;
            }

            foreach (var control in (Control[]) [Path_, Typed])
                control.SetBounds (x + 6, (Top_ - Item) / 2, Math.Max (40, end - x - 10), Item);
            _side.SetBounds (0, Top_, Side, Math.Max (0, height - Top_));
            View.SetBounds (Side, Top_, Math.Max (1, width - Side), Math.Max (1, height - Top_ - Foot));
            _status.SetBounds (Side + 14, height - Foot, Math.Max (1, width - Side - 28), Foot - 4);
        }

        /// <summary>The colours have changed.</summary>
        public void Recolour ()
        {
            _side.BackColor = Palette.Current.Slate;
            View.BackColor = Palette.Current.Ink;
            Invalidate (true);
        }

        /// <summary>Keeps to the colours that are <paramref name="wanted"/> as what is in the folder of settings changes.</summary>
        public void Follow (string folder, Func<Palette> wanted)
        {
            _settings?.Dispose ();
            _settings = new FolderWatch (() => Wear (wanted ()));
            _settings.Watch (folder);
        }

        /// <summary>Changes to these colours, if they are not those it has.</summary>
        public void Wear (Palette palette)
        {
            if (IsDisposed || palette == Palette.Current)
                return;

            Look.Apply (palette);
            Recolour ();
            // What it is asking, or its own menu.
            foreach (var other in Application.OpenForms.OfType<Form> ().Where (f => f != this).ToArray ())
                other.Invalidate (true);
        }

        // The places at the side, as they are now: drives come and go.
        private void ShowPlaces ()
        {
            var places = Places.All ();
            if (Side_.Count != places.Count || Side_.Where ((b, i) => ((PlaceButton) b).Place != places[i]).Any ()) {
                foreach (var old in Side_) {
                    _side.Controls.Remove (old);
                    old.Dispose ();
                }

                Side_.Clear ();
                var top = Pad;
                foreach (var place in places) {
                    // The folders, then the rest.
                    if (place.Kind == FileKind.Trash)
                        top += 10;
                    var button = new PlaceButton (place);
                    button.SetBounds (Pad, top, Side - 2 * Pad, Item);
                    button.Click += (_, _) => Go (place.Path);
                    _side.Controls.Add (button);
                    Side_.Add (button);
                    top += Item + 2;
                }
            }

            foreach (var button in Side_) {
                button.StyleClasses.Remove ("current");
                if (((PlaceButton) button).Place.Path == At)
                    button.StyleClasses.Add ("current");
            }
        }

        private void Travel (Stack<string> from, Stack<string> to)
        {
            if (from.Count == 0)
                return;

            var here = At;
            to.Push (here);
            Turn (from.Pop (), [here]);
        }

        private void GoUp ()
        {
            if (Folder is { } folder && Path.GetDirectoryName (folder) is { } parent)
                Go (parent, [folder]);
        }

        /// <summary>Goes to a folder, or to the trash.</summary>
        /// <param name="choose">What to choose there.</param>
        public void Go (string path, IReadOnlyList<string>? choose = null)
        {
            if (path != Places.Trash)
                path = Path.TrimEndingDirectorySeparator (Path.GetFullPath (path));
            if (path != At || _back.Count == 0 && _forward.Count == 0 && View.Items.Count == 0) {
                if (path != At)
                    _back.Push (At);
                _forward.Clear ();
            }

            Turn (path, choose ?? []);
        }

        /// <summary>The first folder shown, with nothing to go back to.</summary>
        public void Begin (string path, IReadOnlyList<string> choose) => Turn (path, choose);

        private void Turn (string path, IReadOnlyList<string> choose)
        {
            At = path;
            // Quietly: the folder is about to be read anyway.
            if (Search.Visible)
                (Search.Visible, Search.Text) = (false, string.Empty);
            Typed.Visible = false;
            Path_.Visible = true;
            Path_.Show (path);
            Text = path == Places.Trash ? "Trash" : path == Places.Home ? "Home" : path == "/" ? "Computer" : Path.GetFileName (path);
            Back.Enabled = _back.Count > 0;
            Forward.Enabled = _forward.Count > 0;
            Up.Enabled = Folder is not null and not "/";
            NewFolder.Enabled = Folder is not null;
            Arrange ();
            ShowPlaces ();
            _watch.Watch (Folder);
            Read (choose, fresh: true);
            View.Focus ();
        }

        /// <summary>Reads the folder again.</summary>
        public void Reload (IReadOnlyList<string>? choose = null)
        {
            ShowPlaces ();
            Read (choose ?? [], fresh: false);
        }

        // Away from the window's thread: a folder may be large, or on a disk that is slow or not answering.
        private void Read (IReadOnlyList<string> choose, bool fresh)
        {
            if (IsDisposed)
                return;

            _looking?.Cancel ();
            var looking = _looking = new CancellationTokenSource ();
            // One read may overtake another that had something to choose.
            _wanted = choose.Count > 0 || fresh ? choose : _wanted;
            var (at, options, backwards, words, here) = (At, _options, _backwards, Search.Visible ? Search.Text.Trim () : string.Empty, Platform.Backend);
            View.Empty = string.Empty;
            if (fresh)
                View.Show ([], fresh: true);
            _ = Task.Run (async () => {
                // For somebody still typing.
                if (words.Length > 0)
                    await Task.Delay (200);
                if (looking.IsCancellationRequested)
                    return;

                List<FileItem> items = [];
                var empty = at == Places.Trash ? "The trash is empty" : words.Length > 0 ? "Nothing has that in its name" : "Nothing here";
                try {
                    items = FileItem.Sort (at == Places.Trash ? Trashed (words) : words.Length > 0
                        ? FileItem.Search (at, words, options.Hidden, Most, looking.Token) : FileItem.In (at, options.Hidden), options.Order, backwards);
                } catch (UnauthorizedAccessException) {
                    empty = "You may not look in this folder";
                } catch (DirectoryNotFoundException) {
                    empty = "This folder is not there any more";
                } catch (Exception ex) {
                    empty = ex.Message;
                }

                here.Post (() => {
                    if (looking.IsCancellationRequested || IsDisposed)
                        return;

                    View.Empty = empty;
                    View.Order = options.Order;
                    View.Backwards = backwards;
                    View.Faint = Work.Cut;
                    _showing = true;
                    View.Show (items);
                    var chosen = _wanted.Intersect (items.Select (i => i.Path)).ToArray ();
                    _wanted = [];
                    if (chosen.Length > 0)
                        View.Choose (chosen);
                    _showing = false;
                });
            });
        }

        private List<FileItem> Trashed (string words)
        {
            var items = new List<FileItem> ();
            foreach (var one in Work.Trash.List ()) {
                try {
                    var name = Path.GetFileName (one.Original);
                    if (name.Contains (words, StringComparison.CurrentCultureIgnoreCase))
                        items.Add (FileItem.Of (Unix.Look (one.Path)?.Type == Unix.Folder ? new DirectoryInfo (one.Path) : new FileInfo (one.Path)) with { Name = name, Modified = one.Deleted });
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    // Gone since it was listed.
                }
            }

            return items;
        }

        private void Open (FileItem item)
        {
            if (Folder is null)
                Say ("Put it back first: right click");
            else if (item.IsFolder)
                Go (item.Path);
            else
                Work.Open (item);
        }

        private void Set (FilesOptions options)
        {
            var layout = options.Layout != _options.Layout;
            _options = options;
            if (layout)
                View.Arrangement = options.Layout;
            else
                Reload ();
            _save (options);
        }

        private void ToggleHidden () => Set (_options with { Hidden = !_options.Hidden });

        private void Find (bool on)
        {
            if (Search.Visible == on) {
                if (on)
                    Search.Focus ();
                return;
            }

            Search.Visible = on;
            Arrange ();
            if (on) {
                Search.Focus ();
                return;
            }

            // Which reads the folder again, if there was anything in it.
            Search.Text = string.Empty;
            View.Focus ();
        }

        // The path as text, to be changed.
        private void Type ()
        {
            Typed.Text = Folder ?? string.Empty;
            Path_.Visible = false;
            Typed.Visible = true;
            Typed.Focus ();
            Typed.SelectAll ();
        }

        private void GoTyped ()
        {
            var text = Typed.Text.Trim ();
            var path = text == "~" || text.StartsWith ("~/", StringComparison.Ordinal) ? Places.Home + text[1..] : Path.Combine (Folder ?? Places.Home, text);
            if (text == Places.Trash)
                Go (text);
            else if (Directory.Exists (path))
                Go (path);
            else if (File.Exists (path))
                Go (Path.GetDirectoryName (path)!, [path]);
            else
                Say ($"There is no {path}");
        }

        private void ShowMore ()
        {
            _menu?.Dispose ();
            _menu = new ContextMenu ();
            void Add (string text, Action act, bool on = false) => _menu.Items.Add ((on ? "✓  " : "") + text, null, (_, _) => act ());
            foreach (var (order, text) in ((FileOrder, string)[]) [(FileOrder.Name, "By name"), (FileOrder.Modified, "By date"), (FileOrder.Size, "By size"), (FileOrder.Kind, "By kind")])
                Add (text, () => {
                    _backwards = false;
                    Set (_options with { Order = order });
                }, _options.Order == order);
            _menu.Items.Add (new MenuSeparatorItem ());
            Add ("Hidden files", ToggleHidden, _options.Hidden);
            if (Work.Busy)
                Add ("Stop what is being done", Work.Stop);
            if (Folder is null)
                Add ("Empty the trash…", Work.EmptyTrash);
            _menu.Show (More, new System.Drawing.Point (More.Width - 160, More.Height + 4));
        }

        // What is chosen, or what is here, unless there is something to be told.
        private void Say (string? told = null)
        {
            if (told is not null) {
                _toldAt = Environment.TickCount64;
                _status.Text = TaskList.Verbatim (told);
                return;
            }

            // What was said of the work just done is not wiped away by the look at what came of it.
            if (Work.Busy || _showing && _toldAt is { } at && Environment.TickCount64 - at < 6000)
                return;

            var chosen = View.Picked;
            var of = chosen.Count > 0 ? chosen : View.Items;
            var size = of.Sum (i => i.Size);
            _status.Text = chosen.Count == 1 ? TaskList.Verbatim (chosen[0].Name) + (chosen[0].IsFolder ? "" : $", {FileItem.Describe (size)}")
                : (of.Count == 1 ? "1 item" : $"{of.Count} items") + (chosen.Count > 0 ? " chosen" : "") + (size > 0 ? $", {FileItem.Describe (size)}" : "");
        }

        private void OnKey (object? sender, KeyEventArgs e)
        {
            var typing = Typed.Focused || Search.Focused;
            Action? act = (e.KeyCode, e.Control, e.Alt) switch {
                (Keys.Left, false, true) => () => Travel (_back, _forward),
                (Keys.Right, false, true) => () => Travel (_forward, _back),
                (Keys.Up, false, true) => GoUp,
                (Keys.Back, false, false) when !typing => GoUp,
                (Keys.Home, false, true) => () => Go (Places.Home),
                (Keys.L, true, false) => Type,
                (Keys.F, true, false) => () => Find (true),
                (Keys.H, true, false) => ToggleHidden,
                (Keys.F5, false, false) => () => Reload (),
                (Keys.D1, true, false) => () => Set (_options with { Layout = FileLayout.Icons }),
                (Keys.D2, true, false) => () => Set (_options with { Layout = FileLayout.List }),
                (Keys.W, true, false) => Close,
                (Keys.Enter, false, false) when Typed.Focused => GoTyped,
                (Keys.Enter, false, false) or (Keys.Down, false, false) when Search.Focused => () => {
                    View.Focus ();
                    if (View.Items.Count > 0 && View.Picked.Count == 0)
                        View.Choose ([View.Items[0].Path]);
                },
                (Keys.Escape, false, false) when Search.Visible => () => Find (false),
                (Keys.Escape, false, false) when Typed.Visible => () => {
                    (Typed.Visible, Path_.Visible) = (false, true);
                    View.Focus ();
                },
                _ => null
            };
            if (act is not null) {
                act ();
                e.Handled = e.SuppressKeyPress = true;
            } else if (!typing) {
                FileMenu.Key (e, View, Work, Folder);
            }
        }
    }

    /// <summary>One of the places at the side.</summary>
    internal sealed class PlaceButton : Button
    {
        public PlaceButton (Place place)
        {
            Place = place;
            Text = TaskList.Verbatim (place.Name);
            TextAlign = ContentAlignment.MiddleLeft;
            Padding = new Padding (36, 0, 4, 0);
            AccessibleName = place.Name;
            StyleClasses.Add ("chip");
            StyleClasses.Add ("place");
        }

        public Place Place { get; }

        protected override void OnPaint (PaintEventArgs e)
        {
            base.OnPaint (e);
            FilePicture.Draw (e.Graphics, Place.Kind, 9, (Height - 20) / 2f, 20);
        }
    }
}
