using System.Runtime.InteropServices;
using System.Text;

namespace Majorsilence.Shell.Files
{
    /// <summary>What .NET does not say about a file: its sort, its owner and the file system it is on.</summary>
    internal static unsafe partial class Unix
    {
        public const int RegularFile = 0x8000, Folder = 0x4000, Link = 0xa000;

        /// <param name="Type">One of the above, or another for a device, pipe or socket.</param>
        /// <param name="Device">The file system it is on.</param>
        public readonly record struct Status (int Type, uint Owner, ulong Device);

        /// <summary>The file itself, not what it links to. Null if it cannot be looked at.</summary>
        public static Status? Look (string path)
        {
            // struct statx, which is the same on every processor.
            var status = stackalloc byte[256];
            const int here = -100, notFollowed = 0x100, basics = 0x7ff;
            if (Statx (here, path, notFollowed, basics, status) != 0)
                return null;

            return new Status (*(ushort*) (status + 28) & 0xf000, *(uint*) (status + 20),
                (ulong) *(uint*) (status + 136) << 32 | *(uint*) (status + 140));
        }

        /// <summary>The path with every link in it followed, or as it is if that cannot be done.</summary>
        public static string Real (string path)
        {
            var buffer = new byte[4097];
            fixed (byte* real = buffer)
                return RealPath (path, real) == 0 ? Path.GetFullPath (path) : Encoding.UTF8.GetString (buffer, 0, buffer.IndexOf ((byte) 0));
        }

        /// <summary>
        /// Gives anything another path on the same file system, a link as the link it is, which .NET will not do for
        /// one to a folder. What is there already is not replaced: it throws. Its HResult is the system's number.
        /// </summary>
        public static void Rename (string path, string target)
        {
            const int here = -100, notReplacing = 1, invalid = 22, exists = 17;
            if (RenameAt (here, path, here, target, notReplacing) == 0)
                return;

            var error = Marshal.GetLastPInvokeError ();
            if (error == invalid) {
                // A file system that cannot promise that: looked at first, then.
                error = Look (target) is not null ? exists : RenameAt (here, path, here, target, 0) == 0 ? 0 : Marshal.GetLastPInvokeError ();
                if (error == 0)
                    return;
            }

            throw new IOException (Marshal.GetPInvokeErrorMessage (error), error);
        }

        [LibraryImport ("libc", EntryPoint = "renameat2", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
        private static partial int RenameAt (int from, string path, int to, string target, uint flags);

        [LibraryImport ("libc", EntryPoint = "getuid")]
        public static partial uint User ();

        [LibraryImport ("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8)]
        private static partial int Statx (int directory, string path, int flags, uint mask, byte* status);

        [LibraryImport ("libc", EntryPoint = "realpath", StringMarshalling = StringMarshalling.Utf8)]
        private static partial nint RealPath (string path, byte* resolved);
    }
}
