using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // A screenshot of part of the screen. The screen is held still while the part is chosen, so that menus
    // and whatever is moving stay as they were when it was asked for.
    internal sealed partial class Compositor
    {
        private Area? _area;

        /// <summary>True while part of the screen is being chosen; the pointer is then only for that.</summary>
        public bool SelectingArea => _area is not null;

        /// <summary>
        /// Lets a rectangle be dragged out. It is put on the clipboard and given to <paramref name="taken"/>,
        /// which owns the picture.
        /// </summary>
        public void SelectArea (Action<SKBitmap> taken)
        {
            if (_area is not null || IsLocked || Snapshot (window: false) is not { } picture)
                return;

            CloseAssist ();
            _area = new Area (picture, taken);
            Seat.CancelDrag ();
            Seat.Refresh ();
            Seat.ShowDrag ("crosshair");
        }

        public void AreaBegin (double x, double y)
        {
            if (_area is { } area)
                area.From = area.To = new SKPoint ((float) x, (float) y);
        }

        public void AreaMove (double x, double y)
        {
            if (_area is not { From: not null } area)
                return;

            area.To = new SKPoint ((float) x, (float) y);
            ScheduleFrame ();
        }

        /// <summary>The button was let go: what was dragged over is taken. A click without a drag takes nothing.</summary>
        public void AreaEnd ()
        {
            if (_area is not { } area)
                return;

            var scale = (float) Output.Scale;
            var chosen = area.Chosen;
            var pixels = SKRectI.Intersect (SKRectI.Round (new SKRect (chosen.Left * scale, chosen.Top * scale, chosen.Right * scale, chosen.Bottom * scale)),
                SKRectI.Create (area.Picture.Width, area.Picture.Height));
            SKBitmap? part = null;
            if (pixels.Width > 1 && pixels.Height > 1) {
                part = new SKBitmap (new SKImageInfo (pixels.Width, pixels.Height, area.Picture.ColorType, area.Picture.AlphaType));
                using var canvas = new SKCanvas (part);
                canvas.DrawBitmap (area.Picture, -pixels.Left, -pixels.Top, SKSamplingOptions.Default);
            }

            AreaCancel ();
            if (part is null)
                return;

            Copy (part);
            area.Taken (part);
        }

        public void AreaCancel ()
        {
            if (_area is not { } area)
                return;

            _area = null;
            area.Dispose ();
            Seat.EndShape ();
            ScheduleFrame ();
        }

        // As a PNG, which everything that takes pictures takes.
        private void Copy (SKBitmap picture)
        {
            using var encoded = picture.Encode (SKEncodedImageFormat.Png, 100);
            var bytes = encoded.ToArray ();
            Clipboard.Set (new Offering (bytes, ["image/png"], (type, descriptor) => {
                var mine = Duplicate (descriptor);
                // Off this thread: whoever is pasting may be slow to read.
                _ = Task.Run (() => {
                    try {
                        using var stream = new FileStream (new SafeFileHandle (mine, ownsHandle: true), FileAccess.Write, 1);
                        stream.Write (bytes);
                    } catch (IOException) {
                        // It stopped reading.
                    }
                });
            }, static () => { }));
        }

        private void DrawArea (SKCanvas canvas)
        {
            if (_area is not { } area)
                return;

            canvas.DrawImage (area.Image, SKRect.Create (Output.Width, Output.Height), SKSamplingOptions.Default);
            var chosen = area.Chosen;
            canvas.Save ();
            if (!chosen.IsEmpty)
                canvas.ClipRect (chosen, SKClipOperation.Difference);
            canvas.DrawColor (SKColors.Black.WithAlpha (0x70), SKBlendMode.SrcOver);
            canvas.Restore ();
            if (chosen.IsEmpty)
                return;

            using var edge = new SKPaint { Color = SKColors.White, IsStroke = true, StrokeWidth = 1 };
            canvas.DrawRect (chosen, edge);
        }

        [LibraryImport ("libc", EntryPoint = "dup")]
        private static partial int Duplicate (int descriptor);

        private sealed class Area (SKBitmap picture, Action<SKBitmap> taken) : IDisposable
        {
            public SKBitmap Picture { get; } = picture;

            public SKImage Image { get; } = SKImage.FromBitmap (picture);

            public Action<SKBitmap> Taken { get; } = taken;

            public SKPoint? From { get; set; }

            public SKPoint To { get; set; }

            // In logical units, from wherever it was begun to wherever the pointer is.
            public SKRect Chosen => From is not { } from ? default
                : new SKRect (Math.Min (from.X, To.X), Math.Min (from.Y, To.Y), Math.Max (from.X, To.X), Math.Max (from.Y, To.Y));

            public void Dispose ()
            {
                Image.Dispose ();
                Picture.Dispose ();
            }
        }
    }
}
