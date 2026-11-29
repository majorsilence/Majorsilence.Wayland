using Majorsilence.Wayland.Protocols;

namespace Majorsilence.Wayland.Windowing
{
    /// <summary>One <c>wl_buffer</c> over its own shared memory.</summary>
    internal sealed class ShmBuffer : IDisposable
    {
        public ShmBuffer (WlShm shm, int width, int height, Action released)
        {
            Width = width;
            Height = height;
            Stride = checked (width * 4);
            Memory = new SharedMemory (checked (Stride * height));

            using var pool = new Pool (shm.CreatePool (Memory.Descriptor, Memory.Size));
            Proxy = pool.Proxy.CreateBuffer (0, width, height, Stride, WlShmFormat.Argb8888);
            Proxy.Release += () => {
                Busy = false;
                released ();
            };
        }

        public int Width { get; }

        public int Height { get; }

        public int Stride { get; }

        public SharedMemory Memory { get; }

        public WlBuffer Proxy { get; }

        /// <summary>True from the commit that shows it until the compositor releases it.</summary>
        public bool Busy { get; set; }

        public void Dispose ()
        {
            Proxy.Destroy ();
            Memory.Dispose ();
        }

        private readonly struct Pool (WlShmPool proxy) : IDisposable
        {
            public WlShmPool Proxy => proxy;

            // The buffer keeps the memory alive on the compositor's side.
            public void Dispose () => proxy.Destroy ();
        }
    }

    /// <summary>
    /// A surface's buffers. A buffer is reused only once the compositor releases it, so drawing never
    /// changes pixels that are being read.
    /// </summary>
    internal sealed class BufferPool (WlShm shm, Action released) : IDisposable
    {
        internal const int MaxBuffers = 4;

        private readonly List<ShmBuffer> _buffers = new ();

        public int Count => _buffers.Count;

        /// <summary>A free buffer of the size, or null when all of them are still in use.</summary>
        public ShmBuffer? Acquire (int width, int height)
        {
            ShmBuffer? found = null;
            for (var i = _buffers.Count - 1; i >= 0; i--) {
                var buffer = _buffers[i];
                if (buffer.Busy)
                    continue;

                if (buffer.Width != width || buffer.Height != height) {
                    buffer.Dispose ();
                    _buffers.RemoveAt (i);
                } else {
                    found = buffer;
                }
            }

            if (found is null && _buffers.Count < MaxBuffers) {
                found = new ShmBuffer (shm, width, height, released);
                _buffers.Add (found);
            }

            return found;
        }

        public void Dispose ()
        {
            foreach (var buffer in _buffers)
                buffer.Dispose ();
            _buffers.Clear ();
        }
    }
}
