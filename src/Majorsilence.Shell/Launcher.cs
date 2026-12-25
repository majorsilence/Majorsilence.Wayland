using Majorsilence.Forms;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>A list of applications, narrowed by typing: Enter starts one, Escape closes.</summary>
    internal sealed class Launcher : Form
    {
        private readonly IReadOnlyList<DesktopEntry> _all;
        private readonly Action<DesktopEntry> _start;

        public Launcher (IReadOnlyList<DesktopEntry> applications, Action<DesktopEntry> start)
        {
            _all = applications;
            _start = start;
            Text = "Applications";
            Size = new Size (360, 420);
            KeyPreview = true;

            Search = new TextBox { Dock = DockStyle.Top };
            List = new ListBox { Dock = DockStyle.Fill };
            // The one that fills goes in first, so the other has its room before it.
            Controls.Add (List);
            Controls.Add (Search);

            Search.TextChanged += (_, _) => Filter ();
            List.DoubleClick += (_, _) => Choose ();
            KeyDown += OnKey;
            Shown += (_, _) => Search.Focus ();
            Filter ();
        }

        public TextBox Search { get; }

        public ListBox List { get; }

        private void Filter ()
        {
            var wanted = Search.Text.Trim ();
            List.Items.Clear ();
            // Names that begin with what was typed come first.
            foreach (var entry in _all.Where (e => e.Name.Contains (wanted, StringComparison.CurrentCultureIgnoreCase))
                    .OrderBy (e => !e.Name.StartsWith (wanted, StringComparison.CurrentCultureIgnoreCase)))
                List.Items.Add (entry);
            if (List.Items.Count > 0)
                List.SelectedIndex = 0;
        }

        private void OnKey (object? sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
                Close ();
            else if (e.KeyCode == Keys.Enter)
                Choose ();
            else if (e.KeyCode is Keys.Up or Keys.Down && List.Items.Count > 0)
                List.SelectedIndex = Math.Clamp (List.SelectedIndex + (e.KeyCode == Keys.Up ? -1 : 1), 0, List.Items.Count - 1);
            else
                return;

            e.Handled = true;
            e.SuppressKeyPress = true;
        }

        private void Choose ()
        {
            if (List.SelectedItem is not DesktopEntry entry)
                return;

            Close ();
            _start (entry);
        }
    }
}
