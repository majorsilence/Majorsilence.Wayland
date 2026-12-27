using System.ComponentModel;
using System.Diagnostics;

namespace Majorsilence.Shell
{
    /// <summary>Starts Orca, and stops it again.</summary>
    internal sealed class ScreenReader (Func<ProcessStartInfo, Process?> start)
    {
        private Process? _running;

        public void Toggle ()
        {
            try {
                if (_running is { HasExited: false }) {
                    _running.Kill (entireProcessTree: true);
                    _running.Dispose ();
                    _running = null;
                    return;
                }

                _running?.Dispose ();
                // In the place of one started some other way, if there is one.
                _running = start (new ProcessStartInfo ("orca") { ArgumentList = { "--replace" } });
            } catch (Exception ex) when (ex is Win32Exception or InvalidOperationException) {
                Console.Error.WriteLine ($"Could not start or stop the screen reader: {ex.Message}");
            }
        }
    }
}
