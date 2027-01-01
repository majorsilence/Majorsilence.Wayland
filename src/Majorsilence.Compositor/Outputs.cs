using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // The screens, side by side from left to right.
    internal sealed partial class Compositor
    {
        private readonly List<Output> _outputs = new ();

        public IReadOnlyList<Output> Outputs => _outputs;

        /// <summary>
        /// The main screen, at the left: where panels are, unless they say.
        /// </summary>
        public Output PrimaryOutput => _outputs[0];

        /// <summary>The screen a point is on, or the nearest to one that is on none.</summary>
        public Output OutputAt (SKPointI point) => _outputs[Nearest (_outputs.Select (o => o.Bounds).ToList (), point)];

        /// <summary>
        /// Where the pointer ends up when sent to a point: there, if that is on a screen, and otherwise at the edge
        /// of the one it is on.
        /// </summary>
        public (double X, double Y) Confine (double x, double y)
        {
            var bounds = (_outputs.Find (o => x >= o.Bounds.Left && x < o.Bounds.Right && y >= o.Bounds.Top && y < o.Bounds.Bottom)
                ?? OutputAt (Seat.PointerPosition)).Bounds;
            return (Math.Clamp (x, bounds.Left, bounds.Right - 1), Math.Clamp (y, bounds.Top, bounds.Bottom - 1));
        }

        /// <summary>Another screen.</summary>
        /// <param name="name">The connector's name.</param>
        /// <param name="width">Its width, in logical units.</param>
        /// <param name="height">Its height, in logical units.</param>
        /// <param name="scale">Pixels to a logical unit.</param>
        /// <param name="refresh">Frames a second.</param>
        /// <param name="pixels">The monitor's mode, where there is one.</param>
        /// <param name="at">How many of the others it is to the right of; by default all.</param>
        public Output AddOutput (string name, int width, int height, double scale = 1, int refresh = 60, SKSizeI? pixels = null, int? at = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero (width);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero (height);
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero (scale);
            var output = new Output (width, height, scale, pixels ?? PixelsFor (width, height, scale));
            output.Describe (name, refresh);
            // In its place before anyone hears of it.
            ChangeOutputs (() => _outputs.Insert (at ?? _outputs.Count, output));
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
            output.DropPicture ();
            // What was on its way there will not be seen.
            foreach (var feedback in output.InFlight)
                if (!feedback.IsDestroyed && !feedback.Client.IsDisconnected)
                    feedback.Discarded ();
            output.InFlight.Clear ();
            // After what was on it has left, which is said with the objects clients have for it.
            output.Global?.Remove ();
            Server.Flush ();
        }

        /// <summary>Puts the screens in another order, from left to right. Windows go with the screen they are on.</summary>
        public void Reorder (IReadOnlyList<Output> order)
        {
            if (order.SequenceEqual (_outputs) || order.Count != _outputs.Count || !order.All (_outputs.Contains))
                return;

            ChangeOutputs (() => {
                _outputs.Clear ();
                _outputs.AddRange (order);
            });
        }

        // Offers a screen to clients.
        private void Offer (Output output)
        {
            output.UnitsFor = client => client == XWaylandClient ? XUnits : 1;
            output.Global = Server.CreateGlobal<WlOutput> (4, resource => {
                output.Bind (resource);
                foreach (var surface in _surfaces)
                    if (surface.Outputs.Contains (output) && surface.Resource.Client == resource.Client)
                        surface.Resource.Enter (resource);
            });
        }

        /// <summary>The screen a client's object stands for; null if that has gone.</summary>
        public Output? Find (WlOutput? resource) => resource is null ? null : _outputs.Find (o => o.Owns (resource));

        // One for a screen that has since gone is left without a word, as the protocol has it.
        private void BindExtendedOutputs (ZxdgOutputManagerV1 manager)
            => manager.GetXdgOutput += (extended, resource) => Find (resource)?.Extend (extended, resource);

        // Makes a change to the screens, and brings everything on them along: a window keeps its place on its screen,
        // wherever that now is.
        private void ChangeOutputs (Action change)
        {
            // Laid out for the screens as they were.
            CloseOverview ();
            CloseSwitcher ();
            var units = XUnits;
            var sizes = _outputs.ToDictionary (o => o, o => (o.Bounds.Size, o.Pixels));
            // With those not shown yet, whose place is already chosen.
            var windows = AllToplevels.Union (_windows.Values).Select (w => (Window: w, w.Home, Was: w.Home.Location)).ToList ();
            change ();

            var x = 0;
            foreach (var output in _outputs) {
                output.MoveTo (new SKPointI (x, 0));
                x += output.Width;
            }

            foreach (var (window, home, was) in windows) {
                var now = _outputs.Contains (home) ? home : PrimaryOutput;
                window.MoveWith (now, now.Location - was);
            }

            foreach (var surface in _lock?.Surfaces.ToArray () ?? []) {
                if (!_outputs.Contains (surface.Output))
                    surface.Gone ();
                else if ((surface.Output.Bounds.Size, surface.Output.Pixels) != sizes[surface.Output])
                    surface.Configure ();
            }

            foreach (var layer in _layers.Where (l => !_outputs.Contains (l.Output)).ToArray ())
                layer.Close ();

            _wallpaper?.KeepOnly (_outputs.Select (o => (o.Pixels, o.Scale)));
            Arrange ();
            // Menus were placed for the screens as they were; windows are brought back within reach.
            DismissPopups ();
            foreach (var (window, home, _) in windows)
                window.OutputChanged (moved: !_outputs.Contains (home));
            Retile ();
            RescaleX11 (units);
            // Now, so that there is a picture of the new size to show.
            _frame.Stop ();
            Present ();
            Server.Flush ();
        }

        /// <summary>Takes a window to the same place on another screen, as far as it has room there.</summary>
        public void MoveToOutput (Toplevel window, Output output)
        {
            var home = window.Home;
            if (home == output)
                return;

            window.MoveWith (output, output.Location - home.Location);
            window.OutputChanged (moved: true);
            Retile ();
            Seat.Refresh ();
            ScheduleFrame ();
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
