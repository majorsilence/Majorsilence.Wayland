using System.Runtime.InteropServices;

namespace Majorsilence.Wayland.Tests.Wire
{
    // What the fake compositor needs to speak the wire protocol itself: descriptor passing over a socket.
    // Constants and struct layouts are those of 64-bit Linux.
    internal static unsafe partial class Native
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

        [LibraryImport (Library, EntryPoint = "socketpair", SetLastError = true)]
        public static partial int SocketPair (int domain, int type, int protocol, int* fds);

        [LibraryImport (Library, EntryPoint = "sendmsg", SetLastError = true)]
        public static partial nint SendMsg (int fd, MsgHdr* message, int flags);

        [LibraryImport (Library, EntryPoint = "recvmsg", SetLastError = true)]
        public static partial nint RecvMsg (int fd, MsgHdr* message, int flags);

        [LibraryImport (Library, EntryPoint = "poll", SetLastError = true)]
        public static partial int Poll (PollFd* fds, nuint count, int timeoutMilliseconds);

        [LibraryImport (Library, EntryPoint = "close", SetLastError = true)]
        public static partial int Close (int fd);

        [LibraryImport (Library, EntryPoint = "pipe2", SetLastError = true)]
        public static partial int Pipe (int* descriptors, int flags);

        [LibraryImport (Library, EntryPoint = "read", SetLastError = true)]
        public static partial nint Read (int fd, void* buffer, nuint count);

        [LibraryImport (Library, EntryPoint = "write", SetLastError = true)]
        public static partial nint Write (int fd, void* buffer, nuint count);

        public static IOException Error (string operation)
            => new ($"{operation} failed: {Marshal.GetPInvokeErrorMessage (Marshal.GetLastPInvokeError ())}");
    }
}
