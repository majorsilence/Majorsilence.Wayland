using System.Buffers.Binary;
using System.Text;

namespace Majorsilence.Wayland.Tests.Wire
{
    /// <summary>
    /// Builds one message: an 8-byte header (object id, then size and opcode) followed by 32-bit aligned
    /// arguments. Reused between messages so that sending does not allocate.
    /// </summary>
    /// <remarks>Only little-endian hosts are supported, so host byte order is written as little-endian.</remarks>
    internal sealed class WaylandMessageWriter
    {
        // The size field is 16 bits, and libwayland refuses anything over 4096 by default.
        private const int MaxMessageSize = 4096;

        private readonly byte[] _buffer = new byte[MaxMessageSize];
        private readonly int[] _descriptors = new int[UnixSocket.MaxDescriptors];
        private int _length;
        private int _descriptorCount;
        private ushort _opcode;

        /// <summary>Starts a new message, discarding the previous one.</summary>
        public WaylandMessageWriter Begin (uint objectId, ushort opcode)
        {
            BinaryPrimitives.WriteUInt32LittleEndian (_buffer, objectId);
            _opcode = opcode;
            _length = 8;
            _descriptorCount = 0;
            return this;
        }

        /// <summary>Writes an <c>int</c> argument.</summary>
        public WaylandMessageWriter Int (int value)
        {
            BinaryPrimitives.WriteInt32LittleEndian (Reserve (4), value);
            return this;
        }

        /// <summary>Writes a <c>uint</c>, <c>object</c> or typed <c>new_id</c> argument.</summary>
        public WaylandMessageWriter UInt (uint value)
        {
            BinaryPrimitives.WriteUInt32LittleEndian (Reserve (4), value);
            return this;
        }

        /// <summary>Writes a non-null <c>string</c>: length including the NUL, UTF-8 bytes, padding.</summary>
        public WaylandMessageWriter String (string value)
        {
            ArgumentNullException.ThrowIfNull (value);
            var length = Encoding.UTF8.GetByteCount (value) + 1;
            UInt ((uint) length);
            var target = Reserve (Pad (length));
            target.Clear ();
            Encoding.UTF8.GetBytes (value, target);
            return this;
        }

        /// <summary>Writes a null <c>string</c>, for arguments that allow one.</summary>
        public WaylandMessageWriter NullString () => UInt (0);

        /// <summary>Writes a <c>fixed</c> argument: a signed 24.8 number.</summary>
        public WaylandMessageWriter Fixed (double value) => Int (checked ((int) Math.Round (value * 256)));

        /// <summary>Writes an <c>array</c> argument: length, bytes, padding.</summary>
        public WaylandMessageWriter Array (ReadOnlySpan<byte> value)
        {
            UInt ((uint) value.Length);
            var target = Reserve (Pad (value.Length));
            target.Clear ();
            value.CopyTo (target);
            return this;
        }

        /// <summary>Attaches an <c>fd</c> argument. It takes no space in the message body.</summary>
        public WaylandMessageWriter Descriptor (int fd)
        {
            _descriptors[_descriptorCount++] = fd;
            return this;
        }

        /// <summary>Finishes the header and returns the message bytes, valid until the next <see cref="Begin"/>.</summary>
        public ReadOnlySpan<byte> Complete ()
        {
            BinaryPrimitives.WriteUInt32LittleEndian (_buffer.AsSpan (4), ((uint) _length << 16) | _opcode);
            return _buffer.AsSpan (0, _length);
        }

        /// <summary>The descriptors attached to the current message.</summary>
        public ReadOnlySpan<int> Descriptors => _descriptors.AsSpan (0, _descriptorCount);

        internal ushort Opcode => _opcode;

        internal static int Pad (int length) => (length + 3) & ~3;

        private Span<byte> Reserve (int count)
        {
            if (count < 0 || _length + count > MaxMessageSize)
                throw new InvalidOperationException ("Wayland message exceeds the maximum size.");

            var span = _buffer.AsSpan (_length, count);
            _length += count;
            return span;
        }
    }
}
