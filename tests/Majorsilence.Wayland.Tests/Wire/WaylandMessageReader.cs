using System.Buffers.Binary;
using System.Text;

namespace Majorsilence.Wayland.Tests.Wire
{
    /// <summary>Reads the arguments of one received message, in order.</summary>
    internal ref struct WaylandMessageReader
    {
        private ReadOnlySpan<byte> _remaining;

        /// <summary>Reads from a message body (the bytes after the 8-byte header).</summary>
        public WaylandMessageReader (ReadOnlySpan<byte> body) => _remaining = body;

        /// <summary>Reads an <c>int</c> argument.</summary>
        public int Int () => BinaryPrimitives.ReadInt32LittleEndian (Take (4));

        /// <summary>Reads a <c>uint</c>, <c>object</c> or <c>new_id</c> argument.</summary>
        public uint UInt () => BinaryPrimitives.ReadUInt32LittleEndian (Take (4));

        /// <summary>Reads a <c>fixed</c> argument: a signed 24.8 number.</summary>
        public double Fixed () => Int () / 256.0;

        /// <summary>Reads a <c>string</c> argument; null when the peer sent a null string.</summary>
        public string? String ()
        {
            var length = ReadLength ();
            if (length == 0)
                return null;

            var bytes = Take (WaylandMessageWriter.Pad (length));
            if (bytes[length - 1] != 0)
                throw new WaylandProtocolException ("String argument is not NUL terminated.");

            return Encoding.UTF8.GetString (bytes.Slice (0, length - 1));
        }

        /// <summary>Reads an <c>array</c> argument. The span is only valid while the message is.</summary>
        public ReadOnlySpan<byte> Array ()
        {
            var length = ReadLength ();
            return Take (WaylandMessageWriter.Pad (length)).Slice (0, length);
        }

        // Rejects lengths that cannot fit before padding arithmetic can overflow on them.
        private int ReadLength ()
        {
            var length = UInt ();
            if (length > (uint) _remaining.Length)
                throw new WaylandProtocolException ("Argument is longer than its message.");

            return (int) length;
        }

        private ReadOnlySpan<byte> Take (int count)
        {
            if (count > _remaining.Length)
                throw new WaylandProtocolException ("Message is shorter than its arguments.");

            var result = _remaining.Slice (0, count);
            _remaining = _remaining.Slice (count);
            return result;
        }
    }
}
