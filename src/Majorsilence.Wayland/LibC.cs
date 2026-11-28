using System.Runtime.InteropServices;

namespace Majorsilence.Wayland
{
    // The system calls .NET does not expose: descriptor passing over a Unix socket and shared memory.
    // Constants and struct layouts are those of 64-bit Linux (x86_64 and aarch64 agree on all of them).
    internal static unsafe partial class LibC
    {
        private const string Library = "libc";

        public const int AF_UNIX = 1;
        public const int SOCK_STREAM = 1;
        public const int SOCK_CLOEXEC = 0x80000;
        public const int SOL_SOCKET = 1;
        public const int SCM_RIGHTS = 1;
        public const int MSG_CTRUNC = 0x8;
        public const int MSG_NOSIGNAL = 0x4000;
        public const int MSG_CMSG_CLOEXEC = 0x40000000;
        public const short POLLIN = 0x1;
        public const int EINTR = 4;
        public const uint MFD_CLOEXEC = 0x1;
        public const int PROT_READ = 0x1;
        public const int PROT_WRITE = 0x2;
        public const int MAP_SHARED = 0x1;

        [StructLayout (LayoutKind.Sequential)]
        public struct IoVec
        {
            public void* Base;
            public nuint Length;
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct MsgHdr
        {
            public void* Name;
            public uint NameLength;
            public IoVec* Iov;
            public nuint IovLength;
            public void* Control;
            public nuint ControlLength;
            public int Flags;
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct CMsgHdr
        {
            public nuint Length;
            public int Level;
            public int Type;
        }

        [StructLayout (LayoutKind.Sequential)]
        public struct PollFd
        {
            public int Fd;
            public short Events;
            public short ReturnedEvents;
        }

        [LibraryImport (Library, EntryPoint = "socket", SetLastError = true)]
        public static partial int Socket (int domain, int type, int protocol);

        [LibraryImport (Library, EntryPoint = "socketpair", SetLastError = true)]
        public static partial int SocketPair (int domain, int type, int protocol, int* fds);

        [LibraryImport (Library, EntryPoint = "connect", SetLastError = true)]
        public static partial int Connect (int fd, byte* address, uint addressLength);

        [LibraryImport (Library, EntryPoint = "sendmsg", SetLastError = true)]
        public static partial nint SendMsg (int fd, MsgHdr* message, int flags);

        [LibraryImport (Library, EntryPoint = "recvmsg", SetLastError = true)]
        public static partial nint RecvMsg (int fd, MsgHdr* message, int flags);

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

        public static IOException Error (string operation)
        {
            var error = Marshal.GetLastPInvokeError ();
            return new IOException ($"{operation} failed: {Marshal.GetPInvokeErrorMessage (error)} (errno {error}).");
        }
    }
}
