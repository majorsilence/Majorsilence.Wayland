using System.Text;
using Majorsilence.Wayland;

namespace Majorsilence.Wayland.Server
{
    /// <summary>The arguments of one event being sent, in order. One instance per server, reused.</summary>
    public sealed unsafe class WaylandPost
    {
        private const int MaxArguments = 20;
        // A size safely within libwayland's 4096-byte message limit.
        private const int MaxData = 4000;

        private readonly LibWayland.Argument[] _arguments = new LibWayland.Argument[MaxArguments];
        private readonly LibWayland.Array[] _arrays = new LibWayland.Array[MaxArguments];
        private readonly byte[] _data = new byte[MaxData];
        private readonly (Kind Kind, int Offset, int Length)[] _pointers = new (Kind, int, int)[MaxArguments];
        private int _count;
        private int _used;

        private enum Kind { Value, String, Array }

        internal WaylandResource Target { get; private set; } = null!;

        internal uint Opcode { get; private set; }

        internal void Begin (WaylandResource target, uint opcode)
        {
            Target = target;
            Opcode = opcode;
            _count = 0;
            _used = 0;
        }

        /// <summary>An <c>int</c>.</summary>
        public WaylandPost Int (int value)
        {
            Add (new LibWayland.Argument { Int = value });
            return this;
        }

        /// <summary>A <c>uint</c>.</summary>
        public WaylandPost UInt (uint value)
        {
            Add (new LibWayland.Argument { UInt = value });
            return this;
        }

        /// <summary>A <c>fixed</c>.</summary>
        public WaylandPost Fixed (double value) => Int (checked ((int) Math.Round (value * 256)));

        /// <summary>An <c>fd</c>. libwayland duplicates it, so the caller may close theirs at once.</summary>
        public WaylandPost Descriptor (int fd) => Int (fd);

        /// <summary>A non-null <c>string</c>.</summary>
        public WaylandPost String (string value)
        {
            ArgumentNullException.ThrowIfNull (value);
            if (value.Contains ('\0', StringComparison.Ordinal))
                throw new ArgumentException ("Protocol strings cannot contain NUL.", nameof (value));

            var length = Encoding.UTF8.GetByteCount (value);
            var offset = Reserve (length + 1);
            Encoding.UTF8.GetBytes (value, _data.AsSpan (offset));
            _data[offset + length] = 0;
            Add (default, Kind.String, offset, length);
            return this;
        }

        /// <summary>A null <c>string</c>.</summary>
        public WaylandPost NullString () => UInt (0);

        /// <summary>An <c>array</c>.</summary>
        public WaylandPost Array (ReadOnlySpan<byte> value)
        {
            var offset = Reserve (value.Length);
            value.CopyTo (_data.AsSpan (offset));
            Add (default, Kind.Array, offset, value.Length);
            return this;
        }

        /// <summary>An object of the same client, or one this event creates; null where allowed.</summary>
        public WaylandPost Object (WaylandResource? value)
        {
            nint handle = 0;
            if (value is not null) {
                // libwayland aborts the process on either mistake, so they are caught here.
                if (value.Client != Target.Client)
                    throw new ArgumentException ($"{value} belongs to another client.");
                ObjectDisposedException.ThrowIf (value.IsDestroyed, value);
                handle = value.Handle;
            }

            Add (new LibWayland.Argument { Pointer = handle });
            return this;
        }

        internal void Send ()
        {
            fixed (byte* data = _data)
            fixed (LibWayland.Array* arrays = _arrays)
            fixed (LibWayland.Argument* arguments = _arguments) {
                for (var i = 0; i < _count; i++) {
                    var (kind, offset, length) = _pointers[i];
                    if (kind == Kind.String) {
                        arguments[i].Pointer = (nint) (data + offset);
                    } else if (kind == Kind.Array) {
                        arrays[i] = new LibWayland.Array { Size = (nuint) length, Allocated = (nuint) length, Data = data + offset };
                        arguments[i].Pointer = (nint) (arrays + i);
                    }
                }

                LibWaylandServer.wl_resource_post_event_array (Target.Handle, Opcode, arguments);
            }
        }

        private int Reserve (int length)
        {
            if (length > MaxData - _used)
                throw new InvalidOperationException ("Wayland message exceeds the maximum size.");

            var offset = _used;
            _used += length;
            return offset;
        }

        private void Add (LibWayland.Argument argument, Kind kind = Kind.Value, int offset = 0, int length = 0)
        {
            _arguments[_count] = argument;
            _pointers[_count] = (kind, offset, length);
            _count++;
        }
    }
}
