namespace Majorsilence.Compositor
{
    // Windows put away: still open and on the panel, but not drawn, and never the active one. They are kept
    // at the bottom of their workspace's list, so the top of it is the active window unless all are away.
    internal sealed partial class Compositor
    {
        /// <summary>The window being worked in: the topmost one that is not put away, if there is one.</summary>
        public Toplevel? Active => Toplevels.Count > 0 && !Toplevels[^1].Minimized ? Toplevels[^1] : null;

        /// <summary>Puts a window of the workspace on screen away. <see cref="Activate"/> brings it back.</summary>
        public void Minimize (Toplevel window)
        {
            if (window.Minimized || !Toplevels.Contains (window))
                return;

            Seat.CancelDrag ();
            CloseAssist ();
            DismissPopups ();
            var wasActive = Active == window;
            Toplevels.Remove (window);
            Toplevels.Insert (0, window);
            window.Minimized = true;
            window.Surface.LeaveOutput ();
            window.Configure ();
            if (wasActive)
                Active?.Configure ();
            // Its dialogs go with it.
            foreach (var child in Toplevels.Where (t => t.Parent == window).ToArray ())
                Minimize (child);
            Retile ();
            Seat.Refresh ();
            ScheduleFrame ();
        }
    }
}
