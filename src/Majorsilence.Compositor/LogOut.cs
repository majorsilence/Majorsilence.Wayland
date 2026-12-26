using System.Diagnostics;
using Majorsilence.Wayland.Server;

namespace Majorsilence.Compositor
{
    // Ending the session. The windows are asked to close first, so that a program with unsaved work can ask
    // about it: while one stays open, the session stays too.
    internal sealed partial class Compositor
    {
        private WaylandTimer? _leaving;
        private long _leavingSince;
        private bool _held;

        /// <summary>Ends this compositor. Without it the session is not ours to end.</summary>
        public Action? Quit { get; set; }

        /// <summary>Raised when a log out is given up, windows having stayed open.</summary>
        public event Action? LogOutHeld;

        /// <summary>How long the windows are given to close.</summary>
        public TimeSpan LogOutPatience { get; set; } = TimeSpan.FromSeconds (5);

        /// <summary>
        /// Closes every window and then the session. Asked for again after windows have stayed open, it ends
        /// the session with them.
        /// </summary>
        public void LogOut ()
        {
            if (Quit is null || IsLocked)
                return;

            if (_held) {
                Quit ();
                return;
            }

            foreach (var window in AllToplevels.ToArray ())
                window.Close ();
            _leavingSince = Stopwatch.GetTimestamp ();
            _leaving ??= Server.CreateTimer (Leave);
            _leaving.Start (TimeSpan.FromMilliseconds (50));
            Server.Flush ();
        }

        private void Leave ()
        {
            if (!AllToplevels.Any ()) {
                Quit?.Invoke ();
            } else if (Stopwatch.GetElapsedTime (_leavingSince) < LogOutPatience) {
                _leaving!.Start (TimeSpan.FromMilliseconds (100));
            } else {
                _held = true;
                LogOutHeld?.Invoke ();
            }
        }
    }
}
