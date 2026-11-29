using System.Buffers;
using System.Buffers.Binary;
using Majorsilence.Wayland.Protocols;

namespace Majorsilence.Wayland
{
    /// <summary>
    /// A client connection: object ids, message framing, buffering and dispatch. Not thread safe; one
    /// thread owns it.
    /// </summary>
    /// <remarks>
    /// Requests are buffered and sent by <see cref="Flush"/>, which <see cref="Dispatch"/> and
    /// <see cref="Roundtrip"/> call. Setting the <c>WAYLAND_DEBUG</c> environment variable logs every
    /// request and event to standard error.
    /// </remarks>
    public sealed class WaylandConnection : IDisposable
    {
        private const int HeaderSize = 8;
        private const uint DisplayId = 1;

        // Ids from here up are allocated by the compositor.
        private const uint FirstServerId = 0xff000000;

        private readonly UnixSocket _socket;
        private readonly Dictionary<uint, WaylandProxy> _objects = new ();
        private readonly Stack<uint> _freeIds = new ();
        private readonly Queue<int> _descriptors = new ();
        private readonly byte[] _input = new byte[ushort.MaxValue + 1];
        private readonly byte[] _output = new byte[16 * 1024];
        private int _inputStart;
        private int _inputEnd;
        private int _outputLength;
        private uint _nextId = DisplayId + 1;
        private bool _disposed;

        /// <summary>Takes ownership of a connected socket.</summary>
        public WaylandConnection (UnixSocket socket)
        {
            ArgumentNullException.ThrowIfNull (socket);
            _socket = socket;
            Tracing = !string.IsNullOrEmpty (Environment.GetEnvironmentVariable ("WAYLAND_DEBUG"));

            Display = WlDisplay.Create (this, DisplayId, 1);
            Display.Error += (target, code, message) => throw new WaylandProtocolException (
                $"Protocol error on {target?.ToString () ?? "an unknown object"}, code {code}: {message}");
            Display.DeleteId += ReleaseId;
        }

        /// <summary>The <c>wl_display</c> object, the root of every other object.</summary>
        public WlDisplay Display { get; }

        /// <summary>The socket descriptor, for an event loop to <c>poll</c> alongside its other sources.</summary>
        public int FileDescriptor => _socket.Descriptor;

        internal WaylandMessageWriter Writer { get; } = new ();

        internal bool Tracing { get; }

        /// <summary>Connects to the compositor named by the environment, as libwayland does.</summary>
        public static WaylandConnection Connect ()
        {
            var inherited = Environment.GetEnvironmentVariable ("WAYLAND_SOCKET");
            if (int.TryParse (inherited, out var fd)) {
                // Child processes must not try to reuse it.
                Environment.SetEnvironmentVariable ("WAYLAND_SOCKET", null);
                return new WaylandConnection (UnixSocket.FromDescriptor (fd));
            }

            var display = Environment.GetEnvironmentVariable ("WAYLAND_DISPLAY");
            if (string.IsNullOrEmpty (display))
                display = "wayland-0";

            if (!Path.IsPathRooted (display)) {
                var runtime = Environment.GetEnvironmentVariable ("XDG_RUNTIME_DIR");
                if (string.IsNullOrEmpty (runtime))
                    throw new InvalidOperationException ("XDG_RUNTIME_DIR is not set; is this a Wayland session?");
                display = Path.Combine (runtime, display);
            }

            return new WaylandConnection (UnixSocket.Connect (display));
        }

        /// <summary>Sends every buffered request.</summary>
        public void Flush ()
        {
            ObjectDisposedException.ThrowIf (_disposed, this);
            if (_outputLength > 0)
                Write (_output.AsSpan (0, _outputLength), []);
            _outputLength = 0;
        }

        /// <summary>Dispatches events already received, without touching the socket.</summary>
        /// <returns>True if at least one was dispatched.</returns>
        public bool DispatchPending ()
        {
            ObjectDisposedException.ThrowIf (_disposed, this);

            var any = false;
            while (_inputEnd - _inputStart >= HeaderSize) {
                var header = _input.AsSpan (_inputStart);
                var id = BinaryPrimitives.ReadUInt32LittleEndian (header);
                var word = BinaryPrimitives.ReadUInt32LittleEndian (header.Slice (4));
                var size = (int) (word >> 16);
                if (size < HeaderSize || size % 4 != 0)
                    throw new WaylandProtocolException ($"Invalid message size {size}.");
                if (_inputEnd - _inputStart < size)
                    break;

                // Copied out before dispatching: a handler may run a nested loop (a modal dialog),
                // which reads into the input buffer while this message is still in use.
                var length = size - HeaderSize;
                var body = ArrayPool<byte>.Shared.Rent (Math.Max (1, length));
                _input.AsSpan (_inputStart + HeaderSize, length).CopyTo (body);
                _inputStart += size;
                any = true;

                try {
                    if (_objects.TryGetValue (id, out var target)) {
                        var reader = new WaylandMessageReader (body.AsSpan (0, length));
                        target.Dispatch ((ushort) word, ref reader);
                    }
                } finally {
                    ArrayPool<byte>.Shared.Return (body);
                }
            }

            return any;
        }

