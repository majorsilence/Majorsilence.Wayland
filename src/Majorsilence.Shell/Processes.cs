using System.Runtime.InteropServices;

namespace Majorsilence.Shell
{
    /// <summary>Ending another program.</summary>
    internal static partial class Processes
    {
        private const int Terminate = 15, Kill = 9;

        /// <summary>
        /// Asks a program to leave, or with <paramref name="force"/> ends it where it stands. Never this one:
        /// some windows are the desktop's own.
        /// </summary>
        public static void End (int process, bool force)
        {
            if (process > 1 && process != Environment.ProcessId)
                _ = Signal (process, force ? Kill : Terminate);
        }

        [LibraryImport ("libc", EntryPoint = "kill")]
        private static partial int Signal (int process, int signal);
    }
}
