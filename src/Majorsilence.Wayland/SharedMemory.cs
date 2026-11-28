namespace Majorsilence.Wayland
{
    /// <summary>Anonymous memory (a memfd) mapped here and shareable with the compositor.</summary>
    public sealed class SharedMemory : IDisposable
    {
        private int _fd = -1;
        private nint _address;

        /// <summary>Allocates and maps <paramref name="size"/> zeroed bytes.</summary>
        public SharedMemory (int size)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero (size);
            Size = size;

            _fd = LibC.MemfdCreate ("majorsilence-wayland", LibC.MFD_CLOEXEC);
            if (_fd < 0)
                throw LibC.Error ("memfd_create");

            if (LibC.Ftruncate (_fd, size) != 0) {
                var error = LibC.Error ("ftruncate");
                Dispose ();
                throw error;
            }

            var address = LibC.Mmap (0, (nuint) size, LibC.PROT_READ | LibC.PROT_WRITE, LibC.MAP_SHARED, _fd, 0);
            if (address == -1) {
                var error = LibC.Error ("mmap");
                Dispose ();
                throw error;
            }

            _address = address;
        }

        /// <summary>The size in bytes.</summary>
        public int Size { get; }

        /// <summary>The descriptor to hand to the peer.</summary>
        public int Descriptor => _fd >= 0 ? _fd : throw new ObjectDisposedException (nameof (SharedMemory));

        /// <summary>The start of the mapping.</summary>
        public nint Address => _address != 0 ? _address : throw new ObjectDisposedException (nameof (SharedMemory));

        /// <summary>The mapping as a span. Do not use it after disposing.</summary>
        public unsafe Span<byte> AsSpan () => new ((void*) Address, Size);

        /// <inheritdoc/>
        public void Dispose ()
        {
            if (_address != 0) {
                _ = LibC.Munmap (_address, (nuint) Size);
                _address = 0;
            }

            if (_fd >= 0) {
                _ = LibC.Close (_fd);
                _fd = -1;
            }
        }
    }
}