        /// <summary>
        /// Reads from the socket once, blocking if there is nothing there. Follow with
        /// <see cref="DispatchPending"/>.
        /// </summary>
        public void ReadEvents ()
        {
            ObjectDisposedException.ThrowIf (_disposed, this);

            if (_inputStart > 0) {
                _input.AsSpan (_inputStart, _inputEnd - _inputStart).CopyTo (_input);
                _inputEnd -= _inputStart;
                _inputStart = 0;
            }

            var read = _socket.Receive (_input.AsSpan (_inputEnd), _descriptors);
            if (read == 0)
                throw new IOException ("The compositor closed the connection.");

            _inputEnd += read;
        }

        /// <summary>Sends buffered requests, then dispatches events, waiting for some if none are queued.</summary>
        /// <param name="timeoutMilliseconds">How long to wait for data, or -1 to wait indefinitely.</param>
        /// <returns>False if nothing arrived before the timeout.</returns>
        public bool Dispatch (int timeoutMilliseconds = -1)
        {
            if (!DispatchPending ()) {
                Flush ();
                if (!_socket.WaitForData (timeoutMilliseconds))
                    return false;

                ReadEvents ();
                DispatchPending ();
            }

            // Whatever the handlers asked for, such as a pong, should not wait for the next call.
            Flush ();
            return true;
        }

        /// <summary>Blocks until the compositor has processed everything requested so far.</summary>
        public void Roundtrip (int timeoutMilliseconds = 5000)
        {
            var done = false;
            Display.Sync ().Done += _ => done = true;

            var deadline = Environment.TickCount64 + timeoutMilliseconds;
            while (!done) {
                var remaining = deadline - Environment.TickCount64;
                if (remaining <= 0 || !Dispatch ((int) remaining) && !done)
                    throw new TimeoutException ("The compositor did not answer in time.");
            }
        }

        /// <inheritdoc/>
        public void Dispose ()
        {
            if (_disposed)
                return;

            _disposed = true;
            while (_descriptors.TryDequeue (out var fd))
                CloseDescriptor (fd);
            _socket.Dispose ();
        }

        internal uint NextId () => _freeIds.TryPeek (out var free) ? free : _nextId;

        internal void Register (WaylandProxy proxy)
        {
            var id = proxy.Id;
            if (id < FirstServerId && id != DisplayId) {
                if (_freeIds.TryPeek (out var free) && free == id)
                    _freeIds.Pop ();
                else if (id == _nextId)
                    _nextId++;
                else
                    throw new InvalidOperationException ($"Object id {id} was not the next one to allocate.");
            }

            // A destroyed object stays registered until its id is reused, so that events still in flight
            // for it are decoded and their descriptors consumed.
            _objects[id] = proxy;
        }

        internal WaylandProxy? Find (uint id)
            => _objects.TryGetValue (id, out var proxy) && !proxy.IsDestroyed ? proxy : null;

        internal int TakeDescriptor ()
            => _descriptors.TryDequeue (out var fd)
                ? fd
                : throw new WaylandProtocolException ("An event is missing its file descriptor.");

        internal static void CloseDescriptor (int fd) => _ = LibC.Close (fd);

        internal void Send ()
        {
            ObjectDisposedException.ThrowIf (_disposed, this);
            var message = Writer.Complete ();

            // Descriptors are sent immediately rather than buffered, so the caller may close theirs as soon
            // as the request returns.
            if (!Writer.Descriptors.IsEmpty) {
                Flush ();
                Write (message, Writer.Descriptors);
                return;
            }

            if (_outputLength + message.Length > _output.Length)
                Flush ();
            message.CopyTo (_output.AsSpan (_outputLength));
            _outputLength += message.Length;
        }

        internal void Trace (string line) => Console.Error.WriteLine ($"[{GetHashCode () & 0xffff:x4}] {line}");

        private void ReleaseId (uint id)
        {
            if (id != DisplayId && _objects.Remove (id))
                _freeIds.Push (id);
        }

        private void Write (ReadOnlySpan<byte> data, ReadOnlySpan<int> descriptors)
        {
            try {
                _socket.Send (data, descriptors);
            } catch (IOException) {
                // A compositor that rejects something sends an error event and hangs up. That event says
                // far more than "broken pipe", so surface it if it is there.
                _outputLength = 0;
                while (_socket.WaitForData (0)) {
                    ReadEvents ();
                    DispatchPending ();
                }

                throw;
            }
        }
    }
}
