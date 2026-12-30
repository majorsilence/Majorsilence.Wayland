using Majorsilence.Shell;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// The panel and launcher, in this process on a thread of their own. They talk to the compositor
    /// over its socket like any client, so neither waits on the other.
    /// </summary>
    internal sealed class DesktopThread : IDisposable
    {
        private Thread? _thread;
        private volatile bool _closing;

        /// <summary>Starts it. The compositor must be dispatching soon after, to answer it.</summary>
        public void Start (string display, string terminal, IWindowList? windows, bool power, string? xDisplay = null)
        {
            _thread = new Thread (() => {
                try {
                    DesktopSession.Run (display, null, null, terminal, power ? ["--lock", "--hardware"] : ["--lock"], windows,
                        windows is null ? null : windows.LogOut, power,
                        // The compositor draws that itself.
                        wallpaper: false, xDisplay: xDisplay);
                } catch (Exception ex) {
                    // Whatever went wrong with the panel, the windows stay. At the end it is only our going away.
                    if (!_closing)
                        Console.Error.WriteLine ($"The desktop stopped: {ex.Message}");
                }
            }) { IsBackground = true, Name = "desktop" };
            _thread.Start ();
        }

        /// <summary>Says that the compositor is leaving, before it does.</summary>
        public void Closing () => _closing = true;

        /// <summary>Waits for it to notice that the compositor has gone.</summary>
        public void Dispose ()
        {
            _closing = true;
            _thread?.Join (TimeSpan.FromSeconds (2));
        }
    }
}
