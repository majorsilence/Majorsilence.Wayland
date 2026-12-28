using Majorsilence.Forms;
using Majorsilence.Forms.Wayland;

namespace Majorsilence.Shell
{
    /// <summary>Locks the session, and unlocks it for the right password.</summary>
    internal static class Locker
    {
        /// <summary>Runs until unlocked. False if the screen could not be locked.</summary>
        public static bool Run (Func<string, Task<bool>> check)
        {
            var session = WaylandApplication.LockSession ();
            var refused = false;
            session.Finished += () => {
                refused = true;
                Application.Exit ();
            };

            var screens = new List<LockScreen> ();
            foreach (var output in WaylandApplication.Outputs) {
                var screen = new LockScreen (check, WaylandApplication.KeyLabel);
                WaylandApplication.ShowAsLock (screen, session, output);
                screen.Unlocked += () => {
                    // Unlocking any one of them lets them all close.
                    Application.Exit ();
                };
                screens.Add (screen);
            }

            if (screens.Count == 0)
                return false;

            foreach (var screen in screens.Skip (1))
                screen.Show ();
            Application.Run (screens[0]);

            if (refused || !screens.Exists (s => s.Accepted))
                return false;

            session.Unlock ();
            return true;
        }
    }
}
