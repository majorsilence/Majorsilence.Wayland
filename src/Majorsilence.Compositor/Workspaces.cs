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
            CloseAssist ();
            DismissPopups ();
            var leaving = Toplevels;
            Workspace = workspace;
            foreach (var window in leaving)
                window.Surface.LeaveOutput ();
            // The window that had the keyboard is told it is no longer the active one.
            if (leaving.Count > 0)
                leaving[^1].Configure ();

            foreach (var window in Toplevels)
                window.Surface.EnterOutput ();
            if (Toplevels.Count > 0)
                Toplevels[^1].Configure ();
            Seat.Refresh ();
            ScheduleFrame ();
        }

        /// <summary>Sends the active window to another workspace, staying on this one.</summary>
        public void MoveToWorkspace (int workspace)
        {
            if (workspace == Workspace || workspace is < 0 or >= WorkspaceCount || Toplevels.Count == 0)
                return;

            Seat.CancelDrag ();
            CloseAssist ();
            DismissPopups ();
            var window = Toplevels[^1];
            Toplevels.RemoveAt (Toplevels.Count - 1);
            var target = _workspaces[workspace];
            target.Add (window);
            window.Surface.LeaveOutput ();
            window.Configure ();
            if (Toplevels.Count > 0)
                Toplevels[^1].Configure ();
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
            => IsLocked ? surface.Root.Role is not (LockSurface or CursorRole) : surface.Root.Role is ShellSurface { Window: Toplevel window } && !Toplevels.Contains (window) && AllToplevels.Contains (window);
    }
}
