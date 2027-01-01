using System.Globalization;
using Majorsilence.Forms;
using Majorsilence.Forms.Wayland;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    internal enum SettingsPage { General, Windows, Computer, Shortcuts, Wallpaper, Apps }

    /// <summary>
    /// The desktop's settings: where the panel is and how it looks, what the clock opens, and the shortcuts.
    /// Everything takes effect as it is chosen.
    /// </summary>
    internal sealed class SettingsWindow : Form
    {
        private const int Width_ = 600, Row = 34, Pad = 20, Label_ = 190, Tabs = 44, TabPitch = 94;
        private static readonly int[] Waits = [0, 1, 2, 5, 10, 15, 30, 60];

        private readonly Action<Settings> _changed;
        private readonly Action<Action<Chord?>?>? _capture;
        private int _top = Pad;
        private readonly Preferences _machine;
        private Action<Preferences> _showMachine = static _ => { };
        private readonly List<Action<Settings>> _shows = new ();
        private Shortcut? _awaiting;
        // The page being laid out.
        private Panel _page = null!;

        /// <param name="capture">
        /// Asks for the next keys pressed, or with null stops asking. Without it shortcuts are only shown.
        /// </param>
        /// <param name="suites">The other desktops whose tools are offered, to be started by <paramref name="open"/>.</param>
        /// <param name="open">Starts a program.</param>
        /// <param name="machine">What of the screen, pointer and keyboard can be changed, and how it was started.</param>
        public SettingsWindow (Settings settings, Action<Settings> changed, Action<Action<Chord?>?>? capture,
            Preferences? machine = null, bool warm = false, IPowerProfiles? power = null,
            IReadOnlyList<string>? pictureFolders = null, IWindowList? monitor = null, DefaultApps? apps = null,
            Suites? suites = null, Action<DesktopEntry>? open = null)
        {
            _machine = machine ?? new Preferences ();
            Current = settings;
            _changed = changed;
            _capture = capture;
            Text = "Settings";

            foreach (var page in Enum.GetValues<SettingsPage> ()) {
                var tab = new GlyphButton (Glyph.None) { Text = page.ToString () };
                tab.StyleClasses.Add ("chip");
                tab.SetBounds (Pad + (int) page * TabPitch, 10, TabPitch - 4, Row - 4);
                tab.Click += (_, _) => ShowPage (page);
                Controls.Add (tab);
                Pages[page] = tab;
                var sheet = new Panel { Visible = false };
                Controls.Add (sheet);
                Sheets[page] = sheet;
            }

            _page = Sheets[SettingsPage.General];
            Heading ("Panel");
            foreach (var position in Enum.GetValues<PanelPosition> ()) {
                var button = Choice (position.ToString (), Label_ + (int) position * 76, 72);
                button.Click += (_, _) => Change (Current with { Position = position });
                Positions[position] = button;
            }

            Caption ("Position");
            _top += Row;
            (Smaller, SizeValue, Larger) = Stepper ("Size",
                () => Change (Current with { Size = Math.Max (Settings.SmallestPanel, Current.Size - 4) }),
                () => Change (Current with { Size = Math.Min (Settings.LargestPanel, Current.Size + 4) }));
            (Fainter, OpacityValue, Solider) = Stepper ("Opacity",
                () => Change (Current with { Opacity = Math.Max (Settings.FaintestPanel, Current.Opacity - 10) }),
                () => Change (Current with { Opacity = Math.Min (100, Current.Opacity + 10) }));
            Floating = Choice (string.Empty, Label_, 72);
            Floating.Click += (_, _) => Change (Current with { Floating = !Current.Floating });
            Caption ("Floating");
            _top += Row;

            Heading ("Clock");
            Calendar = new TextBox { Text = settings.Calendar, Placeholder = "Your calendar application" };
            Calendar.SetBounds (Label_, _top, Width_ - Label_ - Pad, Row - 6);
            Calendar.TextChanged += (_, _) => Change (Current with { Calendar = Calendar.Text.Trim () });
            _page.Controls.Add (Calendar);
            Caption ("A click opens");
            _top += Row;
            var hint = new Label { Text = "Empty for your system's, or a command to run" };
            hint.StyleClasses.Add ("muted");
            hint.SetBounds (Label_, _top - 4, Width_ - Label_, 20);
            _page.Controls.Add (hint);
            _top += 20;

            Looks ();
            var tallest = _top;

            _page = Sheets[SettingsPage.Windows];
            _top = Pad;
            Tiles_ ();
            tallest = Math.Max (tallest, _top);

            _page = Sheets[SettingsPage.Computer];
            _top = Pad;
            Computer (warm, power, monitor);
            tallest = Math.Max (tallest, _top);

            _page = Sheets[SettingsPage.Shortcuts];
            _top = Pad;
            foreach (var does in Shortcuts.Listed) {
                var button = Choice (string.Empty, Label_, 200);
                button.Enabled = capture is not null;
                button.Click += (_, _) => Await (does);
                Bindings[does] = button;
                Caption (Shortcuts.Name (does));
                _top += Row;
            }

            var reset = Choice ("Restore the shortcuts", Label_, 200);
            reset.Click += (_, _) => Change (Current with { Keys = Shortcuts.Defaults () });
            _top += Row;

            tallest = Math.Max (tallest, _top);
            _page = Sheets[SettingsPage.Wallpaper];
            _top = Pad;
            if (pictureFolders is not null)
                Pictures (Majorsilence.Shell.Wallpapers.Find (pictureFolders));
            else
                Pages[SettingsPage.Wallpaper].Visible = false;

            tallest = Math.Max (tallest, _top);
            _page = Sheets[SettingsPage.Apps];
            _top = Pad;
            if (apps is not null)
                Opening (apps);
            if (suites is not null && open is not null)
                Borrowed (suites, apps, open);
            if (apps is null && suites is null)
                Pages[SettingsPage.Apps].Visible = false;

            // Without pictures to offer, the last tab moves up into their place.
            if (pictureFolders is null)
                Pages[SettingsPage.Apps].Left = Pad + (int) SettingsPage.Wallpaper * TabPitch;

            var height = Math.Max (tallest, _top) + Pad;
            foreach (var sheet in Sheets.Values)
                sheet.SetBounds (0, Tabs, Width_, height);
            ClientSize = new Size (Width_, Tabs + height);
            FormClosed += (_, _) => {
                StopAwaiting ();
                Colours?.Close ();
            };
            if (power is not null) {
                // The mode can be changed by other programs too, and is heard of on their thread.
                var here = Majorsilence.Forms.Backends.Platform.Backend;
                void Heard () => here.Post (() => {
                    if (!IsDisposed)
                        Show (Current);
                });
                power.Changed += Heard;
                FormClosed += (_, _) => power.Changed -= Heard;
            }
            ShowPage (SettingsPage.General);
            Show (Current);
        }

        /// <summary>The buttons at the top that choose what is shown.</summary>
        public Dictionary<SettingsPage, Button> Pages { get; } = new ();

        public Dictionary<SettingsPage, Panel> Sheets { get; } = new ();

        public void ShowPage (SettingsPage shown)
        {
            foreach (var (page, sheet) in Sheets) {
                sheet.Visible = page == shown;
                Mark (Pages[page], page == shown);
                Pages[page].AccessibleName = page == shown ? $"{page}, chosen" : page.ToString ();
            }
        }

        public Settings Current { get; private set; }

        /// <summary>The controls for the screen, pointer and keyboard, by what they change.</summary>
        public Dictionary<string, Control> Devices { get; } = new ();

        public Dictionary<PanelPosition, Button> Positions { get; } = new ();

        public Dictionary<Shortcut, Button> Bindings { get; } = new ();

        public Dictionary<Appearance, Button> Modes { get; } = new ();

        public Dictionary<string, Swatch> Accents { get; } = new ();

        /// <summary>Opens <see cref="Colours"/>, for an accent of the person's own.</summary>
        public Swatch OwnAccent { get; } = new (null);

        /// <summary>The window that picks any colour, while it is open.</summary>
        public ColourWindow? Colours { get; private set; }

        private void PickAccent ()
        {
            if (Colours is { } open) {
                open.Activate ();
                return;
            }

            // From the one there is, as it was picked and not as it is shown.
            var accent = Accent.Named (Current.Accent ?? Accent.Own);
            Colours = new ColourWindow (Accent.ParseColour (accent.Name) ?? accent.OnDark, colour => Change (Current with { Accent = Accent.Number (colour) }));
            Colours.FormClosed += (_, _) => Colours = null;
            WaylandApplication.ShowOver (Colours, this);
        }

        /// <summary>The colours have changed under it.</summary>
        public void Recolour ()
        {
            Show (Current);
            Invalidate (true);
            Colours?.Invalidate (true);
        }

        public Button Smaller { get; }

        public Button Larger { get; }

        public Label SizeValue { get; }

        public Button Fainter { get; }

        public Button Solider { get; }

        public Label OpacityValue { get; }

        public Button Floating { get; }

        public TextBox Calendar { get; }

        private void Looks ()
        {
            Heading ("Appearance");
            Caption ("Mode");
            foreach (var mode in Enum.GetValues<Appearance> ()) {
                var button = Choice (mode.ToString (), Label_ + (int) mode * 76, 72);
                button.Click += (_, _) => Change (Current with { Appearance = mode });
                Modes[mode] = button;
            }

            _top += Row;
            Caption ("Accent");
            for (var i = 0; i < Accent.All.Count; i++) {
                var accent = Accent.All[i];
                var swatch = new Swatch (accent);
                swatch.SetBounds (Label_ + i % 6 * 40, _top + i / 6 * Row, 28, 28);
                swatch.Click += (_, _) => Change (Current with { Accent = accent.Name });
                _page.Controls.Add (swatch);
                Accents[accent.Name] = swatch;
            }

            OwnAccent.SetBounds (Label_ + Accent.All.Count % 6 * 40, _top + Accent.All.Count / 6 * Row, 28, 28);
            OwnAccent.Click += (_, _) => PickAccent ();
            _page.Controls.Add (OwnAccent);
            _top += 2 * Row;
            Caption ("High contrast");
            Switch ("contrast", "High contrast", s => s.HighContrast, (s, on) => s with { HighContrast = on });
            Caption ("Desktop icons");
            Switch ("icons", "Desktop icons", s => s.DesktopIcons, (s, on) => s with { DesktopIcons = on });
        }

        // Windows that lay themselves out, for those who like that.
        private void Tiles_ ()
        {
            Heading ("Tiling");
            Caption ("Tile windows");
            Switch ("tiling", "Tile windows", s => s.Tiling.On, (s, on) => s with { Tiling = s.Tiling with { On = on } });
            Caption ("Layout");
            Choose ("tiling.layout", [(TileLayout.Main, "Main and stack"), (TileLayout.Columns, "Columns"), (TileLayout.Grid, "Grid")], 120,
                s => s.Tiling.Layout, layout => Change (Current with { Tiling = Current.Tiling with { Layout = layout } }));
            _top += Row;
            Steps ("tiling.main", "Main window's width", t => $"{t.Main}%",
                (t, way) => t with { Main = Math.Clamp (t.Main + way * Tiling.MainStep, Tiling.SmallestMain, Tiling.LargestMain) });
            Steps ("tiling.gap", "Gaps", t => t.Gap == 0 ? "None" : t.Gap.ToString (CultureInfo.CurrentCulture),
                (t, way) => t with { Gap = Math.Clamp (t.Gap + way * Tiling.GapStep, 0, Tiling.LargestGap) });

            foreach (var line in (string[]) [
                "Windows fill the screen side by side as they open and close. Dialogs float.",
                "With Super: T tiles one workspace, and Shift+T floats one window.",
                "The arrows go between tiles, with Shift move them, and with Ctrl size them."
            ]) {
                var hint = new Label { Text = line };
                hint.StyleClasses.Add ("muted");
                hint.SetBounds (Pad, _top, Width_ - 2 * Pad, 20);
                _page.Controls.Add (hint);
                _top += 22;
            }

            void Steps (string key, string name, Func<Tiling, string> say, Func<Tiling, int, Tiling> step)
            {
                var (less, value, more) = Stepper (name, () => Step (-1), () => Step (1));
                (Devices[key], Devices[key + ".less"], Devices[key + ".more"]) = (value, less, more);
                _shows.Add (settings => {
                    value.Text = say (settings.Tiling);
                    less.AccessibleName = $"{name}, less, now {value.Text}";
                    more.AccessibleName = $"{name}, more, now {value.Text}";
                });

                void Step (int way) => Change (Current with { Tiling = step (Current.Tiling, way) });
            }
        }

        /// <summary>The pictures offered, the desktop's own first.</summary>
        public List<Button> Tiles { get; } = new ();

        // A page of pictures at a time, each read when it is first shown.
        private void Pictures (IReadOnlyList<string> found)
        {
            const int columns = 3, rows = 3, width = 152, height = 96;
            var all = found.Prepend (string.Empty).ToArray ();
            var first = 0;
            var tiles = new List<WallpaperTile> ();
            Heading ("Wallpaper");
            for (var i = 0; i < columns * rows; i++) {
                var tile = new WallpaperTile ();
                tile.SetBounds (Pad + i % columns * (width + 12), _top + i / columns * (height + 8), width, height);
                tile.Click += (_, _) => Change (Current with { Wallpaper = tile.Path });
                _page.Controls.Add (tile);
                tiles.Add (tile);
                Tiles.Add (tile);
            }

            _top += rows * (height + 8);
            var here = Majorsilence.Forms.Backends.Platform.Backend;
            var shown = 0;
            void Turn (int to)
            {
                first = to;
                var turn = ++shown;
                for (var i = 0; i < tiles.Count; i++) {
                    var (tile, at) = (tiles[i], first + i);
                    tile.Visible = at < all.Length;
                    if (at >= all.Length)
                        continue;

                    var path = all[at];
                    tile.Path = path;
                    tile.Text = path.Length == 0 ? "Default" : string.Empty;
                    tile.AccessibleName = path.Length == 0 ? "The default wallpaper" : System.IO.Path.GetFileNameWithoutExtension (path);
                    tile.Show (null);
                    if (path.Length > 0)
                        // Photographs take a moment each, which the window does not wait for.
                        _ = Task.Run (() => {
                            var small = Majorsilence.Shell.Wallpapers.Thumbnail (path, width * 2, height * 2);
                            here.Post (() => {
                                // Unless the page has been turned since.
                                if (!IsDisposed && turn == shown)
                                    tile.Show (small);
                            });
                        });
                }

                Show (Current);
            }

            _shows.Add (settings => {
                foreach (var tile in tiles) {
                    tile.Chosen = tile.Path == settings.Wallpaper;
                    tile.Invalidate ();
                }
            });
            if (all.Length > tiles.Count) {
                var back = Choice ("Earlier", Pad, 96);
                back.Click += (_, _) => Turn (Math.Max (0, first - tiles.Count));
                var on = Choice ("More", Pad + 104, 96);
                on.Click += (_, _) => Turn (first + tiles.Count < all.Length ? first + tiles.Count : first);
                _top += Row;
            }

            if (found.Count == 0) {
                var hint = new Label { Text = "Pictures put in Pictures/Wallpapers are offered here." };
                hint.StyleClasses.Add ("muted");
                hint.SetBounds (Pad, _top, Width_ - 2 * Pad, 20);
                _page.Controls.Add (hint);
                _top += 24;
            }

            Turn (0);
        }

        // Which program opens what. Only what there is a program for is asked about.
        private void Opening (DefaultApps apps)
        {
            Heading ("Open with");
            foreach (var kind in DefaultApps.Kinds) {
                var choices = apps.Choices (kind);
                if (choices.Count == 0)
                    continue;

                Caption (kind.Name);
                var less = Choice ("−", Label_, 36);
                var value = new Label { TextAlign = ContentAlignment.MiddleCenter, AutoEllipsis = true };
                value.SetBounds (Label_ + 40, _top, 200, Row - 6);
                _page.Controls.Add (value);
                var more = Choice ("+", Label_ + 244, 36);
                _top += Row;
                (Devices["app." + kind.Name], Devices[$"app.{kind.Name}.less"], Devices[$"app.{kind.Name}.more"]) = (value, less, more);

                var at = choices.ToList ().FindIndex (c => c.Id == apps.Current (kind));
                void Say ()
                {
                    value.Text = at < 0 ? "Not chosen" : TaskList.Verbatim (choices[at].Name);
                    less.AccessibleName = $"{kind.Name}, previous, now {value.Text}";
                    more.AccessibleName = $"{kind.Name}, next, now {value.Text}";
                }

                void Step (int way)
                {
                    at = at < 0 ? 0 : (at + way + choices.Count) % choices.Count;
                    apps.Choose (kind, choices[at].Id);
                    Say ();
                }

                less.Click += (_, _) => Step (-1);
                more.Click += (_, _) => Step (1);
                Say ();
            }
        }

        private static readonly (Tool Tool, string Name)[] Tools = [
            (Tool.Settings, "All settings"), (Tool.Network, "Network"), (Tool.Bluetooth, "Bluetooth"), (Tool.Sound, "Sound"),
            (Tool.Printers, "Printers"), (Tool.Users, "Users"), (Tool.Accounts, "Online accounts"), (Tool.Time, "Date and time"),
            (Tool.Region, "Language and region"), (Tool.Firewall, "Firewall"), (Tool.Disks, "Disks"), (Tool.Software, "Software"),
            (Tool.Monitor, "System monitor"), (Tool.About, "About this computer")
        ];

        // What this desktop has no settings for, and another that is installed does.
        private void Borrowed (Suites suites, DefaultApps? apps, Action<DesktopEntry> open)
        {
            const int columns = 3, width = 156;
            Suite? Used () => suites.Use (Current.Suite, apps?.FileManager);
            var found = Tools.Where (t => suites.Find (t.Tool, Used ()) is not null).ToArray ();
            if (found.Length == 0)
                return;

            Heading ("Settings and tools");
            if (suites.Installed.Count > 1) {
                Caption ("Use those of");
                var less = Choice ("−", Label_, 36);
                var value = new Label { TextAlign = ContentAlignment.MiddleCenter };
                value.SetBounds (Label_ + 40, _top, 200, Row - 6);
                _page.Controls.Add (value);
                var more = Choice ("+", Label_ + 244, 36);
                _top += Row;
                (Devices["tools"], Devices["tools.less"], Devices["tools.more"]) = (value, less, more);

                void Step (int way)
                {
                    var at = suites.Installed.ToList ().IndexOf (Used ()!);
                    Change (Current with { Suite = suites.Installed[(at + way + suites.Installed.Count) % suites.Installed.Count].Id });
                }

                less.Click += (_, _) => Step (-1);
                more.Click += (_, _) => Step (1);
                _shows.Add (_ => {
                    value.Text = Used ()!.Name;
                    less.AccessibleName = $"Settings and tools, previous, now {value.Text}";
                    more.AccessibleName = $"Settings and tools, next, now {value.Text}";
                });
            }

            for (var i = 0; i < found.Length; i++) {
                var (tool, name) = found[i];
                var button = Choice (name, Pad + i % columns * (width + 6), width);
                // Looked for when it is wanted: another desktop's may have been chosen since.
                button.Click += (_, _) => {
                    if (suites.Find (tool, Used ()) is { } entry)
                        open (entry);
                };
                Devices["tool." + tool] = button;
                if (i % columns == columns - 1 || i == found.Length - 1)
                    _top += Row;
            }
        }

        // Which monitor is at the left, with the panel. Each press is the next one's turn; the others keep their order.
        private void MainScreen (IWindowList monitor)
        {
            Caption ("Main screen, at the left");
            var button = Choice (string.Empty, Label_, 140);
            Devices["main-screen"] = button;
            _top += Row;
            button.Click += (_, _) => {
                if (monitor.Screen?.Monitors.Select (m => m.Name).ToList () is not { Count: > 1 } screens)
                    return;

                // In turn by name, as the order itself changes with every press.
                var named = screens.Order (StringComparer.Ordinal).ToList ();
                var next = named[(named.IndexOf (screens[0]) + 1) % named.Count];
                Change (Current with { Preferences = Current.Preferences with {
                    Screens = string.Join (' ', screens.Where (s => s != next).Prepend (next))
                } });
            };

            void Say ()
            {
                if (monitor.Screen is not { } screen)
                    return;

                button.Text = screen.Monitors[0].Name;
                button.Enabled = screen.Monitors.Count > 1;
                button.AccessibleName = $"Main screen, now {button.Text}; press for another";
            }

            _shows.Add (_ => Say ());
        }

        // The monitor whose resolution and scale are shown, once one has been chosen.
        private string? _picked;

        // That one, or the main one; null where they are not ours to set.
        private MonitorState? Picked (IWindowList? monitor)
            => monitor?.Screen is { } screen ? screen.Monitors.FirstOrDefault (m => m.Name == _picked) ?? screen.Monitors[0] : null;

        // Which monitor the rows after it are about.
        private void PickMonitor (IWindowList monitor)
        {
            Caption ("Monitor to change");
            var button = Choice (string.Empty, Label_, 140);
            Devices["monitor"] = button;
            _top += Row;
            button.Click += (_, _) => {
                if (monitor.Screen is not { } screen || Picked (monitor) is not { } shown)
                    return;

                var at = screen.Monitors.ToList ().FindIndex (m => m.Name == shown.Name);
                _picked = screen.Monitors[(at + 1) % screen.Monitors.Count].Name;
                Show (Current);
            };
            _shows.Add (_ => {
                button.Text = Picked (monitor)?.Name ?? string.Empty;
                button.AccessibleName = $"Monitor to change, now {button.Text}; press for another";
            });
        }

        // Stepped through, then tried, and kept only by saying so from the picture it makes.
        private void Resolution (IWindowList monitor)
        {
            // The one stepped to, until it is tried, and for which monitor.
            (string Monitor, DisplayMode Mode)? stepped = null;
            DisplayMode? Wanted (MonitorState shown) => stepped is { } to && to.Monitor == shown.Name ? to.Mode : null;
            Caption ("Resolution");
            var less = Choice ("−", Label_, 36);
            var value = new Label { TextAlign = ContentAlignment.MiddleCenter };
            value.SetBounds (Label_ + 40, _top, 140, Row - 6);
            _page.Controls.Add (value);
            var more = Choice ("+", Label_ + 184, 36);
            var apply = Choice (string.Empty, Label_ + 228, 72);
            _top += Row;
            (Devices["mode"], Devices["mode.less"], Devices["mode.more"], Devices["mode.apply"]) = (value, less, more, apply);

            void Say ()
            {
                if (Picked (monitor) is not { } screen)
                    return;

                var (shown, trying) = (Wanted (screen) ?? screen.Mode, monitor.Screen?.Trying == screen.Name);
                value.Text = $"{shown.Width}×{shown.Height}  {shown.Refresh} Hz";
                apply.Visible = trying || shown != screen.Mode;
                apply.Text = trying ? "Keep" : "Try";
                apply.AccessibleName = trying ? "Keep this resolution, or it goes back" : $"Try {value.Text}";
                less.AccessibleName = $"Resolution, smaller, now {value.Text}";
                more.AccessibleName = $"Resolution, larger, now {value.Text}";
            }

            // The list has the largest first.
            void Step (int way)
            {
                if (monitor.Screen is not { Trying: null } || Picked (monitor) is not { } screen)
                    return;

                var at = Math.Max (0, screen.Modes.ToList ().IndexOf (Wanted (screen) ?? screen.Mode));
                stepped = (screen.Name, screen.Modes[Math.Clamp (at - way, 0, screen.Modes.Count - 1)]);
                Say ();
            }

            less.Click += (_, _) => Step (-1);
            more.Click += (_, _) => Step (1);
            apply.Click += (_, _) => {
                if (Picked (monitor) is not { } screen)
                    return;

                if (monitor.Screen?.Trying == screen.Name) {
                    var kept = PerScreen.With (Current.Preferences.Modes, screen.Name, screen.Mode.ToString ());
                    Change (Current with { Preferences = Current.Preferences with { Modes = kept } });
                    monitor.KeepMode ();
                } else if (Wanted (screen) is { } mode) {
                    stepped = null;
                    monitor.TryMode (screen.Name, mode);
                }
            };

            _shows.Add (_ => Say ());
        }

        // What is on or off in the settings themselves.
        private void Switch (string key, string name, Func<Settings, bool> read, Func<Settings, bool, Settings> write)
        {
            var button = Choice (string.Empty, Label_, 72);
            button.Click += (_, _) => Change (write (Current, !read (Current)));
            Devices[key] = button;
            _shows.Add (settings => {
                button.Text = read (settings) ? "On" : "Off";
                button.AccessibleName = $"{name}: {button.Text}";
                Mark (button, read (settings));
            });
            _top += Row;
        }

        // One of several, side by side.
        private void Choose<T> (string key, (T Value, string Text)[] of, int wide, Func<Settings, T> read, Action<T> choose)
        {
            for (var i = 0; i < of.Length; i++) {
                var (value, text) = of[i];
                var button = Choice (text, Label_ + i * (wide + 4), wide);
                button.Click += (_, _) => choose (value);
                Devices[$"{key}.{i}"] = button;
                _shows.Add (settings => {
                    var chosen = EqualityComparer<T>.Default.Equals (read (settings), value);
                    button.AccessibleName = chosen ? $"{text}, chosen" : text;
                    Mark (button, chosen);
                });
            }
        }

        // What this computer can change.
        private void Computer (bool warm, IPowerProfiles? power, IWindowList? monitor)
        {
            var shows = new List<Action<Preferences>> ();
            void Title (string text) => Heading (text);

            void Named (string text) => Caption (text);

            Button Press (string key, string text, int left, int width)
            {
                var button = Choice (text, Label_ + left - 180, width);
                Devices[key] = button;
                return button;
            }

            void Change_ (Func<Preferences, Preferences> change)
                => Change (Current with { Preferences = change (Current.Preferences) });

            Preferences Now () => Current.Preferences.Over (_machine);
            void Steps (string key, string name, Func<Preferences, string> say, Func<Preferences, int, Preferences> step)
            {
                Named (name);
                var less = Press (key + ".less", "−", 180, 36);
                less.Click += (_, _) => Change_ (p => step (p, -1));
                var value = new Label { TextAlign = ContentAlignment.MiddleCenter };
                value.SetBounds (Label_ + 40, _top, 96, Row - 6);
                _page.Controls.Add (value);
                Devices[key] = value;
                var more = Press (key + ".more", "+", 320, 36);
                more.Click += (_, _) => Change_ (p => step (p, 1));
                shows.Add (now => {
                    value.Text = say (now);
                    // The one pressed says what it has come to.
                    less.AccessibleName = $"{name}, less, now {value.Text}";
                    more.AccessibleName = $"{name}, more, now {value.Text}";
                });
                _top += Row;
            }

            void OnOff (string key, string name, Func<Preferences, bool?> read, Func<Preferences, bool, Preferences> write)
            {
                Named (name);
                var button = Press (key, string.Empty, 180, 72);
                button.Click += (_, _) => Change_ (p => write (p, read (Now ()) != true));
                shows.Add (now => {
                    button.Text = read (now) == true ? "On" : "Off";
                    button.AccessibleName = $"{name}: {button.Text}";
                    Mark (button, read (now) == true);
                });
                _top += Row;
            }

            static string Wait (int? minutes) => minutes is null or 0 ? "Never" : minutes == 1 ? "1 minute" : $"{minutes} minutes";

            // The next of the usual waits in that direction, never being the longest of them.
            static int Next (int minutes, int way)
            {
                var at = minutes == 0 ? int.MaxValue : minutes;
                var usual = Waits.Select (w => w == 0 ? int.MaxValue : w).Order ().ToArray ();
                var next = way > 0 ? usual.FirstOrDefault (w => w > at, int.MaxValue) : usual.LastOrDefault (w => w < at, usual[0]);
                return next == int.MaxValue ? 0 : next;
            }

            if (_machine.Scale is not null) {
                Title ("Screen");
                if (monitor?.Screen is { } screens) {
                    if (screens.Monitors.Count > 1) {
                        MainScreen (monitor);
                        PickMonitor (monitor);
                    }

                    if (screens.Monitors.Any (m => m.Modes.Count > 1))
                        Resolution (monitor);
                    var here = Majorsilence.Forms.Backends.Platform.Backend;
                    void Heard () => here.Post (() => {
                        if (!IsDisposed)
                            Show (Current);
                    });
                    monitor.ScreenChanged += Heard;
                    FormClosed += (_, _) => monitor.ScreenChanged -= Heard;
                }

                int Size (Preferences p) => (Picked (monitor) is { } shown ? p.ScaleOf (shown.Name) : p.Scale) ?? _machine.Scale ?? 100;
                Steps ("scale", "Size of everything", p => $"{Size (p)}%", (p, way) => {
                    var size = Math.Clamp (Size (p) + way * Preferences.ScaleStep, Preferences.SmallestScale, Preferences.LargestScale);
                    return Picked (monitor) is { } shown
                        ? p with { Scales = PerScreen.With (p.Scales, shown.Name, size.ToString (CultureInfo.InvariantCulture)) }
                        : p with { Scale = size };
                });
                if (_machine.SharpX11 is not null)
                    OnOff ("sharp-x11", "Sharp X11 programs", p => p.SharpX11, (p, on) => p with { SharpX11 = on });
            }

            if (warm) {
                Title ("Night light");
                Named ("Warmer colours");
                Choose<NightLight> ("night", [(NightLight.Off, "Off"), (NightLight.On, "On"), (NightLight.Evenings, "Evenings")], 86,
                    s => s.NightLight, when => Change (Current with { NightLight = when }));
                _top += Row;
                Named ("Warmth");
                var cooler = Press ("warmth.less", "−", 180, 36);
                cooler.Click += (_, _) => Change (Current with { Warmth = Math.Max (1, Current.Warmth - 1) });
                var warmth = new Label { TextAlign = ContentAlignment.MiddleCenter };
                warmth.SetBounds (Label_ + 40, _top, 96, Row - 6);
                _page.Controls.Add (warmth);
                Devices["warmth"] = warmth;
                var warmer = Press ("warmth.more", "+", 320, 36);
                warmer.Click += (_, _) => Change (Current with { Warmth = Math.Min (Settings.WarmestNight, Current.Warmth + 1) });
                _shows.Add (s => {
                    warmth.Text = $"{s.Warmth} of {Settings.WarmestNight}";
                    cooler.AccessibleName = $"Warmth, less, now {warmth.Text}";
                    warmer.AccessibleName = $"Warmth, more, now {warmth.Text}";
                });
                _top += Row;
                var when = new Label { Text = $"Evenings are {Settings.EveningBegins}:00 to {Settings.EveningEnds:00}:00" };
                when.StyleClasses.Add ("muted");
                when.SetBounds (Label_, _top - 4, Width_ - Label_, 20);
                _page.Controls.Add (when);
                _top += 20;
            }

            if (_machine.Speed is not null) {
                Title ("Mouse and touchpad");
                Steps ("speed", "Pointer speed", p => $"{p.Speed:+0;-0;0}", (p, way) => p with {
                    Speed = Math.Clamp ((p.Speed ?? _machine.Speed ?? 0) + way * 2, -Preferences.FastestPointer, Preferences.FastestPointer)
                });
                OnOff ("tap", "Tap to click", p => p.Tap, (p, on) => p with { Tap = on });
                OnOff ("natural", "Natural scrolling", p => p.NaturalScroll, (p, on) => p with { NaturalScroll = on });
            }

            if (_machine.Layout is not null || _capture is not null)
                Title ("Keyboard");
            if (_machine.Layout is not null) {
                Named ("Layouts");
                var layout = new TextBox { Text = Now ().Layout ?? string.Empty };
                layout.SetBounds (Label_, _top, Width_ - Label_ - Pad, Row - 6);
                // Taken when finished with: half a name is no layout.
                void Take ()
                {
                    var typed = layout.Text.Replace (" ", string.Empty, StringComparison.Ordinal);
                    Change_ (p => p with { Layout = typed.Length > 0 ? typed : null });
                }
                layout.KeyDown += (_, e) => {
                    if (e.KeyCode == Keys.Enter) {
                        e.Handled = e.SuppressKeyPress = true;
                        Take ();
                    }
                };
                layout.LostFocus += (_, _) => Take ();
                _page.Controls.Add (layout);
                Devices["layout"] = layout;
                _top += Row;
                var hint = new Label { Text = "Such as us or us,de, then Enter" };
                hint.StyleClasses.Add ("muted");
                hint.SetBounds (Label_, _top - 4, Width_ - Label_, 20);
                _page.Controls.Add (hint);
                _top += 20;
            }

            if (_machine.StickyKeys is not null)
                OnOff ("sticky", "Sticky keys", p => p.StickyKeys, (p, on) => p with { StickyKeys = on });

            if (_capture is not null) {
                Named ("On-screen keyboard");
                Switch ("on-screen", "On-screen keyboard button on the panel", s => s.KeyboardButton,
                    (s, on) => s with { KeyboardButton = on });
            }

            if (power is not null) {
                Title ("Power");
                Named ("Power mode");
                (string, string)[] names = [("power-saver", "Saver"), ("balanced", "Balanced"), ("performance", "Performance")];
                Choose ("power", names.Where (n => power.Available.Contains (n.Item1)).ToArray (), 96,
                    _ => power.Active, profile => {
                        power.Use (profile);
                        Show (Current);
                    });
                _top += Row;
            }

            if (_machine.BlankAfter is not null) {
                Steps ("blank", "Screen off after", p => Wait (p.BlankAfter),
                    (p, way) => p with { BlankAfter = Next (p.BlankAfter ?? _machine.BlankAfter ?? 0, way) });
                Steps ("lock", "Lock after", p => Wait (p.LockAfter),
                    (p, way) => p with { LockAfter = Next (p.LockAfter ?? _machine.LockAfter ?? 0, way) });
            }

            if (_machine.SuspendPluggedIn is not null) {
                // A machine without a battery has only the one.
                if (_machine.SuspendOnBattery is not null)
                    Steps ("suspend-battery", "Sleep on battery", p => Wait (p.SuspendOnBattery),
                        (p, way) => p with { SuspendOnBattery = Next (p.SuspendOnBattery ?? _machine.SuspendOnBattery ?? 0, way) });
                Steps ("suspend", _machine.SuspendOnBattery is null ? "Sleep after" : "Sleep plugged in", p => Wait (p.SuspendPluggedIn),
                    (p, way) => p with { SuspendPluggedIn = Next (p.SuspendPluggedIn ?? _machine.SuspendPluggedIn ?? 0, way) });
            }

            _showMachine = chosen => {
                foreach (var show in shows)
                    show (chosen.Over (_machine));
            };
        }


        private void Heading (string text)
        {
            var label = new Label { Text = text };
            label.StyleClasses.Add ("heading");
            label.SetBounds (Pad, _top + 4, Width_ - 2 * Pad, 24);
            _page.Controls.Add (label);
            _top += Row;
        }

        private void Caption (string text)
        {
            var label = new Label { Text = text, TextAlign = ContentAlignment.MiddleLeft };
            label.StyleClasses.Add ("muted");
            label.SetBounds (Pad, _top, Label_ - Pad, Row - 6);
            _page.Controls.Add (label);
        }

        private GlyphButton Choice (string text, int left, int width)
        {
            var button = new GlyphButton (Glyph.None) { Text = text };
            button.StyleClasses.Add ("chip");
            button.SetBounds (left, _top, width, Row - 6);
            _page.Controls.Add (button);
            return button;
        }

        private (Button, Label, Button) Stepper (string name, Action less, Action more)
        {
            var down = Choice ("−", Label_, 36);
            down.AccessibleName = $"{name}, less";
            down.Click += (_, _) => less ();
            var value = new Label { TextAlign = ContentAlignment.MiddleCenter };
            value.SetBounds (Label_ + 40, _top, 72, Row - 6);
            _page.Controls.Add (value);
            var up = Choice ("+", Label_ + 116, 36);
            up.AccessibleName = $"{name}, more";
            up.Click += (_, _) => more ();
            Caption (name);
            _top += Row;
            return (down, value, up);
        }

        private void Change (Settings settings)
        {
            if (settings == Current)
                return;

            Current = settings;
            Show (settings);
            _changed (settings);
        }

        private void Await (Shortcut does)
        {
            _awaiting = does;
            Show (Current);
            // Heard on the compositor's thread.
            var here = Majorsilence.Forms.Backends.Platform.Backend;
            _capture?.Invoke (keys => here.Post (() => {
                if (IsDisposed || _awaiting != does)
                    return;

                _awaiting = null;
                if (keys is { } chord)
                    Change (Current.Bind (does, chord));
                Show (Current);
            }));
        }

        private void StopAwaiting ()
        {
            if (_awaiting is null)
                return;

            _awaiting = null;
            _capture?.Invoke (null);
        }

        private static void Mark (Button button, bool chosen)
        {
            button.StyleClasses.Remove ("current");
            if (chosen)
                button.StyleClasses.Add ("current");
        }

        private void Show (Settings settings)
        {
            foreach (var show in _shows)
                show (settings);

            foreach (var (mode, button) in Modes) {
                var chosen = mode == (settings.Appearance ?? Appearance.Dark);
                button.AccessibleName = chosen ? $"Mode: {mode}, chosen" : $"Mode: {mode}";
                Mark (button, chosen);
            }

            foreach (var (name, swatch) in Accents) {
                swatch.Chosen = name == (settings.Accent ?? Accent.Own);
                swatch.AccessibleName = $"Accent: {(name == Accent.Own ? "Tide" : char.ToUpperInvariant (name[0]) + name[1..])}{(swatch.Chosen ? ", chosen" : "")}";
                swatch.Invalidate ();
            }

            var chosenAccent = Accent.Named (settings.Accent ?? Accent.Own);
            OwnAccent.Chosen = chosenAccent.IsOwn;
            // Kept in sight when another is tried, to go back to.
            if (chosenAccent.IsOwn)
                OwnAccent.Own = chosenAccent;
            OwnAccent.AccessibleName = chosenAccent.IsOwn ? $"Accent: your own, {chosenAccent.Name}, chosen" : "Accent: your own…";
            OwnAccent.Invalidate ();

            _showMachine (settings.Preferences);
            foreach (var (position, button) in Positions)
                Mark (button, position == settings.Position);
            SizeValue.Text = settings.Size.ToString (System.Globalization.CultureInfo.CurrentCulture);
            OpacityValue.Text = $"{settings.Opacity}%";
            Floating.Text = settings.Floating ? "On" : "Off";
            Floating.AccessibleName = $"Floating panel: {Floating.Text}";
            Mark (Floating, settings.Floating);
            foreach (var (does, button) in Bindings) {
                button.Text = _awaiting == does ? "Press the keys…" : settings.Keys.TryGetValue (does, out var keys) ? keys.ToString () : "None";
                button.AccessibleName = $"{Shortcuts.Name (does)}: {button.Text}";
                Mark (button, _awaiting == does);
            }
        }
    }
}
