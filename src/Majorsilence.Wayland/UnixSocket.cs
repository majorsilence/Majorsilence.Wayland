using System.Runtime.InteropServices;
using System.Text;

namespace Majorsilence.Wayland
{
    /// <summary>A blocking Unix stream socket that can carry file descriptors alongside its bytes.</summary>
    public sealed unsafe class UnixSocket : IDisposable
    {
        // libwayland sends at most 28 descriptors in one message.
        internal const int MaxDescriptors = 28;

        private const int HeaderSize = 16;
        private const int ControlSize = HeaderSize + MaxDescriptors * sizeof (int);

        private int _fd;

        private UnixSocket (int fd) => _fd = fd;

        internal int Descriptor => _fd;

        /// <summary>Connects to the socket at <paramref name="path"/>.</summary>
        public static UnixSocket Connect (string path)
        {
            // struct sockaddr_un: a 2-byte family followed by 108 bytes of NUL-terminated path.
            Span<byte> address = stackalloc byte[110];
            address.Clear ();
            var length = Encoding.UTF8.GetByteCount (path);
            if (length >= 108)
                throw new ArgumentException ($"Socket path is too long: {path}", nameof (path));

            BitConverter.TryWriteBytes (address, (ushort) LibC.AF_UNIX);
            Encoding.UTF8.GetBytes (path, address.Slice (2));

            var socket = new UnixSocket (LibC.Socket (LibC.AF_UNIX, LibC.SOCK_STREAM | LibC.SOCK_CLOEXEC, 0));
            if (socket._fd < 0)
                throw LibC.Error ("socket");

            fixed (byte* p = address) {
                if (LibC.Connect (socket._fd, p, (uint) address.Length) != 0) {
                    var error = LibC.Error ($"connect to {path}");
                    socket.Dispose ();
                    throw error;
                }
            }

            return socket;
        }

        /// <summary>Wraps an already connected descriptor, such as the one named by <c>WAYLAND_SOCKET</c>.</summary>
        public static UnixSocket FromDescriptor (int fd) => new (fd);

        /// <summary>Creates two connected sockets.</summary>
        public static (UnixSocket First, UnixSocket Second) CreatePair ()
        {
            var fds = stackalloc int[2];
            if (LibC.SocketPair (LibC.AF_UNIX, LibC.SOCK_STREAM | LibC.SOCK_CLOEXEC, 0, fds) != 0)
                throw LibC.Error ("socketpair");

            return (new UnixSocket (fds[0]), new UnixSocket (fds[1]));
        }

        /// <summary>Sends all of <paramref name="data"/>, attaching <paramref name="descriptors"/> to it.</summary>
        /// <remarks>The caller keeps ownership of the descriptors; the peer receives duplicates.</remarks>
        public void Send (ReadOnlySpan<byte> data, ReadOnlySpan<int> descriptors)
        {
            ObjectDisposedException.ThrowIf (_fd < 0, this);
            if (descriptors.Length > MaxDescriptors)
                throw new ArgumentException ("Too many descriptors for one message.", nameof (descriptors));
            if (data.IsEmpty && !descriptors.IsEmpty)
                throw new ArgumentException ("Descriptors need at least one byte of data to travel with.", nameof (data));

            var control = stackalloc byte[ControlSize];
            fixed (byte* bytes = data)
            fixed (int* fds = descriptors) {
                var sent = 0;
                while (sent < data.Length) {
                    var vector = new LibC.IoVec { Base = bytes + sent, Length = (nuint) (data.Length - sent) };
                    var message = new LibC.MsgHdr { Iov = &vector, IovLength = 1 };

                    // The descriptors go with the first chunk only; resending them would duplicate them.
                    if (sent == 0 && !descriptors.IsEmpty) {
                        var payload = descriptors.Length * sizeof (int);
                        var header = (LibC.CMsgHdr*) control;
                        header->Length = (nuint) (HeaderSize + payload);
                        header->Level = LibC.SOL_SOCKET;
                        header->Type = LibC.SCM_RIGHTS;
                        Buffer.MemoryCopy (fds, control + HeaderSize, payload, payload);
                        message.Control = control;
                        message.ControlLength = (nuint) Align (HeaderSize + payload);
                    }

                    var result = LibC.SendMsg (_fd, &message, LibC.MSG_NOSIGNAL);
                    if (result < 0) {
                        if (Marshal.GetLastPInvokeError () == LibC.EINTR)
                            continue;
                        throw LibC.Error ("sendmsg");
                    }

                    sent += (int) result;
                }
            }
        }

