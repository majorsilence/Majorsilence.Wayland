using Majorsilence.Forms;
using Majorsilence.Forms.Backends;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell
{
    /// <summary>The panel's middle: a button for each workspace, then one for each window.</summary>
    internal sealed class TaskList : Panel
    {
        private const int WorkspaceWidth = 28, WindowWidth = 200, Gap = 2, Space = 8;
        // These are always offered; a higher one only while it is in use.
        private const int Offered = 4;

        private static readonly Color Idle = Color.FromArgb (0x37, 0x41, 0x51), Current = Color.FromArgb (0x25, 0x63, 0xeb);
        private static readonly Color Calling = Color.FromArgb (0xd9, 0x77, 0x06);
        private static readonly Color Away = Color.FromArgb (0x9c, 0xa3, 0xaf);

        private readonly IWindowList _windows;
        private WindowList? _shown;
        private volatile bool _detached;

        public TaskList (IWindowList windows)
        {
            _windows = windows;
            SizeChanged += (_, _) => Arrange ();
            windows.Changed += OnChanged;
            Rebuild ();
        }

        /// <summary>The buttons of the workspaces, by number from 0.</summary>
        public Dictionary<int, Button> Workspaces { get; } = new ();

        /// <summary>The buttons of the open windows, by <see cref="OpenWindow.Id"/>.</summary>
        public Dictionary<int, Button> Windows { get; } = new ();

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
                var button = Add ((i + 1).ToString (System.Globalization.CultureInfo.CurrentCulture), i == list.Workspace, (list.Urgent & 1 << i) != 0);
                button.Click += (_, _) => _windows.SwitchWorkspace (number);
                Workspaces[i] = button;
            }

            foreach (var window in list.Windows) {
                var button = Add (Verbatim (window.Title), window.Active, window.Urgent);
                // Dimmed: it is open, but nowhere to be seen.
                if (window.Minimized)
                    button.ForeColor = Away;
                button.Click += (_, _) => _windows.Activate (window.Id);
                Windows[window.Id] = button;
            }

            Arrange ();
        }

        /// <summary>For a button to show as it is: it would otherwise take an "&amp;" for the mark of a shortcut key.</summary>
        public static string Verbatim (string text) => text.Replace ("&", "&&", StringComparison.Ordinal);

        private Button Add (string text, bool current, bool calling)
        {
            var button = new Button { Text = text, AutoEllipsis = true, ForeColor = Color.White, BackColor = current ? Current : calling ? Calling : Idle };
            Controls.Add (button);
            return button;
        }

        private void Arrange ()
        {
            var x = Space;
            foreach (var (_, button) in Workspaces.OrderBy (w => w.Key)) {
                button.SetBounds (x, 0, WorkspaceWidth, Height);
                x += WorkspaceWidth + Gap;
            }

            if (Windows.Count == 0)
                return;

            x += Space;
            // Sharing what is left, so that none goes off the end.
            var width = Math.Clamp ((Width - x) / Windows.Count - Gap, 1, WindowWidth);
            foreach (var (_, button) in Windows.OrderBy (w => w.Key)) {
                button.SetBounds (x, 0, width, Height);
                x += width + Gap;
            }
        }
    }
}
