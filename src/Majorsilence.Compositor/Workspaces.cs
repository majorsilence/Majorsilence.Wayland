namespace Majorsilence.Compositor
{
    // Several sets of windows, of which one is on screen.
    internal sealed partial class Compositor
    {
        public const int WorkspaceCount = 9;

        private readonly List<Toplevel>[] _workspaces = Enumerable.Range (0, WorkspaceCount).Select (_ => new List<Toplevel> ()).ToArray ();

        /// <summary>Which workspace is on screen, from 0.</summary>
        public int Workspace { get; private set; }

        /// <summary>The windows on screen, bottom first: those of the current workspace.</summary>
        public List<Toplevel> Toplevels => _workspaces[Workspace];

        /// <summary>The windows of every workspace.</summary>
        public IEnumerable<Toplevel> AllToplevels => _workspaces.SelectMany (w => w);

        /// <summary>The windows of one workspace, bottom first.</summary>
        public IReadOnlyList<Toplevel> WindowsOn (int workspace) => _workspaces[workspace];

        /// <summary>Shows another workspace.</summary>
        public void SwitchWorkspace (int workspace)
        {
            if (workspace == Workspace || workspace is < 0 or >= WorkspaceCount)
                return;

            Seat.CancelDrag ();
            CloseOverview ();
            CloseAssist ();
            DismissPopups ();
            var leaving = Toplevels;
            Workspace = workspace;
            foreach (var window in leaving)
                window.Surface.LeaveOutput ();
            // The window that had the keyboard is told it is no longer the active one.
            if (leaving.Count > 0 && !leaving[^1].Minimized)
                leaving[^1].Configure ();

            foreach (var window in Toplevels)
                if (!window.Minimized)
                    window.Surface.EnterOutput ();
            Active?.Configure ();
            Seat.Refresh ();
            ScheduleFrame ();
        }

        /// <summary>Sends the active window to another workspace, staying on this one.</summary>
        public void MoveToWorkspace (int workspace)
        {
            if (Active is { } window)
                MoveToWorkspace (window, workspace);
        }

        /// <summary>Sends any window to another workspace, staying on this one.</summary>
        public void MoveToWorkspace (Toplevel window, int workspace)
        {
            var source = Array.FindIndex (_workspaces, w => w.Contains (window));
            if (source < 0 || source == workspace || workspace is < 0 or >= WorkspaceCount)
                return;

            Seat.CancelDrag ();
            CloseAssist ();
            DismissPopups ();
            ForgetTile (window);
            _workspaces[source].Remove (window);
            _workspaces[workspace].Add (window);
            if (source == Workspace)
                window.Surface.LeaveOutput ();
            else if (workspace == Workspace && !window.Minimized)
                window.Surface.EnterOutput ();
            Retile ();
            window.Configure ();
            Active?.Configure ();
            Seat.Refresh ();
            ScheduleFrame ();
        }

        private void DismissPopups ()
        {
            while (Popups.Count > 0)
                Popups[^1].Dismiss ();
        }

        // Whether the surface belongs to a window that is waiting on another workspace.
        private bool IsHidden (Surface surface)
            => IsLocked ? surface.Root.Role is not (LockSurface or CursorRole) : surface.Root.Role is IWindowRole { Window: Toplevel window } && (window.Minimized || !Toplevels.Contains (window)) && AllToplevels.Contains (window);
    }
}
