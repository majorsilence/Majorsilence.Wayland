using Majorsilence.Forms;
using Point = System.Drawing.Point;

namespace Majorsilence.Shell.Files
{
    /// <summary>What a right click on files offers, in the file window and on the desktop.</summary>
    internal static class FileMenu
    {
        /// <param name="folder">The folder shown, or null for the trash.</param>
        /// <param name="open">Opens one.</param>
        /// <param name="more">What else there is to offer where nothing is chosen.</param>
        public static ContextMenu Show (FileView view, Point at, FileWork work, string? folder, Action<FileItem> open, params (string Text, Action Act)[] more)
        {
            var menu = new ContextMenu ();
            void Add (string text, Action act) => menu.Items.Add (text, null, (_, _) => act ());
            void Rule ()
            {
                if (menu.Items.Count > 0)
                    menu.Items.Add (new MenuSeparatorItem ());
            }

            // As it is now: the menu taking the keyboard may let go of what was chosen.
            var chosen = view.Picked;
            // Home and the trash on the desktop are only for opening.
            var real = chosen.Where (i => i.Kind is not (FileKind.Home or FileKind.Trash)).ToArray ();
            if (chosen.Count == 1 && folder is not null)
                Add ("Open", () => open (chosen[0]));
            if (chosen is [{ Kind: FileKind.Trash }])
                Add ("Empty the trash…", work.EmptyTrash);
            if (real.Length > 0 && folder is null) {
                Add ("Put back", () => work.Restore (real));
                Add ("Delete for good…", () => work.Delete (real));
            } else if (real.Length > 0) {
                Rule ();
                Add ("Cut", () => work.Copy (real, cut: true));
                Add ("Copy", () => work.Copy (real, cut: false));
                if (real is [{ IsFolder: true } into])
                    Add ("Paste into it", () => work.Paste (into.Path));
                Rule ();
                if (real.Length == 1)
                    Add ("Rename…", () => work.Rename (real[0]));
                Add ("Move to the trash", () => work.ToTrash (real));
            } else if (chosen.Count == 0 && folder is not null) {
                Add ("New folder…", () => work.NewFolder (folder));
                Add ("Paste", () => work.Paste (folder));
                Add ("Select all", view.ChooseAll);
            } else if (chosen.Count == 0) {
                Add ("Empty the trash…", work.EmptyTrash);
            }

            if (chosen.Count == 0 && more.Length > 0) {
                Rule ();
                foreach (var (text, act) in more)
                    Add (text, act);
            }

            menu.Show (view, at);
            return menu;
        }

        /// <summary>The keys that mean the same in both. False if it is none of them.</summary>
        public static bool Key (KeyEventArgs e, FileView view, FileWork work, string? folder)
        {
            var real = view.Picked.Where (i => i.Kind is not (FileKind.Home or FileKind.Trash)).ToArray ();
            Action? act = (e.KeyCode, e.Control, e.Shift, e.Alt) switch {
                (Keys.A, true, false, false) => view.ChooseAll,
                (Keys.C, true, false, false) when folder is not null => () => work.Copy (real, cut: false),
                (Keys.X, true, false, false) when folder is not null => () => work.Copy (real, cut: true),
                (Keys.V, true, false, false) when folder is not null => () => work.Paste (folder),
                (Keys.N, true, true, false) when folder is not null => () => work.NewFolder (folder),
                (Keys.F2, false, false, false) when folder is not null && real.Length == 1 => () => work.Rename (real[0]),
                (Keys.Delete, false, false, false) when folder is not null => () => work.ToTrash (real),
                (Keys.Delete, false, _, false) => () => work.Delete (real),
                _ => null
            };
            if (act is null)
                return false;

            act ();
            e.Handled = e.SuppressKeyPress = true;
            return true;
        }
    }
}
