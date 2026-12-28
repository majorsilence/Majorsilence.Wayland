using System.Diagnostics;
using System.Runtime.CompilerServices;
using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // Screen capture (wlr-screencopy), for screenshot and recording programs. As in wlroots, any client of the
    // compositor may ask.
    internal sealed partial class Compositor
    {
        // Captures that wait for the screen to change.
        private readonly List<Capture> _waiting = new ();
        // Which frame each client was last given, out of how many there have been.
        private readonly ConditionalWeakTable<WaylandClient, StrongBox<long>> _captured = new ();
        private long _frames;

        /// <summary>
        /// A copy of what is on the output, without the pointer: all of it, or the active window and its title
        /// bar. Null if a window was wanted and there is none. The caller owns it.
        /// </summary>
        public SKBitmap? Snapshot (bool window)
        {
            var region = SKRectI.Create (PrimaryOutput.Pixels.Width, PrimaryOutput.Pixels.Height);
            if (window) {
                if (Active is not { } active)
                    return null;

                var bounds = active.Bounds;
                var scale = (float) PrimaryOutput.Scale;
                region = SKRectI.Intersect (region, SKRectI.Round (new SKRect (bounds.Left * scale, bounds.Top * scale, bounds.Right * scale, bounds.Bottom * scale)));
                if (region.Width <= 0 || region.Height <= 0)
                    return null;
            }

            using var whole = NewPicture (PrimaryOutput.Pixels);
            Render (whole, cursor: false);
            var taken = new SKBitmap (new SKImageInfo (region.Width, region.Height, whole.ColorType, whole.AlphaType));
            using var canvas = new SKCanvas (taken);
            canvas.DrawBitmap (whole, -region.Left, -region.Top, SKSamplingOptions.Default);
            return taken;
        }

        private void BindScreencopy (ZwlrScreencopyManagerV1 manager)
        {
            manager.CaptureOutput += (frame, cursor, _) => Offer (frame, cursor != 0, SKRectI.Create (PrimaryOutput.Pixels.Width, PrimaryOutput.Pixels.Height));
            manager.CaptureOutputRegion += (frame, cursor, _, x, y, width, height) => {
                // The region is in logical units; the pixels are the output's own.
                var region = SKRectI.Intersect (
                    SKRectI.Create (Scaled (x), Scaled (y), Scaled (Math.Max (0, width)), Scaled (Math.Max (0, height))),
                    SKRectI.Create (PrimaryOutput.Pixels.Width, PrimaryOutput.Pixels.Height));
                Offer (frame, cursor != 0, region);
            };

            int Scaled (int value) => (int) Math.Clamp (Math.Round (value * PrimaryOutput.Scale), short.MinValue, short.MaxValue);
        }

        // Says what buffer to bring, then waits for it.
        private void Offer (ZwlrScreencopyFrameV1 frame, bool cursor, SKRectI region)
        {
            if (region.Width <= 0 || region.Height <= 0) {
                frame.Failed ();
                return;
            }

            var capture = new Capture (frame, cursor, region);
            frame.Copy += buffer => Take (capture, buffer, whenChanged: false);
            frame.CopyWithDamage += buffer => Take (capture, buffer, whenChanged: true);
            frame.Destroyed += () => _waiting.Remove (capture);
            frame.Buffer (WlShmFormat.Xrgb8888, (uint) region.Width, (uint) region.Height, (uint) region.Width * 4);
            if (frame.Version >= 3)
                frame.BufferDone ();
        }

        private void Take (Capture capture, WlBuffer? buffer, bool whenChanged)
        {
            if (capture.Buffer is not null) {
                capture.Frame.PostError ((uint) ZwlrScreencopyFrameV1Error.AlreadyUsed, "The frame has already been copied.");
                return;
            }

            capture.Buffer = buffer;
            capture.WithDamage = whenChanged;
            if (whenChanged) {
                _waiting.Add (capture);
                // One that is behind the screen, or has never seen it, is not made to wait for something to
                // happen on a quiet desktop.
                if (!_captured.TryGetValue (capture.Frame.Client, out var seen) || seen.Value != _frames)
                    ScheduleFrame ();
            } else
                Complete (capture);
        }

        private unsafe void Complete (Capture capture)
        {
            var (frame, region) = (capture.Frame, capture.Region);
            // The output may have shrunk since the size was given.
            if (frame.IsDestroyed || region.Right > PrimaryOutput.Pixels.Width || region.Bottom > PrimaryOutput.Pixels.Height) {
                if (!frame.IsDestroyed)
                    frame.Failed ();
                return;
            }

            if (!capture.Buffer!.TryAccessSharedMemory (out var access)) {
                frame.PostError ((uint) ZwlrScreencopyFrameV1Error.InvalidBuffer, "The buffer must be shared memory.");
                return;
            }

            using (access) {
                if (access.Width != region.Width || access.Height != region.Height || access.Stride != region.Width * 4
                    || access.Format != WlShmFormat.Xrgb8888) {
                    frame.PostError ((uint) ZwlrScreencopyFrameV1Error.InvalidBuffer, "The buffer is not the size and format asked for.");
                    return;
                }

                // Drawn afresh: current, and with or without the pointer as asked.
                using var picture = NewPicture (PrimaryOutput.Pixels);
                Render (picture, capture.Cursor);
                var source = (byte*) picture.GetPixels ();
                var row = region.Width * 4;
                for (var y = 0; y < region.Height; y++)
                    new ReadOnlySpan<byte> (source + (region.Top + y) * picture.RowBytes + region.Left * 4, row)
                        .CopyTo (access.WritablePixels.Slice (y * access.Stride, row));
            }

            var now = Stopwatch.GetTimestamp ();
            var seconds = (ulong) (now / Stopwatch.Frequency);
            var nanoseconds = (uint) ((now % Stopwatch.Frequency) * 1_000_000_000 / Stopwatch.Frequency);
            _captured.GetValue (frame.Client, static _ => new StrongBox<long> ()).Value = _frames;
            frame.Flags (0);
            if (capture.WithDamage && frame.Version >= 2)
                frame.Damage (0, 0, (uint) region.Width, (uint) region.Height);
            frame.Ready ((uint) (seconds >> 32), (uint) seconds, nanoseconds);
        }

        private void CompleteWaiting ()
        {
            var due = _waiting.ToArray ();
            _waiting.Clear ();
            foreach (var capture in due)
                Complete (capture);
        }

        private sealed class Capture (ZwlrScreencopyFrameV1 frame, bool cursor, SKRectI region)
        {
            public ZwlrScreencopyFrameV1 Frame { get; } = frame;
            public bool Cursor { get; } = cursor;
            public SKRectI Region { get; } = region;
            public WlBuffer? Buffer { get; set; }
            public bool WithDamage { get; set; }
        }
    }
}
