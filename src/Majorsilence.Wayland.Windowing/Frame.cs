namespace Majorsilence.Wayland.Windowing
{
    /// <summary>
    /// The pixels to draw into, valid only during the render call. They are premultiplied BGRA
    /// (<c>wl_shm</c> ARGB8888), and hold nothing useful on entry: draw the whole frame.
    /// </summary>
    /// <param name="Pixels">The top-left pixel of the window's content.</param>
    /// <param name="Width">Content width in physical pixels.</param>
    /// <param name="Height">Content height in physical pixels.</param>
    /// <param name="Stride">Bytes from one row to the next.</param>
    /// <param name="Scale">Physical pixels per logical unit.</param>
    public readonly record struct Frame (nint Pixels, int Width, int Height, int Stride, double Scale);
}
