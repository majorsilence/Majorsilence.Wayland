using System.ComponentModel;
using System.Diagnostics;

namespace Majorsilence.Shell.Files
{
    /// <summary>Opens files with whatever the person has chosen for them.</summary>
    internal static class FileOpener
    {
        /// <summary>What a file on the desktop that starts a program says, if it may.</summary>
        /// <returns>The entry, and whether it may be started: files from elsewhere could be made to look like anything.</returns>
        public static (DesktopEntry? Entry, bool Allowed) Program (string path, IEnumerable<string> folders, string language)
        {
            try {
                var entry = DesktopEntry.Parse (File.ReadLines (path).Where (l => !l.StartsWith ("NoDisplay", StringComparison.Ordinal)), language);
                var real = Unix.Real (path);
                // Put there by an installed package or by the person's own hand, or marked by them as a program.
                var allowed = folders.Any (f => real.StartsWith (Unix.Real (f) + "/", StringComparison.Ordinal))
                    || (File.GetUnixFileMode (real) & UnixFileMode.UserExecute) != 0;
                return (entry, allowed);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                return (null, false);
            }
        }

        public static void Allow (string path) => File.SetUnixFileMode (path, File.GetUnixFileMode (path) | UnixFileMode.UserExecute);

        /// <summary>Starts it and forgets about it.</summary>
        /// <returns>What went wrong, or null.</returns>
        public static string? Start (ProcessStartInfo start)
        {
            try {
                Process.Start (start)?.Dispose ();
                return null;
            } catch (Exception ex) when (ex is Win32Exception or IOException or InvalidOperationException) {
                return ex.Message;
            }
        }

        /// <summary>How to open a file, or a folder with another file manager, as the person has it set.</summary>
        public static ProcessStartInfo Default (string path) => new ("xdg-open") { ArgumentList = { path } };
    }
}
