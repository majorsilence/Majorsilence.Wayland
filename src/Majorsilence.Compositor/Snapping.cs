using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>A half or a quarter of the screen a window can be snapped into.</summary>
    internal enum SnapZone { None, Left, Right, TopLeft, TopRight, BottomLeft, BottomRight, Top }

    // Window snapping: dragging a window against an edge of the screen gives it that half, or in a corner
    // that quarter, and then the other open windows are offered for the room that is left.
    internal sealed partial class Compositor
    {
        // How near the edge of the screen the pointer has to be.
        private const int SnapMargin = 8;

        private SnapZone _preview;

        /// <summary>The offer of another window for the empty part of the screen, while it is up.</summary>
        public SnapAssist? Assist { get; private set; }

        /// <summary>Set while windows are drawn smaller than they are, which wants smoothing.</summary>
        public bool DrawingSmall { get; private set; }

        /// <summary>Where a zone lies now. <see cref="SnapZone.Top"/> is the whole of what panels leave.</summary>
        public SKRectI TileOf (SnapZone zone)
        {
            var area = WorkArea;
            var (x, y) = (area.Left + area.Width / 2, area.Top + area.Height / 2);
            return zone switch {
                SnapZone.Left => new SKRectI (area.Left, area.Top, x, area.Bottom),
                SnapZone.Right => new SKRectI (x, area.Top, area.Right, area.Bottom),
                SnapZone.TopLeft => new SKRectI (area.Left, area.Top, x, y),
                SnapZone.TopRight => new SKRectI (x, area.Top, area.Right, y),
                SnapZone.BottomLeft => new SKRectI (area.Left, y, x, area.Bottom),
                SnapZone.BottomRight => new SKRectI (x, y, area.Right, area.Bottom),
                _ => area
            };
        }

        /// <summary>The zone a window dropped with the pointer here would go into.</summary>
        public SnapZone ZoneAt (double x, double y)
        {
            var (width, height) = (Output.Width, Output.Height);
            var left = x <= SnapMargin;
            var right = x >= width - 1 - SnapMargin;
            // The panel is at the top, and the pointer may be anywhere over it.
            var top = y <= WorkArea.Top + SnapMargin;
            var bottom = y >= height - 1 - SnapMargin;

            if (left || right) {
                // The ends of a side are its corners.
                if (top || y < height / 4.0)
                    return left ? SnapZone.TopLeft : SnapZone.TopRight;
                if (bottom || y >= height * 3 / 4.0)
                    return left ? SnapZone.BottomLeft : SnapZone.BottomRight;
                return left ? SnapZone.Left : SnapZone.Right;
            }

            if (top)
                return x < width / 4.0 ? SnapZone.TopLeft : x >= width * 3 / 4.0 ? SnapZone.TopRight : SnapZone.Top;
            if (bottom)
                return x < width / 4.0 ? SnapZone.BottomLeft : x >= width * 3 / 4.0 ? SnapZone.BottomRight : SnapZone.None;
            return SnapZone.None;
        }

        /// <summary>Outlines where the window being dragged would land; <see cref="SnapZone.None"/> takes it away.</summary>
        public void Preview (SnapZone zone)
        {
            if (zone == _preview)
                return;

            _preview = zone;
            ScheduleFrame ();
        }

        /// <summary>Puts a window into a zone, and offers the others for what is left.</summary>
        public void Snap (Toplevel window, SnapZone zone)
        {
            CloseAssist ();
            if (zone == SnapZone.Top) {
                window.Maximize ();
                return;
            }

            window.Snap (zone);
            if (zone != SnapZone.None)
                Offer (window, zone);
        }

        public void CloseAssist ()
        {
            if (Assist is null)
                return;

            Assist = null;
            ScheduleFrame ();
        }

        // The empty zone beside the one just filled, and the windows that could go there.
        private void Offer (Toplevel snapped, SnapZone zone)
        {
            SnapZone[] beside = zone switch {
                SnapZone.Left => [SnapZone.Right],
                SnapZone.Right => [SnapZone.Left],
                // Across, then below or above, then the far corner.
                SnapZone.TopLeft => [SnapZone.TopRight, SnapZone.BottomLeft, SnapZone.BottomRight],
                SnapZone.TopRight => [SnapZone.TopLeft, SnapZone.BottomRight, SnapZone.BottomLeft],
                SnapZone.BottomLeft => [SnapZone.BottomRight, SnapZone.TopLeft, SnapZone.TopRight],
                SnapZone.BottomRight => [SnapZone.BottomLeft, SnapZone.TopRight, SnapZone.TopLeft],
                _ => []
            };
            bool Taken (SnapZone wanted) => Toplevels.Any (w => !w.Minimized && w.Zone != SnapZone.None && TileOf (w.Zone).IntersectsWithInclusive (Shrunk (wanted)));
            var free = beside.FirstOrDefault (z => !Taken (z));
            if (free == SnapZone.None)
                return;

            // Those not already snapped somewhere out of the way.
            var others = Toplevels.Where (w => w != snapped && !w.Minimized && (w.Zone == SnapZone.None || TileOf (w.Zone).IntersectsWithInclusive (Shrunk (free))))
                .Reverse ().ToList ();
            if (others.Count == 0)
                return;

            Assist = new SnapAssist (this, free, others);
            Seat.Refresh ();
            ScheduleFrame ();

            // Neighbouring zones share an edge, which is not overlapping.
            SKRectI Shrunk (SnapZone wanted)
            {
                var tile = TileOf (wanted);
                tile.Inflate (-2, -2);
                return tile;
            }
        }

        private void DrawSnapping (SKCanvas canvas)
        {
            if (Assist is { } assist) {
                DrawingSmall = true;
                assist.Draw (canvas);
                DrawingSmall = false;
            }

            if (_preview == SnapZone.None)
                return;

            var tile = SKRect.Create (TileOf (_preview).Left, TileOf (_preview).Top, TileOf (_preview).Width, TileOf (_preview).Height);
            tile.Inflate (-4, -4);
            using var paint = new SKPaint { Color = new SKColor (0x6f, 0xd3, 0xc1, 0x38), IsAntialias = true };
            canvas.DrawRoundRect (tile, 14, 14, paint);
            (paint.Style, paint.Color, paint.StrokeWidth) = (SKPaintStyle.Stroke, new SKColor (0x6f, 0xd3, 0xc1, 0xd0), 2);
            canvas.DrawRoundRect (tile, 14, 14, paint);
        }
    }

    /// <summary>The other windows, shown small in the empty part of the screen: a click puts one there.</summary>
    internal sealed class SnapAssist (Compositor compositor, SnapZone zone, IReadOnlyList<Toplevel> windows)
    {
        private const int Gap = 16, Caption = 24;

        private static readonly SKTypeface typeface = SKFontManager.Default.MatchCharacter ('a') ?? SKTypeface.Default;

        public SnapZone Zone => zone;

        public IReadOnlyList<Toplevel> Windows => windows;

        public bool Covers (double x, double y) => compositor.TileOf (zone).Contains ((int) x, (int) y);

        /// <summary>Where each window is offered, in the order of <see cref="Windows"/>.</summary>
        public SKRectI Card (int index)
        {
            var tile = compositor.TileOf (zone);
            var columns = (int) Math.Ceiling (Math.Sqrt (windows.Count));
            var rows = (windows.Count + columns - 1) / columns;
            var width = Math.Max (1, (tile.Width - Gap * (columns + 1)) / columns);
            var height = Math.Max (1, Math.Min ((tile.Height - Gap * (rows + 1)) / rows, width * 3 / 4 + Caption));
            var top = tile.Top + (tile.Height - rows * (height + Gap) + Gap) / 2;
            return SKRectI.Create (tile.Left + Gap + index % columns * (width + Gap), top + index / columns * (height + Gap), width, height);
        }

        public Toplevel? At (double x, double y)
        {
            for (var i = 0; i < windows.Count; i++)
                if (Card (i).Contains ((int) x, (int) y))
                    return windows[i];
            return null;
        }

        public void Draw (SKCanvas canvas)
        {
            var tile = compositor.TileOf (zone);
            using var paint = new SKPaint { Color = new SKColor (0x0e, 0x12, 0x1a, 0xd0), IsAntialias = true };
            canvas.DrawRect (tile.Left, tile.Top, tile.Width, tile.Height, paint);
            using var font = new SKFont (typeface, 13);
            for (var i = 0; i < windows.Count; i++) {
                var card = Card (i);
                var window = windows[i];
                paint.Color = new SKColor (0x23, 0x2b, 0x3b);
                canvas.DrawRoundRect (card.Left, card.Top, card.Width, card.Height, 10, 10, paint);

                canvas.Save ();
                canvas.ClipRect (SKRect.Create (card.Left, card.Top, card.Width, card.Height));
                paint.Color = SKColors.White;
                canvas.DrawText (window.Title.Length > 0 ? window.Title : window.AppId, card.Left + 8, card.Top + 16, SKTextAlign.Left, font, paint);

                var geometry = window.ShellSurface.Geometry;
                var (width, height) = (card.Width - 12, card.Height - Caption - 6);
                if (geometry.Width > 0 && geometry.Height > 0 && width > 0 && height > 0) {
                    var scale = Math.Min (1f, Math.Min ((float) width / geometry.Width, (float) height / geometry.Height));
                    canvas.Translate (card.Left + 6 + (width - geometry.Width * scale) / 2, card.Top + Caption + (height - geometry.Height * scale) / 2);
                    canvas.Scale (scale);
                    canvas.ClipRect (SKRect.Create (geometry.Width, geometry.Height));
                    window.Surface.Draw (canvas, -geometry.Left, -geometry.Top);
                }

                canvas.Restore ();
            }
        }
    }
}
