using System.Diagnostics;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>The parts of a picture that are out of date, in its pixels.</summary>
    internal sealed class Damage
    {
        // Beyond this many, one around them all is as good.
        private const int MaxParts = 16;

        private readonly List<SKRectI> _parts = new ();

        /// <summary>All of the picture, as it is before it is first drawn.</summary>
        public bool IsWhole { get; private set; } = true;

        public bool IsEmpty => !IsWhole && _parts.Count == 0;

        /// <summary>The parts, which may overlap. Of no use while it is all of the picture.</summary>
        public IReadOnlyList<SKRectI> Parts => _parts;

        public void AddWhole ()
        {
            IsWhole = true;
            _parts.Clear ();
        }

        public void Add (SKRectI part)
        {
            if (IsWhole || part.Width <= 0 || part.Height <= 0 || _parts.Exists (p => p.Contains (part)))
                return;

            _parts.RemoveAll (part.Contains);
            if (_parts.Count == MaxParts) {
                foreach (var other in _parts)
                    part.Union (other);
                _parts.Clear ();
            }

            _parts.Add (part);
        }

        public void Add (Damage other)
        {
            if (other.IsWhole) {
                AddWhole ();
                return;
            }

            foreach (var part in other._parts)
                Add (part);
        }

        public void Clear ()
        {
            IsWhole = false;
            _parts.Clear ();
        }

        /// <summary>The parts within a picture of a size. The caller owns it.</summary>
        public SKRegion Within (SKSizeI size)
        {
            var whole = SKRectI.Create (size.Width, size.Height);
            var region = new SKRegion ();
            if (IsWhole)
                region.SetRect (whole);
            else
                foreach (var part in _parts)
                    if (SKRectI.Intersect (part, whole) is { Width: > 0, Height: > 0 } inside)
                        region.Op (inside, SKRegionOperation.Union);
            return region;
        }
    }

    // Which parts of the screens have to be drawn again. Anything may ask for all of them, and everything that does
    // not know better does; a client's new picture and the pointer, which make up nearly all frames, ask for less.
    internal sealed partial class Compositor
    {
        private static readonly TimeSpan frame_time = TimeSpan.FromSeconds (1 / 60.0);

        // What clients get between two frames, by how long the last one took to draw. One that is opening a window asks
        // and is answered several times over, and would wait for a frame each time.
        private static readonly TimeSpan least_rest = TimeSpan.FromMilliseconds (4), most_rest = TimeSpan.FromMilliseconds (16);

        // When the next frame may be, by the clock since the start.
        private TimeSpan _due;

        /// <summary>Raised when a screen's <see cref="Output.Picture"/> has been drawn again, with what part of it.</summary>
        public event Action<Output, Damage>? Painted;

        /// <summary>Asks for a frame with everything drawn again: something on screen changed.</summary>
        public void ScheduleFrame ()
        {
            foreach (var output in _outputs)
                output.Damage.AddWhole ();
            Wake ();
        }

        /// <summary>Asks for a frame, as a client waits to draw or to be told, without anything having changed.</summary>
        public void Wake ()
        {
            if (_frameScheduled)
                return;

            _frameScheduled = true;
            // Counted from when the last was due and not from now, or what it takes to draw would come on top.
            var wait = _due - Stopwatch.GetElapsedTime (_started);
            // After a pause there may be more to come, as when a window opens, which one frame can show together.
            _frame.Start (wait > TimeSpan.Zero ? wait : least_rest);
        }

        // After a rest the next is due a whole frame from now; otherwise in step with those before.
        private void CountFrame ()
        {
            var now = Stopwatch.GetElapsedTime (_started);
            _due += frame_time;
            if (_due <= now)
                _due = now + frame_time;
        }

        // A frame begun then has been drawn. One that took most of its time puts off the next: by as long again when it
        // took all of it, so that drawing never has the processor to itself.
        private void RestAfter (long begun)
        {
            var rest = 2 * Stopwatch.GetElapsedTime (begun) - frame_time;
            rest = rest < least_rest ? least_rest : rest > most_rest ? most_rest : rest;
            var rested = Stopwatch.GetElapsedTime (_started) + rest;
            if (_due < rested)
                _due = rested;
        }

        /// <summary>Asks for a frame with an area of the desktop drawn again, in logical units.</summary>
        public void AreaChanged (SKRect area)
        {
            foreach (var output in _outputs)
                output.Damage.Add (output.PixelsOf (area, margin: 2));
            Wake ();
        }

        /// <summary>The pointer has moved, or may look different.</summary>
        public void PointerChanged ()
        {
            foreach (var output in _outputs)
                output.PointerChanged = true;
            Wake ();
        }

        /// <summary>
        /// A surface whose place and size are what they were has a new picture, which differs in some
        /// <paramref name="parts"/>, in logical units from its top left.
        /// </summary>
        public void ContentChanged (Surface surface, IEnumerable<SKRect> parts)
        {
            var root = surface.Root;
            if (root.Role is CursorRole) {
                PointerChanged ();
                return;
            }

            // Shown smaller or larger than it is, or more than once, or placed by something else that changes.
            var elsewhere = Zoom > 1 || Assist is not null || Switcher is not null || Overview is not null || SelectingArea || InputMethod.Popup is not null;
            if (elsewhere || root.Role is not (IWindowRole or LayerSurface)) {
                ScheduleFrame ();
                return;
            }

            if (!IsHidden (surface)) {
                var origin = OriginOf (surface);
                foreach (var part in parts) {
                    var area = part;
                    area.Offset (origin);
                    AreaChanged (area);
                }
            }

            Wake ();
        }

        // Draws again, in memory, what is out of date on a screen.
        private void Repaint (Output output)
        {
            var picture = output.TakePicture ();
            if (output.Stale)
                output.Damage.AddWhole ();
            output.Stale = false;

            // Where the pointer was and where it is now, if either has changed. It can change its shape without
            // having been moved, as what is under it goes.
            var pointer = Seat?.PointerArea (output) is { } area ? output.PixelsOf (area, margin: 2) : default;
            if (output.PointerChanged || pointer != output.Pointer) {
                output.Damage.Add (output.Pointer);
                output.Damage.Add (pointer);
            }

            (output.PointerChanged, output.Pointer) = (false, pointer);
            if (output.Damage.IsEmpty)
                return;

            // What is still moving asks for the next frame while it is drawn.
            var damage = output.Damage;
            output.Damage = new Damage ();
            output.Damage.Clear ();
            using (var region = damage.Within (output.Pixels))
            using (var canvas = new SKCanvas (picture)) {
                canvas.ClipRegion (region);
                _drawn = output;
                try {
                    PaintDrawn (output, canvas, cursor: true, region);
                } finally {
                    _drawn = null;
                }
            }

            Painted?.Invoke (output, damage);
        }

        /// <summary>The whole of a screen drawn afresh, to hold what was drawn in parts against. The caller owns it.</summary>
        internal SKBitmap DrawnAfresh (Output output)
        {
            var picture = NewPicture (output.Pixels);
            using var canvas = new SKCanvas (picture);
            Paint (output, canvas, cursor: true);
            return picture;
        }

        // What of a region each thing on screen is to be drawn in, bottom first: not where what is above it hides it.
        private static List<(IShown Item, SKRegion Seen)> Uncovered (List<IShown> scene, Output output, SKRegion region)
        {
            var seen = new List<(IShown, SKRegion)> ();
            for (var i = scene.Count - 1; i >= 0; i--) {
                seen.Add ((scene[i], new SKRegion (region)));
                if (scene[i] is Toplevel window)
                    foreach (var solid in window.Solid (output))
                        region.Op (solid, SKRegionOperation.Difference);
            }

            seen.Reverse ();
            return seen;
        }
    }
}
