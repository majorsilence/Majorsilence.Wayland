using Majorsilence.Forms;
using Majorsilence.Forms.Backends;

namespace Majorsilence.Shell
{
    /// <summary>The panel's middle: a button for each workspace, then a dock of the open windows.</summary>
    internal sealed class TaskList : Panel
    {
        private const int WorkspaceWidth = 24, Gap = 4, Space = 10;
        // These are always offered; a higher one only while it is in use.
        private const int Offered = 4;

        private readonly IWindowList _windows;
        private readonly AppIcons _icons;
        private WindowList? _shown;
        private volatile bool _detached;
        private readonly bool _column;

        /// <param name="column">Down a panel at the side.</param>
        public TaskList (IWindowList windows, AppIcons icons, bool column = false)
        {
            _column = column;
            _icons = icons;
            _windows = windows;
            SizeChanged += (_, _) => Arrange ();
            windows.Changed += OnChanged;
            Rebuild ();
        }

        /// <summary>The buttons of the workspaces, by number from 0.</summary>
        public Dictionary<int, Button> Workspaces { get; } = new ();

        /// <summary>The buttons of the open windows, by <see cref="OpenWindow.Id"/>.</summary>
        public Dictionary<int, Button> Windows { get; } = new ();

        /// <summary>The pointer came over a window's icon, or with null left the one it was on.</summary>
        public event Action<DockButton?>? Hovered;

        /// <summary>A window's icon was pressed with the right button.</summary>
        public event Action<DockButton>? MenuWanted;

        /// <summary>Stops listening to the compositor.</summary>
        public void Detach ()
        {
            _detached = true;
            _windows.Changed -= OnChanged;
        }

        // Heard on the compositor's thread; the buttons belong to ours.
        private void OnChanged () => Platform.Backend.Post (() => {
            if (!_detached)
                Rebuild ();
        });

        private void Rebuild ()
        {
            var list = _windows.Current;
            if (ReferenceEquals (list, _shown))
                return;

            _shown = list;
            // What was under the pointer is about to go.
            Hovered?.Invoke (null);
            foreach (var button in Workspaces.Values.Concat (Windows.Values).ToArray ()) {
                Controls.Remove (button);
                button.Dispose ();
            }

            Workspaces.Clear ();
            Windows.Clear ();
            for (var i = 0; i < 32; i++) {
                if (i >= Offered && i != list.Workspace && (list.Occupied & 1 << i) == 0)
                    continue;

                var number = i;
                var button = Add ((i + 1).ToString (System.Globalization.CultureInfo.CurrentCulture), "workspace");
                if ((list.Occupied & 1 << i) != 0)
                    button.StyleClasses.Add ("occupied");
                if (i == list.Workspace)
                    button.StyleClasses.Add ("current");
                else if ((list.Urgent & 1 << i) != 0)
                    button.StyleClasses.Add ("calling");
                button.Click += (_, _) => _windows.SwitchWorkspace (number);
                button.AccessibleName = $"Workspace {i + 1}";
                Workspaces[i] = button;
            }

            foreach (var window in list.Windows) {
                var app = _icons.Find (window.AppId);
                // Our own settings window has no application's icon: it has the gear.
                var ours = window.Title == "Settings" && app.Icon is null;
                var button = new DockButton (window, ours ? new AppIcons.App ("Settings", null) : app, ours ? Glyph.Settings : Glyph.None);
                button.Hover += over => Hovered?.Invoke (over ? button : null);
                Controls.Add (button);
                if (window.Active)
                    button.StyleClasses.Add ("current");
                if (window.Urgent)
                    button.StyleClasses.Add ("calling");
                button.Click += (_, _) => _windows.Activate (window.Id);
                button.MenuWanted += () => MenuWanted?.Invoke (button);
                Windows[window.Id] = button;
            }

            Arrange ();
        }

        /// <summary>For a button to show as it is: it would otherwise take an "&amp;" for the mark of a shortcut key.</summary>
        public static string Verbatim (string text) => text.Replace ("&", "&&", StringComparison.Ordinal);

        private GlyphButton Add (string text, string style)
        {
            var button = new GlyphButton (Glyph.None) { Text = text, AutoEllipsis = true };
            button.StyleClasses.Add (style);
            Controls.Add (button);
            return button;
        }

        private void Arrange ()
        {
            if (_column) {
                ArrangeColumn ();
                return;
            }

            var x = 0;
            foreach (var (_, button) in Workspaces.OrderBy (w => w.Key)) {
                button.SetBounds (x, (Height - 22) / 2, WorkspaceWidth, 22);
                x += WorkspaceWidth + Gap;
            }

            if (Windows.Count == 0)
                return;

            x += Space;
            // Square, and smaller if that is what it takes for none to go off the end.
            var side = Math.Clamp ((Width - x) / Windows.Count - Gap, 1, Height);
            foreach (var (_, button) in Windows.OrderBy (w => w.Key)) {
                button.SetBounds (x, (Height - side) / 2, side, side);
                x += side + Gap;
            }
        }

        private void ArrangeColumn ()
        {
            var y = 0;
            foreach (var (_, button) in Workspaces.OrderBy (w => w.Key)) {
                button.SetBounds ((Width - WorkspaceWidth) / 2, y, WorkspaceWidth, 22);
                y += 22 + Gap;
            }

            if (Windows.Count == 0)
                return;

            y += Space;
            var height = Math.Clamp ((Height - y) / Windows.Count - Gap, 1, Width);
            foreach (var (_, button) in Windows.OrderBy (w => w.Key)) {
                button.SetBounds ((Width - height) / 2, y, height, height);
                y += height + Gap;
            }
        }
    }
}
