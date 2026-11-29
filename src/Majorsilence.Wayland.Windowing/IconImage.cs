namespace Majorsilence.Wayland.Windowing
{
    /// <summary>One square picture of a window's icon.</summary>
    public sealed class IconImage
    {
        private readonly byte[] _pixels;

        /// <summary>Copies <paramref name="size"/> rows of as many premultiplied BGRA pixels.</summary>
        public IconImage (ReadOnlySpan<byte> pixels, int size)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan (size, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan (size, 1024);
            if (pixels.Length != size * size * 4)
                throw new ArgumentException ($"A {size} pixel icon is {size * size * 4} bytes.", nameof (pixels));

            _pixels = pixels.ToArray ();
            Size = size;
        }

        /// <summary>The width, and the height.</summary>
        public int Size { get; }

        internal ReadOnlySpan<byte> Pixels => _pixels;
    }
}
