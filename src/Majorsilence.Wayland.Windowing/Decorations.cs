namespace Majorsilence.Wayland.Windowing
{
    /// <summary>Who draws a toplevel's title bar and border.</summary>
    public enum DecorationMode
    {
        /// <summary>The compositor where it offers to (KDE, Sway); otherwise this library.</summary>
        Automatic,

        /// <summary>This library, always.</summary>
        Client,

        /// <summary>Nobody: the application draws its own, as Majorsilence.Forms does.</summary>
        None
    }

    // The fallback title bar and border: flat colours and three buttons. It draws no title text, so that
    // this library needs no font stack; applications wanting more use DecorationMode.None.
    internal static unsafe class BasicDecorations
    {
        public const int Border = 5;
        public const int TitleHeight = 30;
        public const int ButtonWidth = 40;

        private const uint ActiveColour = 0xff2b2b2b;
        private const uint InactiveColour = 0xff3d3d3d;
        private const uint ActiveGlyph = 0xffffffff;
        private const uint InactiveGlyph = 0xff9a9a9a;

        public static Insets Insets => new (Border, TitleHeight, Border, Border);

        public static FramePart HitTest (double x, double y, int width, int height, bool resizable)
        {
            if (resizable) {
                var left = x < Border;
                var right = x >= width - Border;
                var top = y < Border;
                var bottom = y >= height - Border;
                // Corners reach further along the edges than the border is thick, to be easy to hit.
                const int corner = 16;
                if ((top || left) && x < corner && y < corner)
                    return FramePart.TopLeft;
                if ((top || right) && x >= width - corner && y < corner)
                    return FramePart.TopRight;
                if ((bottom || left) && x < corner && y >= height - corner)
                    return FramePart.BottomLeft;
                if ((bottom || right) && x >= width - corner && y >= height - corner)
                    return FramePart.BottomRight;
                if (top)
                    return FramePart.Top;
                if (bottom)
                    return FramePart.Bottom;
                if (left)
                    return FramePart.Left;
                if (right)
                    return FramePart.Right;
            }

            if (x >= Border && x < width - Border && y >= TitleHeight && y < height - Border)
                return FramePart.Content;

            if (y < TitleHeight) {
                var fromRight = width - Border - x;
                if (fromRight > 0 && fromRight <= ButtonWidth)
                    return FramePart.Close;
                if (resizable && fromRight > ButtonWidth && fromRight <= ButtonWidth * 2)
                    return FramePart.Maximize;
                var minimizeStart = resizable ? ButtonWidth * 2 : ButtonWidth;
                if (fromRight > minimizeStart && fromRight <= minimizeStart + ButtonWidth)
                    return FramePart.Minimize;
                return FramePart.Title;
            }

            return FramePart.Border;
        }

        public static void Paint (nint pixels, int width, int height, int stride, double scale, bool active, bool resizable)
        {
            var colour = active ? ActiveColour : InactiveColour;
            var glyph = active ? ActiveGlyph : InactiveGlyph;
            var border = (int) Math.Round (Border * scale);
            var title = (int) Math.Round (TitleHeight * scale);

            Fill (0, 0, width, title, colour);
            Fill (0, title, border, height - title, colour);
            Fill (width - border, title, border, height - title, colour);
            Fill (border, height - border, width - 2 * border, border, colour);

            var button = (int) Math.Round (ButtonWidth * scale);
            var size = (int) Math.Round (10 * scale);
            var thick = Math.Max (1, (int) Math.Round (scale));
            var y = (title - size) / 2;
            var x = width - border - button + (button - size) / 2;

            // Close: a diagonal cross.
            for (var i = 0; i < size; i++) {
                Fill (x + i, y + i, thick, thick, glyph);
                Fill (x + size - 1 - i, y + i, thick, thick, glyph);
            }

            if (resizable) {   // maximize: a square outline
                x -= button;
                Fill (x, y, size, thick, glyph);
                Fill (x, y + size - thick, size, thick, glyph);
                Fill (x, y, thick, size, glyph);
                Fill (x + size - thick, y, thick, size, glyph);
            }

            x -= button;       // minimize: a line
            Fill (x, y + size - thick, size, thick, glyph);

            // Clipped, so a window narrower than its buttons cannot write outside the buffer.
            void Fill (int left, int top, int w, int h, uint argb)
            {
                var x0 = Math.Clamp (left, 0, width);
                var x1 = Math.Clamp (left + w, 0, width);
                var y1 = Math.Clamp (top + h, 0, height);
                for (var row = Math.Clamp (top, 0, height); row < y1; row++)
                    new Span<uint> ((void*) (pixels + row * stride + x0 * 4), x1 - x0).Fill (argb);
            }
        }
    }

    internal enum FramePart
    {
        Content, Title, Close, Maximize, Minimize, Border,
        Top, Bottom, Left, Right, TopLeft, TopRight, BottomLeft, BottomRight
    }
}
