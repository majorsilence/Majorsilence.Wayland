using System.Runtime.InteropServices;
using Majorsilence.Wayland;

namespace Majorsilence.Wayland.Server
{
    /// <summary>The arguments of one request, by position. Valid only while it is being handled.</summary>
    public readonly unsafe ref struct WaylandArguments
    {
        private readonly LibWayland.Argument* _arguments;
        private readonly WaylandServer _server;

        internal WaylandArguments (WaylandServer server, LibWayland.Argument* arguments)
        {
            _server = server;
            _arguments = arguments;
        }

        /// <summary>An <c>int</c>.</summary>
        public int Int (int index) => _arguments[index].Int;

        /// <summary>A <c>uint</c>, or the id of an object the request creates.</summary>
        public uint UInt (int index) => _arguments[index].UInt;

        /// <summary>A <c>fixed</c>.</summary>
        public double Fixed (int index) => _arguments[index].Int / 256.0;

        /// <summary>An <c>fd</c>. Whoever takes it must close it.</summary>
        public int Descriptor (int index) => _arguments[index].Int;

        /// <summary>A <c>string</c>; null when the client sent a null string.</summary>
        public string? String (int index) => Marshal.PtrToStringUTF8 (_arguments[index].Pointer);

        /// <summary>An <c>array</c>, without copying.</summary>
        public ReadOnlySpan<byte> Array (int index)
        {
            var array = (LibWayland.Array*) _arguments[index].Pointer;
            return array is null ? default : new ReadOnlySpan<byte> (array->Data, checked ((int) array->Size));
        }

        /// <summary>
        /// An <c>object</c>; null if absent. libwayland has checked that it exists and is of the right
        /// interface, so a client naming anything else has already been sent an error.
        /// </summary>
        public T? Object<T> (int index) where T : WaylandResource => _server.FindArgument<T> (_arguments[index].Pointer);
    }
}
