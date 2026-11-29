using System.Runtime.InteropServices;

namespace Majorsilence.Wayland
{
    /// <summary>The arguments of one received event, by position. Valid only during dispatch.</summary>
    public readonly unsafe ref struct WaylandEvent
    {
        private readonly LibWayland.Argument* _arguments;
        private readonly WaylandConnection _connection;

        internal WaylandEvent (WaylandConnection connection, LibWayland.Argument* arguments)
        {
            _connection = connection;
            _arguments = arguments;
        }

        /// <summary>An <c>int</c>.</summary>
        public int Int (int index) => _arguments[index].Int;

        /// <summary>A <c>uint</c>.</summary>
        public uint UInt (int index) => _arguments[index].UInt;

        /// <summary>A <c>fixed</c>.</summary>
        public double Fixed (int index) => _arguments[index].Int / 256.0;

        /// <summary>An <c>fd</c>. Whoever takes it must close it.</summary>
        public int Descriptor (int index) => _arguments[index].Int;

        /// <summary>A <c>string</c>; null when the compositor sent a null string.</summary>
        public string? String (int index) => Marshal.PtrToStringUTF8 (_arguments[index].Pointer);

        /// <summary>An <c>array</c>, without copying.</summary>
        public ReadOnlySpan<byte> Array (int index)
        {
            var array = (LibWayland.Array*) _arguments[index].Pointer;
            return array is null ? default : new ReadOnlySpan<byte> (array->Data, checked ((int) array->Size));
        }

        /// <summary>An <c>object</c>; null if absent or already destroyed.</summary>
        public T? Object<T> (int index) where T : WaylandProxy => _connection.Find (_arguments[index].Pointer) as T;

        /// <summary>The <c>wl_proxy</c> of an object this event creates.</summary>
        public nint NewObject (int index) => _arguments[index].Pointer;
    }
}
