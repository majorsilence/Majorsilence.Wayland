using System.Drawing;

namespace Majorsilence.Wayland.Windowing.Input
{
    /// <summary>The standard cursor shapes.</summary>
    public enum CursorShape
    {
        /// <summary>The arrow.</summary>
        Default,
        /// <summary>The hand over a link.</summary>
        Hand,
        /// <summary>The text I-beam.</summary>
        Text,
        /// <summary>Busy.</summary>
        Wait,
        /// <summary>Busy but still usable.</summary>
        Progress,
        /// <summary>A cross.</summary>
        Crosshair,
        /// <summary>Help.</summary>
        Help,
        /// <summary>Moving something.</summary>
        Move,
        /// <summary>Not allowed here.</summary>
        NotAllowed,
        /// <summary>Something that can be grabbed.</summary>
        Grab,
        /// <summary>Something being dragged.</summary>
        Grabbing,
        /// <summary>Resize upward.</summary>
        ResizeNorth,
        /// <summary>Resize downward.</summary>
        ResizeSouth,
        /// <summary>Resize rightward.</summary>
        ResizeEast,
        /// <summary>Resize leftward.</summary>
        ResizeWest,
        /// <summary>Resize toward the top right.</summary>
        ResizeNorthEast,
        /// <summary>Resize toward the top left.</summary>
        ResizeNorthWest,
        /// <summary>Resize toward the bottom right.</summary>
        ResizeSouthEast,
        /// <summary>Resize toward the bottom left.</summary>
        ResizeSouthWest,
        /// <summary>Resize horizontally.</summary>
        ResizeHorizontal,
        /// <summary>Resize vertically.</summary>
        ResizeVertical,
        /// <summary>Resize along the rising diagonal.</summary>
        ResizeRisingDiagonal,
        /// <summary>Resize along the falling diagonal.</summary>
        ResizeFallingDiagonal,
        /// <summary>Resize a column.</summary>
        ResizeColumn,
        /// <summary>Resize a row.</summary>
        ResizeRow,
        /// <summary>No cursor.</summary>
        Hidden
    }

    /// <summary>A custom cursor picture.</summary>
    public sealed class CursorImage
    {
        /// <summary>
        /// Creates a cursor from premultiplied BGRA pixels, rows top to bottom with no padding. The pixels
        /// are copied.
        /// </summary>
        public CursorImage (ReadOnlySpan<byte> pixels, Size size, Point hotSpot)
        {
            if (size.Width is <= 0 or > 1024 || size.Height is <= 0 or > 1024)
                throw new ArgumentOutOfRangeException (nameof (size));
            if (pixels.Length != size.Width * size.Height * 4)
                throw new ArgumentException ("The pixel data does not match the size.", nameof (pixels));

            Pixels = pixels.ToArray ();
            Size = size;
            HotSpot = hotSpot;
        }

        /// <summary>The picture's size in pixels.</summary>
        public Size Size { get; }

        /// <summary>The pixel that tracks the pointer.</summary>
        public Point HotSpot { get; }

        internal byte[] Pixels { get; }
    }
}
