using System.ComponentModel;
using System.Globalization;
using Majorsilence.Forms;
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
        public const int PanelHeight = 36;

        private const int Edge = 6, Item = 28, ClockWidth = 190, BatteryWidth = 112;

        private readonly Func<IReadOnlyList<DesktopEntry>> _applications;
        private readonly Action<DesktopEntry> _start;

        private readonly SessionActions _session;
        private readonly IWindowList? _windows;
        private readonly Func<string?>? _battery;

        /// <param name="color">The wallpaper's colour; null for the desktop's own picture.</param>
        /// <param name="session">What the power button offers; without anything there is no button.</param>
        /// <param name="windows">Without it the panel lists no windows or workspaces.</param>
        /// <param name="battery">Says how the battery is, if there is one.</param>
        /// <param name="wallpaper">Make one; not where the compositor draws its own.</param>
        public Desktop (Color? color, string? image, Func<IReadOnlyList<DesktopEntry>> applications, Action<DesktopEntry> start,
            SessionActions? session = null, IWindowList? windows = null, Func<string?>? battery = null, bool wallpaper = true)
        {
            Look.Apply ();
            _battery = battery;
            _windows = windows;
            _session = session ?? new SessionActions ();
            _applications = applications;
            _start = start;
            Wallpaper = wallpaper ? CreateWallpaper (color, image) : null;
            Panel = CreatePanel ();
        }

        public Form? Wallpaper { get; }

        public Form Panel { get; }

        /// <summary>The workspaces and open windows on the panel, if it has them.</summary>
        public TaskList? Tasks { get; private set; }

        /// <summary>The panel's word on the battery, on a machine that has one.</summary>
        public Label? BatteryLabel { get; private set; }

        /// <summary>The button that opens the session menu.</summary>
        public Button? PowerButton { get; private set; }

        /// <summary>The launcher, while it is open.</summary>
        public Launcher? Launcher { get; private set; }

        /// <summary>The session menu, while it is open.</summary>
        public SessionMenu? Menu { get; private set; }

        public void Show ()
        {
            Wallpaper?.Show ();
            Panel.Show ();
        }

        public void ToggleLauncher ()
        {
            if (Launcher is { } open) {
                open.Close ();
                return;
            }

            Menu?.Close ();
            var launcher = new Launcher (_applications (), Start);
            WaylandApplication.ShowAsLayer (launcher, new LayerOptions {
                Name = "launcher",
                Layer = Layer.Overlay,
                Anchor = Edges.Top | Edges.Left,
                Margin = new Margins (Edge, Edge, 0, 0),
                Keyboard = KeyboardInteractivity.Exclusive
            });
            launcher.FormClosed += (_, _) => Launcher = null;
            Launcher = launcher;
            launcher.Show ();
        }

        public void ToggleMenu ()
        {
            if (Menu is { } open) {
                open.Close ();
                return;
            }

            Launcher?.Close ();
            var menu = new SessionMenu (_session);
            WaylandApplication.ShowAsLayer (menu, new LayerOptions {
                Name = "session",
                Layer = Layer.Overlay,
                Anchor = Edges.Top | Edges.Right,
                Margin = new Margins (0, Edge, Edge, 0),
                Keyboard = KeyboardInteractivity.Exclusive
            });
            menu.FormClosed += (_, _) => Menu = null;
            Menu = menu;
            menu.Show ();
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
            var form = new Form { Text = "Panel", Size = new Size (640, PanelHeight) };
            var applications = new GlyphButton (Glyph.Applications);
            applications.Click += (_, _) => ToggleLauncher ();
            applications.SetBounds (Edge, (PanelHeight - Item) / 2, 40, Item);
            var clock = new Label { TextAlign = ContentAlignment.MiddleCenter };
            clock.StyleClasses.Add ("clock");
            var charge = _battery?.Invoke () is { } first
                ? BatteryLabel = new Label { Text = first, TextAlign = ContentAlignment.MiddleRight }
                : null;
            charge?.StyleClasses.Add ("muted");
            var ticks = 0;
            void Tick ()
            {
                clock.Text = DateTime.Now.ToString ("ddd d MMM   HH:mm", CultureInfo.CurrentCulture);
                // Often enough to notice the charger, not so often as to matter.
                if (charge is not null && ++ticks % 5 == 0)
                    charge.Text = _battery!.Invoke () ?? string.Empty;
            }

            Tick ();
            var timer = new Majorsilence.Forms.Timer { Interval = 1000 };
            timer.Tick += (_, _) => Tick ();
            timer.Start ();
            form.FormClosed += (_, _) => timer.Dispose ();

            form.Controls.Add (applications);
            if (_windows is { } windows) {
                Tasks = new TaskList (windows);
                var tasks = Tasks;
                form.Controls.Add (tasks);
                form.FormClosed += (_, _) => tasks.Detach ();
            }

            form.Controls.Add (clock);
            if (charge is not null)
                form.Controls.Add (charge);
            if (_session.Any) {
                var power = new GlyphButton (Glyph.Power);
                power.Click += (_, _) => ToggleMenu ();
                form.Controls.Add (power);
                PowerButton = power;
            }

            // The clock keeps the middle, and the others share what is left of it on either side.
            void Arrange ()
            {
                var width = form.ClientSize.Width;
                var y = (PanelHeight - Item) / 2;
                clock.SetBounds ((width - ClockWidth) / 2, y, ClockWidth, Item);
                var right = width - Edge;
                if (PowerButton is { } power) {
                    power.SetBounds (right - 36, y, 36, Item);
                    right -= 36 + Edge;
                }

                charge?.SetBounds (right - BatteryWidth, y, BatteryWidth, Item);
                Tasks?.SetBounds (Edge + 46, y, Math.Max (0, clock.Left - Edge - 52), Item);
            }

            form.SizeChanged += (_, _) => Arrange ();
            Arrange ();

            WaylandApplication.ShowAsLayer (form, new LayerOptions {
                Name = "panel",
                Anchor = Edges.Top | Edges.Left | Edges.Right,
                ExclusiveZone = PanelHeight
            });
            return form;
        }

        public void Dispose ()
        {
            Menu?.Dispose ();
            Launcher?.Dispose ();
            Panel.Dispose ();
            Wallpaper?.Dispose ();
        }
    }
}
