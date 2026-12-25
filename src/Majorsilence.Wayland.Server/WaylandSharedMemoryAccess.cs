namespace Majorsilence.Wayland.Server
{
    /// <summary>
    /// The pixels of a client's <c>wl_shm</c> buffer. Dispose it as soon as they have been used, and before
    /// releasing the buffer.
    /// </summary>
    /// <remarks>
    /// The client can change the pixels at any time. It can also shrink the file behind them: libwayland then
    /// substitutes zeros, and disconnects the client when the access ends.
    /// </remarks>
    public readonly ref struct WaylandSharedMemoryAccess
    {
        private readonly nint _buffer;

        internal unsafe WaylandSharedMemoryAccess (nint buffer, int width, int height, int stride, Protocols.WlShmFormat format)
        {
            _buffer = buffer;
            (Width, Height, Stride, Format) = (width, height, stride, format);
            LibWaylandServer.wl_shm_buffer_begin_access (buffer);
            Pixels = new ReadOnlySpan<byte> ((void*) LibWaylandServer.wl_shm_buffer_get_data (buffer), checked (stride * height));
        }

        /// <summary>The width in pixels.</summary>
        public int Width { get; }

        /// <summary>The height in pixels.</summary>
        public int Height { get; }

        /// <summary>The number of bytes from one row to the next.</summary>
        public int Stride { get; }

        /// <summary>The layout of each pixel.</summary>
        public Protocols.WlShmFormat Format { get; }

        /// <summary><see cref="Height"/> rows of <see cref="Stride"/> bytes.</summary>
        public ReadOnlySpan<byte> Pixels { get; }

        /// <summary>
        /// The same memory, for a buffer the client has handed over to be written to, as in screen capture.
        /// </summary>
        public unsafe Span<byte> WritablePixels
            => new ((void*) LibWaylandServer.wl_shm_buffer_get_data (_buffer), Pixels.Length);

        /// <summary>Ends the access.</summary>
        public void Dispose ()
        {
            if (_buffer != 0)
                LibWaylandServer.wl_shm_buffer_end_access (_buffer);
        }
    }
}

namespace Majorsilence.Wayland.Server.Protocols
{
    public sealed partial class WlBuffer
    {
        /// <summary>
        /// Opens the buffer's pixels. False if it is gone, is not a <c>wl_shm</c> buffer, or has rows too short
        /// for its width, which is also reported to the client as a protocol error.
        /// </summary>
        public bool TryAccessSharedMemory (out WaylandSharedMemoryAccess access)
        {
            access = default;
            if (IsDestroyed)
                return false;

            var buffer = LibWaylandServer.wl_shm_buffer_get (Handle);
            if (buffer == 0)
                return false;

            var width = LibWaylandServer.wl_shm_buffer_get_width (buffer);
            var stride = LibWaylandServer.wl_shm_buffer_get_stride (buffer);
            // libwayland only checks that a row has a byte for each pixel; both formats it offers need four.
            if (stride / 4 < width) {
                PostError ((uint) WlShmError.InvalidStride, "The stride is too small for the width.");
                return false;
            }

            access = new WaylandSharedMemoryAccess (buffer, width, LibWaylandServer.wl_shm_buffer_get_height (buffer), stride,
                (WlShmFormat) LibWaylandServer.wl_shm_buffer_get_format (buffer));
            return true;
        }
    }
}
