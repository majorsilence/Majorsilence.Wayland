using Majorsilence.Forms;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Majorsilence.Wayland.Windowing;

namespace Majorsilence.Shell
{
    /// <summary>Locks the session, and unlocks it for the right password.</summary>
    internal static class Locker
    {
        /// <summary>Runs until unlocked. False if the screen could not be locked.</summary>
        /// <param name="check">Says whether a password is right.</param>
        /// <param name="offered">What else the lock screen will offer, once that is known.</param>
        public static bool Run (Func<string, Task<bool>> check, Task<LockActions>? offered = null)
        {
            var session = WaylandApplication.LockSession ();
            var screens = new List<LockScreen> ();
            // Any one that will not close keeps them all.
            void Leave ()
            {
                foreach (var screen in screens)
                    screen.Released = true;
                Application.Exit ();
            }

            var refused = false;
            session.Finished += () => {
                refused = true;
                Leave ();
            };

            var covered = new HashSet<Output> ();
            LockScreen Cover (Output output)
            {
                var screen = new LockScreen (check, WaylandApplication.KeyLabel);
                WaylandApplication.ShowAsLock (screen, session, output);
                // Unlocking any one of them lets them all close.
                screen.Unlocked += Leave;
                screens.Add (screen);
                covered.Add (output);
                // Locking does not wait for the answer.
                if (offered is { IsCompletedSuccessfully: true })
                    screen.Offer (offered.Result);
                return screen;
            }

            foreach (var output in WaylandApplication.Outputs)
                Cover (output);
            if (screens.Count == 0)
                return false;

            var backend = Platform.Backend;
            offered?.ContinueWith (found => backend.Post (() => {
                    foreach (var screen in screens)
                        screen.Offer (found.Result);
                }), CancellationToken.None, TaskContinuationOptions.OnlyOnRanToCompletion, TaskScheduler.Default);

            // One plugged in, or woken, while locked is black until it is covered too.
            void CoverNew ()
            {
                covered.IntersectWith (WaylandApplication.Outputs);
                foreach (var output in WaylandApplication.Outputs.Where (o => !covered.Contains (o)).ToArray ())
                    Cover (output).Show ();
            }

            foreach (var screen in screens.Skip (1).ToArray ())
                screen.Show ();
            WaylandApplication.OutputsChanged += CoverNew;
            try {
                Application.Run (screens[0]);
            } finally {
                WaylandApplication.OutputsChanged -= CoverNew;
            }

            if (refused || !screens.Exists (s => s.Accepted))
                return false;

            session.Unlock ();
            return true;
        }
    }
}
