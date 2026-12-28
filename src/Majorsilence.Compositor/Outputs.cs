using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // The screens, side by side from left to right in the order they came. Only the first is drawn so far.
    internal sealed partial class Compositor
    {
        private readonly List<Output> _outputs = new ();

        public IReadOnlyList<Output> Outputs => _outputs;

        /// <summary>
        /// The screen for what is not yet placed by screen: panels, the lock screen, the overlays, the picture
        /// and what captures it.
        /// </summary>
        public Output PrimaryOutput => _outputs[0];

        /// <summary>The screen a point is on, or the nearest to one that is on none.</summary>
        public Output OutputAt (SKPointI point) => _outputs[Nearest (_outputs.Select (o => o.Bounds).ToList (), point)];

        /// <summary>Another screen, to the right of the others.</summary>
        /// <param name="name">The connector's name.</param>
        /// <param name="width">Its width, in logical units.</param>
        /// <param name="height">Its height, in logical units.</param>
        /// <param name="scale">Pixels to a logical unit.</param>
        /// <param name="refresh">Frames a second.</param>
        /// <param name="pixels">The monitor's mode, where there is one.</param>
        public Output AddOutput (string name, int width, int height, double scale = 1, int refresh = 60, SKSizeI? pixels = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero (width);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero (height);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero (scale);
            var output = new Output (width, height, scale, pixels ?? PixelsFor (width, height, scale));
            output.Describe (name, refresh);
            // In its place before anyone hears of it.
            ChangeOutputs (() => _outputs.Add (output));
            Offer (output);
            Server.Flush ();
            return output;
        }

        /// <summary>A screen has gone. Its windows go to the first of those left; the last one cannot go.</summary>
        public void RemoveOutput (Output output)
        {
            if (!_outputs.Contains (output))
                return;
            if (_outputs.Count == 1)
                throw new InvalidOperationException ("There must be a screen.");

            ChangeOutputs (() => _outputs.Remove (output));
            // After what was on it has left, which is said with the objects clients have for it.
            output.Global?.Remove ();
            Server.Flush ();
        }

        // Offers a screen to clients.
        private void Offer (Output output)
        {
            output.InPixels = client => client == XWaylandClient && XUnits != 1;
            output.Global = Server.CreateGlobal<WlOutput> (4, resource => {
                output.Bind (resource);
                foreach (var surface in _surfaces)
                    if (surface.Outputs.Contains (output) && surface.Resource.Client == resource.Client)
                        surface.Resource.Enter (resource);
            });
        }

        // One for a screen that has since gone is left without a word, as the protocol has it.
        private void BindExtendedOutputs (ZxdgOutputManagerV1 manager)
            => manager.GetXdgOutput += (extended, resource) => _outputs.Find (o => o.Owns (resource))?.Extend (extended, resource);

        // Makes a change to the screens, and brings everything on them along: a window keeps its place on its screen,
        // wherever that now is.
        private void ChangeOutputs (Action change)
        {
            var (first, size, pixels, units) = (PrimaryOutput, PrimaryOutput.Bounds.Size, PrimaryOutput.Pixels, XUnits);
            // With those not shown yet, whose place is already chosen.
            var windows = AllToplevels.Union (_windows.Values).Select (w => (Window: w, w.Home, Was: w.Home.Location)).ToList ();
            change ();

            var x = 0;
            foreach (var output in _outputs) {
                output.MoveTo (new SKPointI (x, 0));
                x += output.Width;
                // Panels are on the first, whose room Arrange works out.
                if (output != PrimaryOutput)
                    output.WorkArea = output.Bounds;
            }

            foreach (var (window, home, was) in windows) {
                var now = _outputs.Contains (home) ? home : PrimaryOutput;
                window.MoveWith (now, now.Location - was);
            }

            if (PrimaryOutput != first || PrimaryOutput.Bounds.Size != size || PrimaryOutput.Pixels != pixels) {
                _picture?.Dispose ();
                (_picture, _stale) = (null, true);
                foreach (var surface in _lock?.Surfaces ?? [])
                    surface.Configure ();
            }

            Arrange ();
            // Menus were placed for the screens as they were; windows are brought back within reach.
            DismissPopups ();
            foreach (var (window, home, _) in windows)
                window.OutputChanged (moved: !_outputs.Contains (home));
            RescaleX11 (units);
            // Now, so that there is a picture of the new size to show.
            _frame.Stop ();
            Present ();
            Server.Flush ();
        }

        // Where a surface is on the desktop: for a window, without the shadow it may draw around itself.
        private SKRectI AreaOf (Surface surface)
        {
            if (surface.Role is IWindowRole { Window: { } window })
                return SKRectI.Create (window.Position, window.Geometry.Size);
            if (surface.Role is DragIcon icon)
                return SKRectI.Create (Seat.PointerPosition + icon.Offset, surface.Size);
            return SKRectI.Create (OriginOf (surface), surface.Size);
        }

        /// <summary>The screens a surface is on, in part at least; the nearest if it is off them all.</summary>
        public List<Output> OutputsUnder (Surface surface)
        {
            if (_outputs.Count == 1)
                return [PrimaryOutput];

            var area = AreaOf (surface);
            var under = _outputs.FindAll (o => o.Bounds.IntersectsWith (area));
            return under.Count > 0 ? under : [OutputAt (area.Location)];
        }

        /// <summary>Which of the areas a point is in, or else is closest to.</summary>
        internal static int Nearest (IReadOnlyList<SKRectI> areas, SKPointI point)
        {
            var (best, away) = (0, long.MaxValue);
            for (var i = 0; i < areas.Count; i++) {
                var area = areas[i];
                // Its right and bottom edges are the next screen's left and top.
                long dx = Math.Max (Math.Max (area.Left - point.X, point.X - (area.Right - 1)), 0);
                long dy = Math.Max (Math.Max (area.Top - point.Y, point.Y - (area.Bottom - 1)), 0);
                if (dx * dx + dy * dy < away)
                    (best, away) = (i, dx * dx + dy * dy);
            }

            return best;
        }
    }
}
