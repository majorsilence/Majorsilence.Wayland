using System.Collections.Concurrent;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Drawing;
using SkiaSharp;

namespace Majorsilence.Shell.Files
{
    /// <summary>
    /// Small copies of pictures, and the icons of applications, made as they are first wanted. Not of what is large
    /// enough to be slow, nor more than are likely to be looked at.
    /// </summary>
    internal sealed class Thumbnails (Action ready) : IDisposable
    {
        private const int Side = 192, Most = 400;
        private const long Largest = 40 * 1024 * 1024;

        private readonly Dictionary<(string, DateTime), Image?> _made = new ();
        private readonly HashSet<(string, DateTime)> _wanted = new ();
        private readonly ConcurrentStack<(string Path, DateTime Modified)> _waiting = new ();
        private readonly CancellationTokenSource _stop = new ();
        private int _working;

        /// <summary>The picture of it, or null if there is none, or not yet.</summary>
        public Image? Of (FileItem item)
        {
            if (item.Kind is not (FileKind.Picture or FileKind.Application) || item.Size > Largest)
                return null;

            var key = (item.Path, item.Modified);
            if (_made.TryGetValue (key, out var made) || !_wanted.Add (key))
                return made;

            // The latest wanted is what is being looked at, so it is made first.
            _waiting.Push (key);
            if (Interlocked.CompareExchange (ref _working, 1, 0) == 0) {
                var here = Platform.Backend;
                _ = Task.Run (() => Work (here));
            }

            return null;
        }

        private void Work (IPlatformBackend here)
        {
            do {
                while (!_stop.IsCancellationRequested && _waiting.TryPop (out var next)) {
                    byte[]? png = null;
                    try {
                        png = Make (next.Path);
                    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) {
                        // It keeps the picture of its kind.
                    }

                    here.Post (() => Take (next, png));
                }

                Volatile.Write (ref _working, 0);
                // One may have been asked for just before that.
            } while (!_stop.IsCancellationRequested && !_waiting.IsEmpty && Interlocked.CompareExchange (ref _working, 1, 0) == 0);
        }

        private void Take ((string, DateTime) key, byte[]? png)
        {
            if (_stop.IsCancellationRequested)
                return;

            if (_made.Count >= Most)
                Forget ();
            _made[key] = png is null ? null : Image.FromStream (new MemoryStream (png));
            if (png is not null)
                ready ();
        }

        private void Forget ()
        {
            foreach (var old in _made.Values)
                old?.Dispose ();
            _made.Clear ();
            _wanted.Clear ();
        }

        /// <summary>A small PNG of a picture, or of the icon a desktop file names. Null if it cannot be read.</summary>
        internal static byte[]? Make (string path)
        {
            if (path.EndsWith (".desktop", StringComparison.OrdinalIgnoreCase)) {
                var icon = File.ReadLines (path).FirstOrDefault (l => l.StartsWith ("Icon=", StringComparison.Ordinal))?[5..].Trim ();
                if (icon is not { Length: > 0 } || IconTheme.Find (icon, string.Empty) is not { } found)
                    return null;
                path = found;
            }

            if (path.EndsWith (".svg", StringComparison.OrdinalIgnoreCase)) {
                using var drawn = IconPictures.Load (path);
                using var encoded = drawn?.Encode (SKEncodedImageFormat.Png, 100);
                return encoded?.ToArray ();
            }

            using var codec = SKCodec.Create (path);
            if (codec is null || codec.Info.Width <= 0 || codec.Info.Height <= 0)
                return null;

            // A photograph can be read at a fraction of its size, which is quicker and takes far less memory.
            var wanted = Math.Min (1, (float) Side / Math.Max (codec.Info.Width, codec.Info.Height));
            var size = codec.GetScaledDimensions (wanted);
            if ((long) size.Width * size.Height > 60_000_000)
                return null;
            using var read = new SKBitmap (new SKImageInfo (size.Width, size.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
            if (codec.GetPixels (read.Info, read.GetPixels ()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
                return null;

            var scale = Math.Min (1, (float) Side / Math.Max (read.Width, read.Height));
            var (width, height) = (Math.Max (1, (int) (read.Width * scale)), Math.Max (1, (int) (read.Height * scale)));
            // How the camera was held.
            var turn = codec.EncodedOrigin switch { SKEncodedOrigin.RightTop => 90, SKEncodedOrigin.BottomRight => 180, SKEncodedOrigin.LeftBottom => 270, _ => 0 };
            using var small = turn is 90 or 270 ? new SKBitmap (height, width) : new SKBitmap (width, height);
            using (var canvas = new SKCanvas (small))
            using (var image = SKImage.FromBitmap (read)) {
                canvas.Clear (SKColors.Transparent);
                canvas.Translate (small.Width / 2f, small.Height / 2f);
                canvas.RotateDegrees (turn);
                canvas.DrawImage (image, SKRect.Create (-width / 2f, -height / 2f, width, height), new SKSamplingOptions (SKFilterMode.Linear, SKMipmapMode.Linear));
            }

            using var png = small.Encode (SKEncodedImageFormat.Png, 100);
            return png.ToArray ();
        }

        public void Dispose ()
        {
            _stop.Cancel ();
            Forget ();
        }
    }
}
