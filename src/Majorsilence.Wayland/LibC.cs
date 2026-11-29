using System.Runtime.InteropServices;

namespace Majorsilence.Wayland
{
    // The system calls .NET does not expose: shared memory, mapping and waiting on descriptors.
    // Constants and struct layouts are those of 64-bit Linux (x86_64 and aarch64 agree on all of them).
    internal static unsafe partial class LibC
    {
        private const string Library = "libc";

        public const short POLLIN = 0x1;
        public const short POLLOUT = 0x4;
        public const int EINTR = 4;
        public const int EAGAIN = 11;
        public const int EPIPE = 32;
        public const int EPROTO = 71;
        public const uint MFD_CLOEXEC = 0x1;
        public const int PROT_READ = 0x1;
        public const int PROT_WRITE = 0x2;
        public const int MAP_SHARED = 0x1;
        public const int MAP_PRIVATE = 0x2;
        public const int EFD_CLOEXEC = 0x80000;
        public const int EFD_NONBLOCK = 0x800;
        public const int O_CLOEXEC = 0x80000;

        [StructLayout (LayoutKind.Sequential)]
        public struct PollFd
        {
            public int Fd;
            public short Events;
            public short ReturnedEvents;
        }

        [LibraryImport (Library, EntryPoint = "poll", SetLastError = true)]
        public static partial int Poll (PollFd* fds, nuint count, int timeoutMilliseconds);

        [LibraryImport (Library, EntryPoint = "close", SetLastError = true)]
        public static partial int Close (int fd);

        [LibraryImport (Library, EntryPoint = "memfd_create", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        public static partial int MemfdCreate (string name, uint flags);

        [LibraryImport (Library, EntryPoint = "ftruncate", SetLastError = true)]
        public static partial int Ftruncate (int fd, long length);

        [LibraryImport (Library, EntryPoint = "mmap", SetLastError = true)]
        public static partial nint Mmap (nint address, nuint length, int protection, int flags, int fd, long offset);

        [LibraryImport (Library, EntryPoint = "munmap", SetLastError = true)]
        public static partial int Munmap (nint address, nuint length);

        [LibraryImport (Library, EntryPoint = "eventfd", SetLastError = true)]
        public static partial int EventFd (uint initialValue, int flags);

        [LibraryImport (Library, EntryPoint = "read", SetLastError = true)]
        public static partial nint Read (int fd, void* buffer, nuint count);

        [LibraryImport (Library, EntryPoint = "write", SetLastError = true)]
        public static partial nint Write (int fd, void* buffer, nuint count);

        [LibraryImport (Library, EntryPoint = "pipe2", SetLastError = true)]
        public static partial int Pipe (int* descriptors, int flags);

        public static IOException Error (string operation) => Error (operation, Marshal.GetLastPInvokeError ());

        public static IOException Error (string operation, int error)
            => new ($"{operation} failed: {Marshal.GetPInvokeErrorMessage (error)} (errno {error}).");

        // Waits for one descriptor, riding out interrupting signals.
        public static bool Wait (int fd, short events, int timeoutMilliseconds)
        {
            var poll = new PollFd { Fd = fd, Events = events };
            var started = Environment.TickCount64;
            var remaining = timeoutMilliseconds;
            while (true) {
                var result = Poll (&poll, 1, remaining);
                if (result >= 0)
                    return result > 0;
                if (Marshal.GetLastPInvokeError () != EINTR)
                    throw Error ("poll");
                if (timeoutMilliseconds >= 0)
                    remaining = (int) Math.Max (0, timeoutMilliseconds - (Environment.TickCount64 - started));
            }
        }
    }
}
