using System.Buffers;
using System.Buffers.Binary;

namespace Majorsilence.Wayland
{
    /// <summary>Handles one received event.</summary>
    public delegate void WaylandEventListener (ushort opcode, ReadOnlySpan<byte> body);

    /// <summary>
    /// A client connection: object ids, message framing and dispatch. Not thread safe; one thread owns it.
    /// </summary>
    public sealed class WaylandConnection : IDisposable
    {
        /// <summary>The id of <c>wl_display</c>, which exists on every connection.</summary>
        public const uint DisplayId = 1;

        private const int HeaderSize = 8;

        private readonly UnixSocket _socket;
        private readonly Dictionary<uint, WaylandEventListener?> _objects = new ();
        private readonly Stack<uint> _freeIds = new ();
        private readonly Queue<int> _descriptors = new ();
        private readonly byte[] _input = new byte[ushort.MaxValue + 1];
        private int _inputStart;
        private int _inputEnd;
        private uint _nextId = DisplayId + 1;

        /// <summary>Takes ownership of a connected socket.</summary>
        public WaylandConnection (UnixSocket socket)
        {
            ArgumentNullException.ThrowIfNull (socket);
            _socket = socket;
            _objects[DisplayId] = OnDisplayEvent;
        }

        /// <summary>The reusable builder for outgoing requests.</summary>
        public WaylandMessageWriter Writer { get; } = new ();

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

        /// <summary>Allocates an id for a new object and registers its event handler.</summary>
        public uint CreateObject (WaylandEventListener? handler = null)
        {
            var id = _freeIds.Count > 0 ? _freeIds.Pop () : _nextId++;
            _objects[id] = handler;
            return id;
        }

        /// <summary>
        /// Stops delivering events to a destroyed object. The id is only reused once the compositor
        /// confirms with <c>wl_display.delete_id</c>.
        /// </summary>
        public void RemoveHandler (uint id)
        {
            if (_objects.ContainsKey (id))
                _objects[id] = null;
        }

        /// <summary>Sends the message built in <see cref="Writer"/>.</summary>
        public void Send ()
        {
            var message = Writer.Complete ();
            _socket.Send (message, Writer.Descriptors);
        }

        /// <summary>Dispatches every complete message already read, then waits for and reads more if there were none.</summary>
        /// <param name="timeoutMilliseconds">How long to wait for data, or -1 to wait indefinitely.</param>
        /// <returns>False if nothing arrived before the timeout.</returns>
        public bool Dispatch (int timeoutMilliseconds = -1)
        {
            if (DispatchBuffered ())
                return true;

            if (!_socket.WaitForData (timeoutMilliseconds))
                return false;

            Fill ();
            DispatchBuffered ();
            return true;
        }

        /// <summary>Blocks until the compositor has processed everything sent so far.</summary>
        public void Roundtrip (int timeoutMilliseconds = 5000)
        {
            var done = false;
            var callback = CreateObject ((_, _) => done = true);
            Writer.Begin (DisplayId, 0).UInt (callback);   // wl_display.sync
            Send ();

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
            while (_descriptors.TryDequeue (out var fd))
                _ = LibC.Close (fd);
            _socket.Dispose ();
        }

        private void Fill ()
        {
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

        private bool DispatchBuffered ()
        {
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
                    if (_objects.TryGetValue (id, out var handler))
                        handler?.Invoke ((ushort) word, body.AsSpan (0, length));
                } finally {
                    ArrayPool<byte>.Shared.Return (body);
                }
            }

            return any;
        }

        private void OnDisplayEvent (ushort opcode, ReadOnlySpan<byte> body)
        {
            var reader = new WaylandMessageReader (body);
            switch (opcode) {
                case 0: {   // error
                    var id = reader.UInt ();
                    var code = reader.UInt ();
                    throw new WaylandProtocolException ($"Protocol error on object {id}, code {code}: {reader.String ()}");
                }
                case 1: {   // delete_id
                    var id = reader.UInt ();
                    if (_objects.Remove (id))
                        _freeIds.Push (id);
                    break;
                }
            }
        }
    }
}
