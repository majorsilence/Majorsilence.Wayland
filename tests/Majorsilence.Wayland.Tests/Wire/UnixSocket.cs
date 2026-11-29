using System.Runtime.InteropServices;

namespace Majorsilence.Wayland.Tests.Wire
{
    /// <summary>A blocking Unix stream socket that can carry file descriptors alongside its bytes.</summary>
    internal sealed unsafe class UnixSocket : IDisposable
    {
        // libwayland sends at most 28 descriptors in one message.
        internal const int MaxDescriptors = 28;

        private const int HeaderSize = 16;
        private const int ControlSize = HeaderSize + MaxDescriptors * sizeof (int);

        private int _fd;

        private UnixSocket (int fd) => _fd = fd;

        internal int Descriptor => _fd;

        /// <summary>Wraps an already connected descriptor.</summary>
        public static UnixSocket FromDescriptor (int fd) => new (fd);

        /// <summary>Gives up ownership of the descriptor, to hand it to libwayland.</summary>
        public int Detach () => Interlocked.Exchange (ref _fd, -1);

        /// <summary>Creates two connected sockets.</summary>
        public static (UnixSocket First, UnixSocket Second) CreatePair ()
        {
            var fds = stackalloc int[2];
            if (Native.SocketPair (Native.AF_UNIX, Native.SOCK_STREAM | Native.SOCK_CLOEXEC, 0, fds) != 0)
                throw Native.Error ("socketpair");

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
                    var vector = new Native.IoVec { Base = bytes + sent, Length = (nuint) (data.Length - sent) };
                    var message = new Native.MsgHdr { Iov = &vector, IovLength = 1 };

                    // The descriptors go with the first chunk only; resending them would duplicate them.
                    if (sent == 0 && !descriptors.IsEmpty) {
                        var payload = descriptors.Length * sizeof (int);
                        var header = (Native.CMsgHdr*) control;
                        header->Length = (nuint) (HeaderSize + payload);
                        header->Level = Native.SOL_SOCKET;
                        header->Type = Native.SCM_RIGHTS;
                        Buffer.MemoryCopy (fds, control + HeaderSize, payload, payload);
                        message.Control = control;
                        message.ControlLength = (nuint) Align (HeaderSize + payload);
                    }

                    var result = Native.SendMsg (_fd, &message, Native.MSG_NOSIGNAL);
                    if (result < 0) {
                        if (Marshal.GetLastPInvokeError () == Native.EINTR)
                            continue;
                        throw Native.Error ("sendmsg");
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
                    var vector = new Native.IoVec { Base = bytes, Length = (nuint) buffer.Length };
                    var message = new Native.MsgHdr {
                        Iov = &vector, IovLength = 1, Control = control, ControlLength = ControlSize
                    };

                    var result = Native.RecvMsg (_fd, &message, Native.MSG_CMSG_CLOEXEC);
                    if (result < 0) {
                        if (Marshal.GetLastPInvokeError () == Native.EINTR)
                            continue;
                        throw Native.Error ("recvmsg");
                    }

                    ReadDescriptors (control, (int) message.ControlLength, descriptors);

                    // A truncated control block means descriptors were dropped, so every later fd
                    // argument would be matched to the wrong one.
                    if ((message.Flags & Native.MSG_CTRUNC) != 0)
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

            var poll = new Native.PollFd { Fd = _fd, Events = Native.POLLIN };
            var started = Environment.TickCount64;
            var remaining = timeoutMilliseconds;
            while (true) {
                var result = Native.Poll (&poll, 1, remaining);
                if (result >= 0)
                    return result > 0;
                if (Marshal.GetLastPInvokeError () != Native.EINTR)
                    throw Native.Error ("poll");
                if (timeoutMilliseconds >= 0)
                    remaining = (int) Math.Max (0, timeoutMilliseconds - (Environment.TickCount64 - started));
            }
        }

        /// <inheritdoc/>
        public void Dispose ()
        {
            var fd = Interlocked.Exchange (ref _fd, -1);
            if (fd >= 0)
                _ = Native.Close (fd);
        }

        private static int Align (int length) => (length + 7) & ~7;

        private static void ReadDescriptors (byte* control, int length, Queue<int> descriptors)
        {
            var offset = 0;
            while (offset + HeaderSize <= length) {
                var header = (Native.CMsgHdr*) (control + offset);
                var size = (int) header->Length;
                if (size < HeaderSize || offset + size > length)
                    break;

                if (header->Level == Native.SOL_SOCKET && header->Type == Native.SCM_RIGHTS) {
                    var fds = (int*) (control + offset + HeaderSize);
                    for (var i = 0; i < (size - HeaderSize) / sizeof (int); i++)
                        descriptors.Enqueue (fds[i]);
                }

                offset += Align (size);
            }
        }
    }
}
