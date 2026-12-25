using System.ComponentModel;
using System.Runtime.InteropServices;

namespace Majorsilence.Compositor.Hardware
{
    // The kernel calls that driving hardware takes.
    internal static unsafe partial class Native
    {
        public const int ReadWrite = 2, CloseOnExec = 0x80000, NonBlocking = 0x800;
        private const int Interrupted = 4, TryAgain = 11;

        [LibraryImport ("libc", EntryPoint = "open", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        public static partial int Open (string path, int flags);

        [LibraryImport ("libc", EntryPoint = "close", SetLastError = true)]
        public static partial int Close (int descriptor);

        [LibraryImport ("libc", EntryPoint = "read", SetLastError = true)]
        public static partial nint Read (int descriptor, byte* buffer, nint count);

        [LibraryImport ("libc", EntryPoint = "ioctl", SetLastError = true)]
        private static partial int Ioctl (int descriptor, nuint request, void* argument);

        [LibraryImport ("libc", EntryPoint = "ioctl", SetLastError = true)]
        private static partial int Ioctl (int descriptor, nuint request, nint argument);

        [LibraryImport ("libc", EntryPoint = "mmap", SetLastError = true)]
        public static partial nint Map (nint address, nuint length, int protection, int flags, int descriptor, long offset);

        [LibraryImport ("libc", EntryPoint = "munmap", SetLastError = true)]
        public static partial int Unmap (nint address, nuint length);

        // As drmIoctl does: a call that was interrupted is made again.
        public static bool TryControl (int descriptor, nuint request, void* argument)
        {
            int result;
            do
                result = Ioctl (descriptor, request, argument);
            while (result != 0 && Marshal.GetLastPInvokeError () is Interrupted or TryAgain);
            return result == 0;
        }

        public static void Control (int descriptor, nuint request, void* argument, string what)
        {
            if (!TryControl (descriptor, request, argument))
                throw Error (what);
        }

        // For the requests that take a number rather than a pointer.
        public static bool TrySet (int descriptor, nuint request, nint value) => Ioctl (descriptor, request, value) == 0;

        public static IOException Error (string what)
            => new ($"{what} failed: {new Win32Exception (Marshal.GetLastPInvokeError ()).Message}");
    }
}
