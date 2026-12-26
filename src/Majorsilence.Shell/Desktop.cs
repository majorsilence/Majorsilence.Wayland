using System.ComponentModel;
using System.Globalization;
using Majorsilence.Forms;
using Majorsilence.Forms.Wayland;
using Majorsilence.Wayland.Windowing;
using Color = System.Drawing.Color;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>The wallpaper and panel, and the launcher the panel opens.</summary>
    internal sealed class Desktop : IDisposable
    {
        public const int PanelHeight = 32;

        private readonly Func<IReadOnlyList<DesktopEntry>> _applications;
        private readonly Action<DesktopEntry> _start;

        private readonly Action? _lock;
        private readonly IWindowList? _windows;
        private readonly Func<string?>? _battery;

        /// <param name="lockScreen">Locks the screen; without it there is no button for that.</param>
        /// <param name="windows">Without it the panel lists no windows or workspaces.</param>
        /// <param name="battery">Says how the battery is, if there is one.</param>
        public Desktop (Color color, string? image, Func<IReadOnlyList<DesktopEntry>> applications, Action<DesktopEntry> start,
            Action? lockScreen = null, IWindowList? windows = null, Func<string?>? battery = null)
        {
            _battery = battery;
            _windows = windows;
            _lock = lockScreen;
            _applications = applications;
            _start = start;
            Wallpaper = CreateWallpaper (color, image);
            Panel = CreatePanel ();
        }

        public Form Wallpaper { get; }

        public Form Panel { get; }

        /// <summary>The workspaces and open windows on the panel, if it has them.</summary>
        public TaskList? Tasks { get; private set; }

        /// <summary>The panel's word on the battery, on a machine that has one.</summary>
        public Label? BatteryLabel { get; private set; }

        /// <summary>The launcher, while it is open.</summary>
        public Launcher? Launcher { get; private set; }

        public void Show ()
        {
            Wallpaper.Show ();
            Panel.Show ();
        }

        public void ToggleLauncher ()
        {
            if (Launcher is { } open) {
                open.Close ();
                return;
            }

            var launcher = new Launcher (_applications (), Start);
            WaylandApplication.ShowAsLayer (launcher, new LayerOptions {
                Name = "launcher",
                Layer = Layer.Overlay,
                Keyboard = KeyboardInteractivity.Exclusive
            });
            launcher.FormClosed += (_, _) => Launcher = null;
            Launcher = launcher;
            launcher.Show ();
        }

        private void Start (DesktopEntry entry)
        {
            try {
                _start (entry);
            } catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) {
                Console.Error.WriteLine ($"Could not start {entry.Name}: {ex.Message}");
            }
        }

        private static Form CreateWallpaper (Color color, string? image)
        {
            var form = new Form { Text = "Wallpaper", BackColor = color };
            if (image is not null) {
                form.BackgroundImage = Majorsilence.Forms.Drawing.Image.FromFile (image);
                form.BackgroundImageLayout = ImageLayout.Zoom;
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
            var form = new Form { Text = "Panel", BackColor = Color.FromArgb (0x1f, 0x29, 0x37), Size = new Size (640, PanelHeight) };
            var applications = new Button {
                Text = "Applications",
                Dock = DockStyle.Left,
                Width = 120,
                ForeColor = Color.White,
                BackColor = Color.FromArgb (0x37, 0x41, 0x51)
            };
            applications.Click += (_, _) => ToggleLauncher ();
            var clock = new Label {
                Dock = DockStyle.Right,
                Width = 170,
                ForeColor = Color.White,
                BackColor = form.BackColor,
                TextAlign = ContentAlignment.MiddleRight
            };
            var charge = _battery?.Invoke () is { } first
                ? BatteryLabel = new Label {
                    Text = first,
                    Dock = DockStyle.Right,
                    Width = 110,
                    ForeColor = Color.White,
                    BackColor = form.BackColor,
                    TextAlign = ContentAlignment.MiddleRight
                }
                : null;
            var ticks = 0;
            void Tick ()
            {
                clock.Text = DateTime.Now.ToString ("ddd d MMM  HH:mm  ", CultureInfo.CurrentCulture);
                // Often enough to notice the charger, not so often as to matter.
                if (charge is not null && ++ticks % 5 == 0)
                    charge.Text = _battery!.Invoke () ?? string.Empty;
            }

            Tick ();
            var timer = new Majorsilence.Forms.Timer { Interval = 1000 };
            timer.Tick += (_, _) => Tick ();
            timer.Start ();
            form.FormClosed += (_, _) => timer.Dispose ();
            // First, so that it takes what room the others leave.
            if (_windows is { } windows) {
                var tasks = new TaskList (windows) { Dock = DockStyle.Fill, BackColor = form.BackColor };
                form.Controls.Add (tasks);
                form.FormClosed += (_, _) => tasks.Detach ();
                Tasks = tasks;
            }

            form.Controls.Add (applications);
            if (charge is not null)
                form.Controls.Add (charge);
            form.Controls.Add (clock);
            if (_lock is not null) {
                var lockButton = new Button {
                    Text = "Lock",
                    Dock = DockStyle.Right,
                    Width = 70,
                    ForeColor = Color.White,
                    BackColor = applications.BackColor
                };
                lockButton.Click += (_, _) => _lock ();
                form.Controls.Add (lockButton);
            }

            WaylandApplication.ShowAsLayer (form, new LayerOptions {
                Name = "panel",
                Anchor = Edges.Top | Edges.Left | Edges.Right,
                ExclusiveZone = PanelHeight
            });
            return form;
        }

        public void Dispose ()
        {
            Launcher?.Dispose ();
            Panel.Dispose ();
            Wallpaper.Dispose ();
        }
    }
}
