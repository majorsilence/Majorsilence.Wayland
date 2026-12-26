using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>One plane of a buffer in graphics memory: a <c>dmabuf</c> descriptor and the layout in it.</summary>
    internal readonly record struct DmabufPlane (int Descriptor, uint Offset, uint Stride);

    /// <summary>
    /// A buffer a client made on the GPU, as it describes it: the format a DRM fourcc code, and the modifier
    /// saying how the pixels are tiled, or <see cref="DrmFormat.ImplicitModifier"/>.
    /// </summary>
    internal sealed record DmabufDescription (int Width, int Height, uint Format, ulong Modifier, bool YInverted, IReadOnlyList<DmabufPlane> Planes);

    /// <summary>The DRM formats a client may use, all four bytes a pixel.</summary>
    internal static class DrmFormat
    {
        public const uint Argb8888 = 0x34325241, Xrgb8888 = 0x34325258, Abgr8888 = 0x34324241, Xbgr8888 = 0x34324258;

        /// <summary>The driver knows the tiling without being told.</summary>
        public const ulong ImplicitModifier = 0x00ff_ffff_ffff_ffff;

        public static bool IsOpaque (uint format) => format is Xrgb8888 or Xbgr8888;
    }

    /// <summary>What the compositor needs of a graphics card to accept buffers made on it.</summary>
    internal interface IGpu : IDisposable
    {
        /// <summary>The device number of the node clients should render on.</summary>
        ulong Device { get; }

        /// <summary>The layouts that can be imported.</summary>
        IReadOnlyList<(uint Format, ulong Modifier)> Formats { get; }

        /// <summary>
        /// Takes hold of a buffer, or returns null if it cannot. The descriptors stay the caller's, who may
        /// close them as soon as this returns.
        /// </summary>
        IGpuBuffer? Import (DmabufDescription description);
    }

    /// <summary>A graphics card that the compositor also draws with.</summary>
    internal interface IGpuRenderer : IGpu
    {
        /// <summary>Somewhere to draw, on the card, or null if it cannot be had.</summary>
        SKSurface? CreateSurface (int width, int height);

        /// <summary>A copy on the card of pixels in memory, or null if the card cannot hold them.</summary>
        SKImage? Upload (SKBitmap pixels);

        /// <summary>A copy of an imported buffer, which stays good after the buffer is gone. Null on failure.</summary>
        SKImage? Copy (IGpuBuffer buffer);
    }

    /// <summary>A client's buffer, imported.</summary>
    internal interface IGpuBuffer : IDisposable
    {
        int Width { get; }

        int Height { get; }

        uint Format { get; }

        /// <summary>
        /// Copies the pixels, top row first, into a BGRA bitmap of the buffer's size. False if it could not.
        /// </summary>
        bool Read (SKBitmap target);
    }
}