        /// <summary>
        /// Reads whatever is available into <paramref name="buffer"/>, appending any received descriptors to
        /// <paramref name="descriptors"/>. The caller owns those descriptors.
        /// </summary>
        /// <returns>The number of bytes read, or 0 when the peer has closed the connection.</returns>
        public int Receive (Span<byte> buffer, Queue<int> descriptors)
        {
            ObjectDisposedException.ThrowIf (_fd < 0, this);

            var control = stackalloc byte[ControlSize];
            fixed (byte* bytes = buffer) {
                while (true) {
                    var vector = new LibC.IoVec { Base = bytes, Length = (nuint) buffer.Length };
                    var message = new LibC.MsgHdr {
                        Iov = &vector, IovLength = 1, Control = control, ControlLength = ControlSize
                    };

                    var result = LibC.RecvMsg (_fd, &message, LibC.MSG_CMSG_CLOEXEC);
                    if (result < 0) {
                        if (Marshal.GetLastPInvokeError () == LibC.EINTR)
                            continue;
                        throw LibC.Error ("recvmsg");
                    }

                    ReadDescriptors (control, (int) message.ControlLength, descriptors);

                    // A truncated control block means descriptors were dropped, so every later fd
                    // argument would be matched to the wrong one.
                    if ((message.Flags & LibC.MSG_CTRUNC) != 0)
                        throw new IOException ("Received more file descriptors than expected.");

                    return (int) result;
                }
            }
        }

        /// <summary>Waits until there is something to read.</summary>
        /// <param name="timeoutMilliseconds">How long to wait, or -1 to wait indefinitely.</param>
        /// <returns>False on timeout.</returns>
        public bool WaitForData (int timeoutMilliseconds)
        {
            ObjectDisposedException.ThrowIf (_fd < 0, this);

            var poll = new LibC.PollFd { Fd = _fd, Events = LibC.POLLIN };
            var started = Environment.TickCount64;
            var remaining = timeoutMilliseconds;
            while (true) {
                var result = LibC.Poll (&poll, 1, remaining);
                if (result >= 0)
                    return result > 0;
                if (Marshal.GetLastPInvokeError () != LibC.EINTR)
                    throw LibC.Error ("poll");
                if (timeoutMilliseconds >= 0)
                    remaining = (int) Math.Max (0, timeoutMilliseconds - (Environment.TickCount64 - started));
            }
        }

        /// <inheritdoc/>
        public void Dispose ()
        {
            var fd = Interlocked.Exchange (ref _fd, -1);
            if (fd >= 0)
                _ = LibC.Close (fd);
        }

        private static int Align (int length) => (length + 7) & ~7;

        private static void ReadDescriptors (byte* control, int length, Queue<int> descriptors)
        {
            var offset = 0;
            while (offset + HeaderSize <= length) {
                var header = (LibC.CMsgHdr*) (control + offset);
                var size = (int) header->Length;
                if (size < HeaderSize || offset + size > length)
                    break;

                if (header->Level == LibC.SOL_SOCKET && header->Type == LibC.SCM_RIGHTS) {
                    var fds = (int*) (control + offset + HeaderSize);
                    for (var i = 0; i < (size - HeaderSize) / sizeof (int); i++)
                        descriptors.Enqueue (fds[i]);
                }

                offset += Align (size);
            }
        }
    }
}
