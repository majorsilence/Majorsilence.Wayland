using System.ComponentModel;
using System.Globalization;
using Majorsilence.Forms;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;
using Majorsilence.Forms.Wayland;
using Majorsilence.Wayland.Windowing;
using Color = System.Drawing.Color;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>The wallpaper and panel, and the launcher and session menu the panel opens.</summary>
    internal sealed class Desktop : IDisposable
    {
        /// <summary>The panel's thickness as it comes.</summary>
        public const int PanelHeight = 36;

        private const int Edge = 6, ClockWidth = 190, BatteryWidth = 112;
        // What a panel down the side needs for the battery's figure, and what a floating one stands off by.
        private const int NarrowestSide = 44, Float = 8;

        private readonly Func<IReadOnlyList<DesktopEntry>> _applications;
        private readonly Action<DesktopEntry> _start;

        private readonly SessionActions _session;
        private readonly IWindowList? _windows;
        private readonly Func<string?>? _battery;
        private readonly ITray? _tray;
        private readonly AppIcons _icons;
        private readonly Action? _calendar;
        private readonly Action<Settings>? _save;
        private readonly StatusMonitor? _status;
        private readonly Func<StatusKind, Action?> _more;
        private readonly IBluetoothPairing? _pairing;
        private readonly DefaultApps? _apps;
        private readonly Suites? _suites;
        private readonly ISystemControls? _controls;
        private readonly Func<Files.DesktopIcons>? _makeIcons;
        private Majorsilence.Forms.Timer? _levelShown;
        private Action _showStatus = () => { };
        private Action? _onTray;
        private Action _arrange = () => { };
        private Action _tick = () => { };
        private System.Drawing.Color _ink;
        private readonly ISystemAppearance? _appearance;
        private readonly IPowerProfiles? _power;
        private readonly Func<DateTime> _now;
        private NotificationPopups? _notices;
        private Action? _onAppearance;

        /// <param name="color">The wallpaper's colour; null for the desktop's own picture.</param>
        /// <param name="session">What the power button offers; without anything there is no button.</param>
        /// <param name="windows">Without it the panel lists no windows or workspaces.</param>
        /// <param name="battery">Says how the battery is, if there is one.</param>
        /// <param name="wallpaper">Make one; not where the compositor draws its own.</param>
        /// <param name="tray">The icons programs put on the panel, if it shows them.</param>
        /// <param name="calendar">What a click on the clock does; without it, the clock is only a clock.</param>
        /// <param name="settings">How the person has set it up.</param>
        /// <param name="save">Keeps what is changed in the settings; without it they are not offered.</param>
        /// <param name="controls">The sound and radios to show on the panel; without them there are no buttons for them.</param>
        /// <param name="suites">The other desktops whose tools are here to be used.</param>
        /// <param name="desktopIcons">Makes the icons over the wallpaper, where there are to be any.</param>
        /// <param name="more">What opens the full settings for one of those, if anything does.</param>
        public Desktop (Color? color, string? image, Func<IReadOnlyList<DesktopEntry>> applications, Action<DesktopEntry> start,
            SessionActions? session = null, IWindowList? windows = null, Func<string?>? battery = null, bool wallpaper = true,
            ITray? tray = null, Action? calendar = null, Settings? settings = null, Action<Settings>? save = null, AppIcons? icons = null,
            ISystemControls? controls = null, Func<StatusKind, Action?>? more = null, ISystemAppearance? appearance = null, IPowerProfiles? power = null, Func<DateTime>? now = null,
            IBluetoothPairing? pairing = null, DefaultApps? apps = null, Suites? suites = null,
            Func<Files.DesktopIcons>? desktopIcons = null)
        {
            _pairing = pairing;
            _apps = apps;
            _suites = suites;
            _makeIcons = desktopIcons;
            _status = controls is null ? null : new StatusMonitor (controls);
            _controls = controls;
            _more = more ?? (_ => null);
            _battery = battery;
            _windows = windows;
            _tray = tray;
            _calendar = calendar;
            Settings = settings ?? new Settings ();
            _appearance = appearance;
            _power = power;
            _now = now ?? (() => DateTime.Now);
            if (Settings.HighContrast)
                _appearance?.SetHighContrast (true);
            // What was chosen is said again: another desktop may have said otherwise since.
            if (Settings.Appearance is Appearance.Light or Appearance.Dark && _appearance is not null)
                _appearance.ColorScheme = Scheme (Settings.Appearance.Value);
            if (Settings.Accent is { } accent)
                _appearance?.SetAccent (GnomeName (accent));
            Look.Apply (Palette.For (Settings, _appearance));
            _icons = icons ?? new AppIcons (DesktopEntry.Folders ().ToArray ());
            _save = save;
            _session = session ?? new SessionActions ();
            if (save is not null)
                _session = _session with { Settings = OpenSettings };
            _applications = applications;
            _start = start;
            Wallpaper = wallpaper ? CreateWallpaper (color, image) : null;
            if (_appearance is not null) {
                // Heard on any thread; the colours belong to ours.
                _onAppearance = () => Platform.Backend.Post (() => {
                    if (Panel is { IsDisposed: false } && Recolour ())
                        Rebuild ();
                });
                _appearance.Changed += _onAppearance;
            }
            Panel = CreatePanel ();
            if (windows is not null)
                windows.Adjusted += OnAdjusted;
        }

        /// <summary>The word on a level a key has changed, while it is up.</summary>
        public LevelPopup? Level { get; private set; }

        private void OnAdjusted (LevelKind kind, int? percent)
        {
            var desktop = Majorsilence.Forms.Backends.Platform.Backend;
            // Asking how loud it is takes a program's run, which is not for the compositor's thread to wait on.
            _ = Task.Run (() => {
                var found = percent is { } known ? new VolumeState (known, false)
                    : kind == LevelKind.Microphone ? _controls?.Microphone () : _controls?.Volume ();
                if (found is not null)
                    desktop.Post (() => ShowLevel (kind, found.Percent, found.Muted));
            });
        }

        private void ShowLevel (LevelKind kind, int percent, bool muted)
        {
            if (Panel.IsDisposed)
                return;

            if (Level is null) {
                var popup = new LevelPopup ();
                WaylandApplication.ShowAsLayer (popup, new LayerOptions {
                    Name = "level", Layer = Layer.Overlay, Anchor = Edges.Bottom, Margin = new Margins (Left: 0, Top: 0, Right: 0, Bottom: 72)
                });
                Level = popup;
                popup.Show ();
            }

            Level.Set (kind, percent, muted);
            // Up for a moment after the last press.
            _levelShown?.Dispose ();
            _levelShown = new Majorsilence.Forms.Timer { Interval = 1500 };
            _levelShown.Tick += (_, _) => {
                _levelShown?.Dispose ();
                _levelShown = null;
                Level?.Close ();
                Level?.Dispose ();
                Level = null;
            };
            _levelShown.Start ();
        }

        public Form? Wallpaper { get; }

        /// <summary>The icons over the wallpaper, if they are wanted.</summary>
        public Files.DesktopIcons? Icons { get; private set; }

        public void ShowIcons ()
        {
            if (Settings.DesktopIcons == Icons is not null || _makeIcons is null)
                return;

            if (Icons is { } gone) {
                Icons = null;
                gone.Close ();
                gone.Dispose ();
                return;
            }

            Icons = _makeIcons ();
            Icons.Show ();
        }

        public Form Panel { get; }

        /// <summary>How the person has set it up.</summary>
        public Settings Settings { get; private set; }

        /// <summary>The settings window, while it is open.</summary>
        public SettingsWindow? SettingsOpen { get; private set; }

        public WelcomeWindow? WelcomeOpen { get; private set; }

        /// <summary>Greets somebody who has not been greeted before, and notes that it has.</summary>
        public void Welcome ()
        {
            if (Settings.Welcomed || _save is null)
                return;

            Settings = Settings with { Welcomed = true };
            _save (Settings);
            var window = new WelcomeWindow (Settings, Change);
            window.FormClosed += (_, _) => WelcomeOpen = null;
            WelcomeOpen = window;
            window.Show ();
        }

        private bool Sideways => Settings.Position is PanelPosition.Left or PanelPosition.Right;

        /// <summary>The panel's thickness.</summary>
        private int Thickness => Sideways ? Math.Max (NarrowestSide, Settings.Size) : Settings.Size;

        private int Margin_ => Settings.Floating ? Float : 0;

        /// <summary>The workspaces and open windows on the panel, if it has them.</summary>
        public TaskList? Tasks { get; private set; }

        /// <summary>The panel's word on the battery, on a machine that has one.</summary>
        public Label? BatteryLabel { get; private set; }

        /// <summary>The panel's buttons for sound and radios; one is hidden on a machine without the thing.</summary>
        public Dictionary<StatusKind, StatusButton> Status { get; } = new ();

        /// <summary>The menu of one of those, while it is open.</summary>
        public StatusMenu? StatusOpen { get; private set; }

        /// <summary>The panel's bell, where notifications are ours to show.</summary>
        public StatusButton? Bell { get; private set; }

        public NotificationMenu? NoticesOpen { get; private set; }

        /// <summary>Puts a bell on the panel for what <paramref name="notices"/> shows.</summary>
        public void Watch (NotificationPopups notices)
        {
            _notices = notices;
            notices.Quiet = Settings.DoNotDisturb;
            notices.Changed += ShowBell;
            Rebuild ();
        }

        public void ToggleNotices ()
        {
            Tip?.Close ();
            if (NoticesOpen is { } open) {
                open.Close ();
                return;
            }

            Launcher?.Close ();
            Menu?.Close ();
            WindowMenu?.Close ();
            TrayMenu?.Close ();
            StatusOpen?.Close ();
            var menu = new NotificationMenu (_notices!, SetQuiet);
            var (anchor, margin) = Beside (Bell!.Right, Bell.Bottom, NotificationMenu.Width_, menu.Height);
            WaylandApplication.ShowAsLayer (menu, new LayerOptions {
                Name = "session",
                Layer = Layer.Overlay,
                Anchor = anchor,
                Margin = margin,
                Keyboard = KeyboardInteractivity.Exclusive
            });
            menu.FormClosed += (_, _) => {
                if (NoticesOpen == menu)
                    NoticesOpen = null;
            };
            NoticesOpen = menu;
            menu.Show ();
            _notices!.Seen ();
        }

        private void SetQuiet (bool quiet)
        {
            Settings = Settings with { DoNotDisturb = quiet };
            _save?.Invoke (Settings);
            _notices!.Quiet = quiet;
        }

        private void ShowBell ()
        {
            if (Bell is not { IsDisposed: false } bell || _notices is not { } notices)
                return;

            // While the list is open, what arrives in it is seen.
            (bell.Level, bell.Struck) = (notices.Unseen > 0 && NoticesOpen is null ? 1 : 0, notices.Quiet);
            bell.AccessibleName = (notices.Unseen > 0 ? $"Notifications, {notices.Unseen} missed" : "Notifications")
                + (notices.Quiet ? ", do not disturb" : "");
            bell.Invalidate ();
        }

        /// <summary>The button that opens the session menu.</summary>
        public Button? PowerButton { get; private set; }

        /// <summary>The tray icons on the panel.</summary>
        public TrayArea? Tray { get; private set; }

        /// <summary>The menu of a tray icon, while it is open.</summary>
        public TrayMenu? TrayMenu { get; private set; }

        /// <summary>The clock, which opens the calendar.</summary>
        public Button? Clock { get; private set; }

        /// <summary>The launcher, while it is open.</summary>
        public Launcher? Launcher { get; private set; }

        /// <summary>The session menu, while it is open.</summary>
        public SessionMenu? Menu { get; private set; }

        public void Show ()
        {
            Wallpaper?.Show ();
            ShowIcons ();
            Panel.Show ();
        }

        public void ToggleLauncher ()
        {
            Tip?.Close ();
            if (Launcher is { } open) {
                open.Close ();
                return;
            }

            Menu?.Close ();
            WindowMenu?.Close ();
            TrayMenu?.Close ();
            StatusOpen?.Close ();
            NoticesOpen?.Close ();
            var launcher = new Launcher (_applications (), Start);
            WaylandApplication.ShowAsLayer (launcher, new LayerOptions {
                Name = "launcher",
                Layer = Layer.Overlay,
                Anchor = Settings.Position switch {
                    PanelPosition.Bottom => Edges.Bottom | Edges.Left,
                    PanelPosition.Right => Edges.Top | Edges.Right,
                    _ => Edges.Top | Edges.Left
                },
                Margin = new Margins (Edge, Edge, Edge, Edge),
                Keyboard = KeyboardInteractivity.Exclusive
            });
            launcher.FormClosed += (_, _) => Launcher = null;
            Launcher = launcher;
            launcher.Show ();
        }

        public void ToggleMenu ()
        {
            Tip?.Close ();
            if (Menu is { } open) {
                open.Close ();
                return;
            }

            Launcher?.Close ();
            WindowMenu?.Close ();
            TrayMenu?.Close ();
            StatusOpen?.Close ();
            NoticesOpen?.Close ();
            var menu = new SessionMenu (_session);
            WaylandApplication.ShowAsLayer (menu, new LayerOptions {
                Name = "session",
                Layer = Layer.Overlay,
                // By the power button.
                Anchor = Settings.Position switch {
                    PanelPosition.Top => Edges.Top | Edges.Right,
                    PanelPosition.Left => Edges.Bottom | Edges.Left,
                    _ => Edges.Bottom | Edges.Right
                },
                Margin = new Margins (Edge, Edge, Edge, Edge),
                Keyboard = KeyboardInteractivity.Exclusive
            });
            menu.FormClosed += (_, _) => Menu = null;
            Menu = menu;
            menu.Show ();
        }

        private async void PressTray (TrayButton button, MouseButtons with)
        {
            var item = button.Tray;
            if (with is MouseButtons.Left or MouseButtons.Middle && !item.MenuIsAll
                && await _tray!.ActivateAsync (item, with == MouseButtons.Middle)) {
                TrayMenu?.Close ();
                return;
            }

            // Clicking the icon whose menu is open puts it away.
            if (TrayMenu is { } open) {
                open.Close ();
                if (open.Tray.Key == item.Key)
                    return;
            }

            // With the right button there is always a menu, if only to quit by.
            if (item.Menu is null && with != MouseButtons.Right) {
                _tray!.ContextMenu (item);
                return;
            }

            var entries = await _tray!.MenuAsync (item, 0);
            // The panel may have been rebuilt, or another menu opened, while that was fetched.
            if (TrayMenu is not null || button.IsDisposed)
                return;

            WindowMenu?.Close ();
            Launcher?.Close ();
            Menu?.Close ();
            StatusOpen?.Close ();
            NoticesOpen?.Close ();
            var menu = new TrayMenu (_tray, item, entries);
            // Level with the icon: how far it is from the far end of the panel.
            var (anchor, margin) = Beside (Tray!.Left + button.Right, Tray.Top + button.Bottom, Majorsilence.Shell.TrayMenu.Width_, menu.Height);
            WaylandApplication.ShowAsLayer (menu, new LayerOptions {
                Name = "session",
                Layer = Layer.Overlay,
                Anchor = anchor,
                Margin = margin,
                Keyboard = KeyboardInteractivity.Exclusive
            });
            menu.FormClosed += (_, _) => TrayMenu = null;
            TrayMenu = menu;
            menu.Show ();
        }

        public void ToggleStatus (StatusKind kind)
        {
            Tip?.Close ();
            if (StatusOpen is { } open) {
                open.Close ();
                if (open.Kind == kind)
                    return;
            }

            Launcher?.Close ();
            Menu?.Close ();
            WindowMenu?.Close ();
            TrayMenu?.Close ();
            NoticesOpen?.Close ();
            var button = Status[kind];
            var menu = new StatusMenu (kind, _status!, _more (kind), _pairing);
            var (anchor, margin) = Beside (button.Right, button.Bottom, StatusMenu.Width_, menu.Height);
            WaylandApplication.ShowAsLayer (menu, new LayerOptions {
                Name = "session",
                Layer = Layer.Overlay,
                Anchor = anchor,
                Margin = margin,
                Keyboard = KeyboardInteractivity.Exclusive
            });
            menu.FormClosed += (_, _) => {
                if (StatusOpen == menu)
                    StatusOpen = null;
            };
            StatusOpen = menu;
            menu.Show ();
        }

        // Where a menu goes that belongs to something ending at this point of the panel.
        private (Edges, Margins) Beside (int right, int bottom, int width, int height)
        {
            var size = Panel.ClientSize;
            if (Sideways) {
                var below = size.Height - bottom + Margin_;
                below = Math.Clamp (below, Edge, Math.Max (Edge, size.Height - height - Edge));
                return Settings.Position == PanelPosition.Left
                    ? (Edges.Bottom | Edges.Left, new Margins (Left: Edge, Top: 0, Right: 0, Bottom: below))
                    : (Edges.Bottom | Edges.Right, new Margins (Left: 0, Top: 0, Right: Edge, Bottom: below));
            }

            var beside = size.Width - right + Margin_;
            beside = Math.Clamp (beside, Edge, Math.Max (Edge, size.Width - width - Edge));
            return Settings.Position == PanelPosition.Top
                ? (Edges.Top | Edges.Right, new Margins (Left: 0, Top: Edge, Right: beside, Bottom: 0))
                : (Edges.Bottom | Edges.Right, new Margins (Left: 0, Top: 0, Right: beside, Bottom: Edge));
        }

        /// <summary>The menu of a window in the dock, while it is open.</summary>
        public ActionMenu? WindowMenu { get; private set; }

        private void ShowWindowMenu (DockButton button)
        {
            Tip?.Close ();
            Launcher?.Close ();
            Menu?.Close ();
            TrayMenu?.Close ();
            StatusOpen?.Close ();
            NoticesOpen?.Close ();
            WindowMenu?.Close ();
            var window = button.Window;
            var windows = _windows!;
            var menu = new ActionMenu (window.Title, [
                new (window.Minimized ? "Show" : "Minimize", () => windows.Minimize (window.Id)),
                new ("Close", () => windows.Close (window.Id, force: false)),
                new ("Force close", () => windows.Close (window.Id, force: true), "Unsaved work is lost. Close?")
            ]);
            var (anchor, margin) = Beside (Tasks!.Left + button.Left + button.Width, Tasks.Top + button.Top + button.Height, ActionMenu.Width_, menu.Height);
            WaylandApplication.ShowAsLayer (menu, new LayerOptions {
                Name = "session",
                Layer = Layer.Overlay,
                Anchor = anchor,
                Margin = margin,
                Keyboard = KeyboardInteractivity.Exclusive
            });
            menu.FormClosed += (_, _) => {
                if (WindowMenu == menu)
                    WindowMenu = null;
            };
            WindowMenu = menu;
            menu.Show ();
        }

        /// <summary>The bubble over the dock, while there is one.</summary>
        public DockTip? Tip { get; private set; }

        // Says what is under the pointer, beside the panel and level with it.
        private void Explain (DockButton? button)
        {
            Tip?.Close ();
            if (button is null || Launcher is not null || Menu is not null || TrayMenu is not null || WindowMenu is not null)
                return;

            var tip = new DockTip (button.Application, button.Window.Title);
            var panel = Panel.ClientSize;
            var (x, y) = (Tasks!.Left + button.Left + button.Width / 2, Tasks.Top + button.Top + button.Height / 2);
            var along = Sideways
                ? Math.Clamp (y - tip.Height / 2 + Margin_, Edge, Math.Max (Edge, panel.Height - tip.Height - Edge))
                : Math.Clamp (x - tip.Width / 2 + Margin_, Edge, Math.Max (Edge, panel.Width - tip.Width - Edge));
            var (anchor, margin) = Settings.Position switch {
                PanelPosition.Bottom => (Edges.Bottom | Edges.Left, new Margins (Left: along, Top: 0, Right: 0, Bottom: Edge)),
                PanelPosition.Left => (Edges.Top | Edges.Left, new Margins (Left: Edge, Top: along, Right: 0, Bottom: 0)),
                PanelPosition.Right => (Edges.Top | Edges.Right, new Margins (Left: 0, Top: along, Right: Edge, Bottom: 0)),
                _ => (Edges.Top | Edges.Left, new Margins (Left: along, Top: Edge, Right: 0, Bottom: 0))
            };
            WaylandApplication.ShowAsLayer (tip, new LayerOptions { Name = "tip", Layer = Layer.Overlay, Anchor = anchor, Margin = margin });
            tip.FormClosed += (_, _) => {
                if (Tip == tip)
                    Tip = null;
            };
            Tip = tip;
            tip.Show ();
        }

        /// <summary>Opens the settings window, or brings it forward.</summary>
        public void OpenSettings ()
        {
            if (_save is null)
                return;

            Launcher?.Close ();
            Menu?.Close ();
            WindowMenu?.Close ();
            TrayMenu?.Close ();
            StatusOpen?.Close ();
            NoticesOpen?.Close ();
            if (SettingsOpen is { } open) {
                open.Activate ();
                return;
            }

            var window = new SettingsWindow (Settings, Change, _windows is null ? null : _windows.CaptureShortcut, _windows?.Machine,
                _windows?.CanWarm == true, _power,
                _windows is null ? null : Wallpapers.Folders (), _windows, _apps, _suites, Start);
            window.FormClosed += (_, _) => SettingsOpen = null;
            SettingsOpen = window;
            window.Show ();
        }

        private void Change (Settings settings)
        {
            var before = Settings;
            // What the settings window does not offer stays as it is here.
            settings = Publish (before, settings with { SystemScheme = before.SystemScheme, DoNotDisturb = before.DoNotDisturb, Welcomed = before.Welcomed });
            Settings = settings;
            _save!.Invoke (settings);
            ShowIcons ();
            _windows?.Bind (settings.Keys);
            if (settings.Preferences != before.Preferences)
                _windows?.Configure (settings.Preferences);
            if (settings.Tiling != before.Tiling)
                _windows?.Tile (settings.Tiling);
            if (settings.Wallpaper != before.Wallpaper)
                _windows?.SetWallpaper (settings.Wallpaper);
            if ((before.NightLight, before.Warmth) != (settings.NightLight, settings.Warmth))
                Warm ();
            var recoloured = (before.Appearance, before.Accent, before.HighContrast)
                != (settings.Appearance, settings.Accent, settings.HighContrast) && Recolour ();
            if (!recoloured && (before.Position, before.Size, before.Opacity, before.Floating, before.KeyboardButton)
                == (settings.Position, settings.Size, settings.Opacity, settings.Floating, settings.KeyboardButton))
                return;

            Rebuild ();
        }

        private void Rebuild ()
        {
            WindowMenu?.Close ();
            TrayMenu?.Close ();
            StatusOpen?.Close ();
            NoticesOpen?.Close ();
            // Taken down and put up again: a surface cannot turn from a row into a column where it stands.
            Panel.Hide ();
            Fill (Panel);
            Panel.Show ();
        }

        // The night light follows the settings and the time of day.
        private void Warm () => _windows?.Warm (Settings.Kelvin (_now ()));

        /// <summary>The on-screen keyboard, while it is up.</summary>
        public OnScreenKeyboard? Keyboard { get; private set; }

        /// <summary>The panel's button for it, where it is wanted.</summary>
        public Button? KeyboardToggle { get; private set; }

        public void ToggleKeyboard ()
        {
            Tip?.Close ();
            if (Keyboard is { } open) {
                open.Close ();
                return;
            }

            if (_windows is not { } windows)
                return;

            var keyboard = new OnScreenKeyboard (windows.Type);
            WaylandApplication.ShowAsLayer (keyboard, new LayerOptions {
                Name = "keyboard",
                Layer = Layer.Overlay,
                Anchor = Edges.Bottom,
                // Windows make room for it, so that what is typed into stays in sight.
                ExclusiveZone = KeyBoard.Height_
            });
            keyboard.FormClosed += (_, _) => Keyboard = null;
            Keyboard = keyboard;
            keyboard.Show ();
            var here = Platform.Backend;
            windows.ReadKeys (KeyBoard.Characters, letters => here.Post (() => {
                if (!keyboard.IsDisposed)
                    keyboard.Label (letters);
            }));
        }

        private static string Scheme (Appearance chosen) => chosen == Appearance.Light ? "prefer-light" : "prefer-dark";

        // Tells the system, and so other programs, what was chosen here.
        private Settings Publish (Settings before, Settings settings)
        {
            if (_appearance is null)
                return settings;

            if (settings.HighContrast != before.HighContrast)
                _appearance.SetHighContrast (settings.HighContrast);
            if (settings.Accent != before.Accent && settings.Accent is { } accent)
                _appearance.SetAccent (GnomeName (accent));
            if (settings.Appearance == before.Appearance)
                return settings;

            if (settings.Appearance is Appearance.Light or Appearance.Dark) {
                // Kept, to be given back when the system is followed again.
                settings = settings with { SystemScheme = settings.SystemScheme ?? _appearance.ColorScheme };
                _appearance.ColorScheme = Scheme (settings.Appearance.Value);
            } else if (settings.SystemScheme is { } was) {
                _appearance.ColorScheme = was;
                settings = settings with { SystemScheme = null };
            }

            return settings;
        }

        private static string GnomeName (string accent) => accent == Accent.Own ? "teal" : accent;

        // False if the colours are what they were.
        private bool Recolour ()
        {
            var palette = Palette.For (Settings, _appearance);
            if (palette == Palette.Current)
                return false;

            Look.Apply (palette);
            _windows?.Restyle ();
            Wallpaper?.Invalidate (true);
            Icons?.Invalidate (true);
            SettingsOpen?.Recolour ();
            WelcomeOpen?.Recolour ();
            return true;
        }

        private void Start (DesktopEntry entry)
        {
            try {
                _start (entry);
            } catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) {
                Console.Error.WriteLine ($"Could not start {entry.Name}: {ex.Message}");
            }
        }

        private static Form CreateWallpaper (Color? color, string? image)
        {
            var form = new Form { Text = "Wallpaper" };
            if (color is { } plain)
                form.BackColor = plain;
            if (image is not null) {
                form.BackgroundImage = Majorsilence.Forms.Drawing.Image.FromFile (image);
                form.BackgroundImageLayout = ImageLayout.Zoom;
            } else if (color is null) {
                var picture = new Scenery { Dock = DockStyle.Fill };
                form.Controls.Add (picture);
            }

            WaylandApplication.ShowAsLayer (form, new LayerOptions {
                Name = "wallpaper",
                Layer = Layer.Background,
                Anchor = Edges.Top | Edges.Bottom | Edges.Left | Edges.Right,
                ExclusiveZone = -1
            });
            return form;
        }

        private Form CreatePanel ()
        {
            var form = new Form { Text = "Panel" };
            form.BackColor = System.Drawing.Color.Transparent;
            var timer = new Majorsilence.Forms.Timer { Interval = 1000 };
            timer.Tick += (_, _) => _tick ();
            timer.Start ();
            form.FormClosed += (_, _) => {
                timer.Dispose ();
                Tasks?.Detach ();
                if (_status is not null)
                    _status.Changed -= _showStatus;
            };
            form.SizeChanged += (_, _) => _arrange ();
            if (_tray is { } held) {
                // Heard on the bus's threads; the buttons belong to ours.
                _onTray = () => Platform.Backend.Post (() => {
                    if (form.IsDisposed)
                        return;
                    Tray!.Rebuild ();
                    // A menu goes with the icon it belongs to.
                    if (TrayMenu is { } menu && !held.Items.Any (i => i.Key == menu.Tray.Key))
                        menu.Close ();
                    _arrange ();
                });
                held.Changed += _onTray;
            }

            _windows?.Bind (Settings.Keys);
            _windows?.Configure (Settings.Preferences);
            _windows?.Tile (Settings.Tiling);
            _windows?.SetWallpaper (Settings.Wallpaper);
            Fill (form);
            return form;
        }

        // Puts the panel's things on it, as the settings have them, and says where it goes.
        private void Fill (Form form)
        {
            Tasks?.Detach ();
            foreach (var old in form.Controls.ToArray ()) {
                form.Controls.Remove (old);
                old.Dispose ();
            }

            var (sideways, thickness) = (Sideways, Thickness);
            var item = Math.Clamp (thickness - 8, 20, 40);
            var across = (thickness - item) / 2;
            form.Size = sideways ? new Size (thickness, 480) : new Size (640, thickness);
            // The stylesheet's colour, which the surface paints with as much solidity as was chosen.
            _ink = Theme.BackgroundColor;
            var surface = new PanelSurface (System.Drawing.Color.FromArgb (Settings.Opacity * 255 / 100, _ink), Settings.Floating ? 12 : 0) { Dock = DockStyle.Fill };
            form.Controls.Add (surface);

            var applications = new GlyphButton (Glyph.Applications) { AccessibleName = "Applications" };
            applications.Click += (_, _) => ToggleLauncher ();
            var clock = new GlyphButton (Glyph.None) { TextAlign = ContentAlignment.MiddleCenter };
            clock.StyleClasses.Add ("clock");
            clock.Click += (_, _) => _calendar?.Invoke ();
            Clock = clock;
            var charge = _battery?.Invoke () is { } first
                ? BatteryLabel = new Label { Text = Brief (first), TextAlign = sideways ? ContentAlignment.MiddleCenter : ContentAlignment.MiddleRight }
                : null;
            charge?.StyleClasses.Add ("muted");
            if (_status is not null)
                _status.Changed -= _showStatus;
            Status.Clear ();
            if (_status is { } status) {
                foreach (var (kind, glyph) in new[] { (StatusKind.Wifi, Glyph.Wifi), (StatusKind.Bluetooth, Glyph.Bluetooth), (StatusKind.Sound, Glyph.Speaker) }) {
                    var button = new StatusButton (glyph) { Visible = false };
                    button.Click += (_, _) => ToggleStatus (kind);
                    if (kind == StatusKind.Sound)
                        button.Turned += by => {
                            if (status.Volume is { } volume)
                                status.SetVolume (volume.Percent + 5 * by);
                        };
                    Status[kind] = button;
                }

                _showStatus = () => ShowStatus (status);
                status.Changed += _showStatus;
                ShowStatus (status);
            }

            var ticks = 0;
            void Tick ()
            {
                _status?.Tick ();
                Warm ();
                clock.Text = DateTime.Now.ToString (sideways ? "HH\nmm" : "ddd d MMM   HH:mm", CultureInfo.CurrentCulture);
                // Often enough to notice the charger, not so often as to matter.
                if (charge is not null && ++ticks % 5 == 0)
                    charge.Text = Brief (_battery!.Invoke () ?? string.Empty);
            }

            Tick ();
            _tick = Tick;

            surface.Controls.Add (applications);
            Tasks = null;
            if (_windows is { } windows) {
                Tasks = new TaskList (windows, _icons, sideways);
                Tasks.Hovered += Explain;
                Tasks.MenuWanted += ShowWindowMenu;
                surface.Controls.Add (Tasks);
            }

            surface.Controls.Add (clock);
            Tray = null;
            if (_tray is { } tray) {
                var icons = Tray = new TrayArea (tray, sideways);
                icons.Pressed += PressTray;
                surface.Controls.Add (icons);
                icons.Rebuild ();
            }

            foreach (var button in Status.Values)
                surface.Controls.Add (button);
            Bell = null;
            if (_notices is not null) {
                Bell = new StatusButton (Glyph.Bell);
                Bell.Click += (_, _) => ToggleNotices ();
                surface.Controls.Add (Bell);
                ShowBell ();
            }
            if (charge is not null)
                surface.Controls.Add (charge);
            KeyboardToggle = null;
            if (Settings.KeyboardButton && _windows is not null) {
                KeyboardToggle = new GlyphButton (Glyph.Keyboard) { AccessibleName = "On-screen keyboard" };
                KeyboardToggle.Click += (_, _) => ToggleKeyboard ();
                surface.Controls.Add (KeyboardToggle);
            }

            PowerButton = null;
            if (_session.Any) {
                var power = new GlyphButton (Glyph.Power) { AccessibleName = "Power" };
                power.Click += (_, _) => ToggleMenu ();
                surface.Controls.Add (power);
                PowerButton = power;
            }

            // The clock keeps the middle across the screen, or the foot of a column; the others share the rest.
            _arrange = () => {
                var length = sideways ? form.ClientSize.Height : form.ClientSize.Width;
                void Place (Control? control, int at, int extent, int width)
                {
                    if (control is null)
                        return;
                    if (sideways)
                        control.SetBounds ((thickness - width) / 2, at, width, extent);
                    else
                        control.SetBounds (at, (thickness - width) / 2, extent, width);
                }

                var start = Edge + (sideways ? item : 40) + Edge;
                Place (applications, Edge, sideways ? item : 40, item);
                var end = length - Edge;
                if (PowerButton is { } power) {
                    var extent = sideways ? item : 36;
                    Place (power, end - extent, extent, item);
                    end -= extent + Edge;
                }

                if (KeyboardToggle is { } keys) {
                    var extent = sideways ? item : 30;
                    Place (keys, end - extent, extent, item);
                    end -= extent + 2;
                }

                if (sideways) {
                    Place (clock, end - 44, 44, thickness - 4);
                    end -= 44 + Edge;
                }

                if (charge is not null) {
                    var extent = sideways ? 36 : BatteryWidth;
                    Place (charge, end - extent, extent, sideways ? thickness - 2 : item);
                    end -= extent + Edge;
                }

                foreach (var button in Status.Values.Reverse ().Where (b => b.Visible)) {
                    var extent = sideways ? item : 30;
                    Place (button, end - extent, extent, item);
                    end -= extent + 2;
                }

                if (Bell is not null) {
                    var extent = sideways ? item : 30;
                    Place (Bell, end - extent, extent, item);
                    end -= extent + 2;
                }

                if (Tray is { } icons) {
                    Place (icons, end - icons.Wanted, icons.Wanted, TrayArea.Item);
                    end -= icons.Wanted + Edge;
                }

                if (!sideways)
                    Place (clock, (length - ClockWidth) / 2, ClockWidth, item);
                var limit = sideways ? end : clock.Left - Edge;
                Place (Tasks, start, Math.Max (0, limit - start), item);
            };
            _arrange ();

            var margin = Margin_;
            WaylandApplication.ShowAsLayer (form, new LayerOptions {
                Name = "panel",
                Anchor = Settings.Position switch {
                    PanelPosition.Bottom => Edges.Bottom | Edges.Left | Edges.Right,
                    PanelPosition.Left => Edges.Left | Edges.Top | Edges.Bottom,
                    PanelPosition.Right => Edges.Right | Edges.Top | Edges.Bottom,
                    _ => Edges.Top | Edges.Left | Edges.Right
                },
                Margin = new Margins (margin, margin, margin, margin),
                ExclusiveZone = thickness
            });
        }

        private void ShowStatus (StatusMonitor status)
        {
            var moved = false;
            void Set (StatusKind kind, bool there, int level, bool struck)
            {
                if (!Status.TryGetValue (kind, out var button))
                    return;

                moved |= button.Visible != there;
                button.Visible = there;
                (button.Level, button.Struck) = (level, struck);
                button.Invalidate ();
            }

            // What the picture says, for a screen reader.
            void Say (StatusKind kind, string text)
            {
                if (Status.TryGetValue (kind, out var button))
                    button.AccessibleName = text;
            }

            var volume = status.Volume;
            Say (StatusKind.Sound, volume is null ? "Sound" : volume.Muted ? "Sound, muted" : $"Sound, {volume.Percent}%");
            Say (StatusKind.Wifi, status.Wifi is not { Enabled: true } ? "Wi-Fi, off"
                : status.Wifi.Current is { } joined ? $"Wi-Fi, {joined.Name}" : "Wi-Fi, not connected");
            Say (StatusKind.Bluetooth, status.Bluetooth?.Powered == true ? "Bluetooth, on" : "Bluetooth, off");
            Set (StatusKind.Sound, volume is not null, volume?.Percent switch { null or 0 => 0, < 34 => 1, < 67 => 2, _ => 3 }, volume?.Muted == true);
            var network = status.Wifi?.Current;
            Set (StatusKind.Wifi, status.Wifi is not null, network?.Signal switch { null => 0, < 40 => 1, < 70 => 2, _ => 3 }, status.Wifi?.Enabled == false);
            Set (StatusKind.Bluetooth, status.Bluetooth is not null, 3, status.Bluetooth?.Powered == false);
            if (moved)
                _arrange ();
        }

        // A column has room for the figure and a mark of where the power comes from.
        private string Brief (string battery)
        {
            if (!Sideways || battery.LastIndexOf (' ') is not (> 0 and var space))
                return battery;

            var mark = battery.StartsWith ("Charging", StringComparison.Ordinal) ? "+" : battery.StartsWith ("Plugged", StringComparison.Ordinal) ? "AC" : "";
            return mark.Length == 0 ? battery[(space + 1)..] : mark + "\n" + battery[(space + 1)..];
        }

        public void Dispose ()
        {
            if (_tray is not null)
                _tray.Changed -= _onTray;
            if (_windows is not null)
                _windows.Adjusted -= OnAdjusted;
            _levelShown?.Dispose ();
            Level?.Dispose ();
            Tip?.Dispose ();
            SettingsOpen?.Dispose ();
            WelcomeOpen?.Dispose ();
            TrayMenu?.Dispose ();
            WindowMenu?.Dispose ();
            StatusOpen?.Dispose ();
            NoticesOpen?.Dispose ();
            Keyboard?.Dispose ();
            if (_notices is not null)
                _notices.Changed -= ShowBell;
            Menu?.Dispose ();
            Launcher?.Dispose ();
            Icons?.Dispose ();
            Panel.Dispose ();
            if (_appearance is not null)
                _appearance.Changed -= _onAppearance;
            Wallpaper?.Dispose ();
        }
    }
}
