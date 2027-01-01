using Majorsilence.Shell;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>Which way from a window.</summary>
    internal enum Direction { Left, Right, Up, Down }

    // Automatic tiling: on a workspace where it is on, windows fill each screen side by side, and are laid out
    // again as they come and go. Dialogs and windows of one size float above them.
    internal sealed partial class Compositor
    {
        // One screen of one workspace, and how its room has been shared out by hand.
        private sealed class TileGroup
        {
            /// <summary>The first column's part of the whole; null for what the settings say.</summary>
            public double? Main;

            /// <summary>The columns' weights, for the layouts without a main one.</summary>
            public double[] Columns = [];

            /// <summary>As last laid out: the windows of each column.</summary>
            public Toplevel[][] Windows = [];
        }

        private readonly bool[] _tiled = new bool[WorkspaceCount];
        private readonly Dictionary<(int Workspace, Output Output), TileGroup> _groups = new ();
        // Every window that has a tile, in the order they are laid out, whatever order they were last used in.
        private readonly List<Toplevel> _tiles = new ();
        private Tiling _tiling = new ();
        // The tile being dragged by its title bar, and the place kept for it meanwhile.
        private Toplevel? _lifted;
        private SKRectI _liftedFrom;
        private SKRectI? _dropOn;

        /// <summary>How windows are tiled. Turning it on or off here does so on every workspace.</summary>
        public Tiling Tiling {
            get => _tiling;
            set {
                if (value == _tiling)
                    return;

                var before = _tiling;
                _tiling = value;
                CloseAssist ();
                if (value.On != before.On)
                    Array.Fill (_tiled, value.On);
                // What was sized by hand was sized for how it was.
                if ((value.Layout, value.Main) != (before.Layout, before.Main))
                    _groups.Clear ();
                Retile ();
            }
        }

        /// <summary>Whether a workspace lays out its windows.</summary>
        public bool IsTiling (int workspace) => _tiled[workspace];

        /// <summary>Turns tiling on or off for the workspace on screen alone.</summary>
        public void ToggleTiling ()
        {
            Seat.CancelDrag ();
            CloseAssist ();
            _tiled[Workspace] = !_tiled[Workspace];
            Retile ();
        }

        /// <summary>Lets a window out of the tiling to float over it, or takes it back in.</summary>
        public void ToggleFloating (Toplevel window)
        {
            if (!_tiled[Workspace])
                return;

            Seat.CancelDrag ();
            window.Floats = !window.Floats;
            Retile ();
        }

        /// <summary>
        /// Gives every window its tile, or takes it away. To be called whenever windows or screens have come, gone
        /// or moved; it does nothing where nothing is different.
        /// </summary>
        public void Retile ()
        {
            if (_tiles.Count == 0 && !_tiled.Contains (true))
                return;

            for (var workspace = 0; workspace < WorkspaceCount; workspace++) {
                // The one last used first, for when several are taken up at once.
                foreach (var window in _workspaces[workspace].ToArray ().Reverse ()) {
                    var wanted = _tiled[workspace] && window.CanTile;
                    // One that is put away leaves its room to the others, but knows its place for when it is back.
                    if (wanted && !window.Minimized && !_tiles.Contains (window))
                        _tiles.Add (window);
                    if (wanted)
                        continue;

                    _tiles.Remove (window);
                    window.Tile (null);
                }

                foreach (var output in _outputs)
                    Lay (workspace, output);
            }

            foreach (var gone in _groups.Keys.Where (k => !_outputs.Contains (k.Output)).ToArray ())
                _groups.Remove (gone);
            Seat.Refresh ();
            ScheduleFrame ();
        }

        private void Lay (int workspace, Output output)
        {
            var windows = _tiles.Where (w => !w.Minimized && w.Home == output && _workspaces[workspace].Contains (w)).ToArray ();
            if (windows.Length == 0) {
                _groups.GetValueOrDefault ((workspace, output))?.Windows = [];
                return;
            }

            if (!_groups.TryGetValue ((workspace, output), out var group))
                _groups[(workspace, output)] = group = new TileGroup ();

            var counts = TileGrid.Columns (_tiling.Layout, windows.Length);
            if (group.Columns.Length != counts.Length)
                group.Columns = Enumerable.Repeat (1.0, counts.Length).ToArray ();
            var main = group.Main ?? _tiling.Main / 100.0;
            double[] weights = _tiling.Layout == TileLayout.Main && counts.Length == 2 ? [main, 1 - main] : group.Columns;
            var area = output.WorkArea;
            var across = TileGrid.Divide (area.Left, area.Right, _tiling.Gap, weights);
            group.Windows = new Toplevel[counts.Length][];
            var next = 0;
            for (var c = 0; c < counts.Length; c++) {
                var column = group.Windows[c] = windows[next..(next + counts[c])];
                next += counts[c];
                var down = TileGrid.Divide (area.Top, area.Bottom, _tiling.Gap, column.Select (w => w.TileWeight).ToArray ());
                for (var r = 0; r < column.Length; r++) {
                    var place = new SKRectI (across[c].From, down[r].From, across[c].To, down[r].To);
                    if (column[r] == _lifted)
                        _liftedFrom = place;
                    else
                        column[r].Tile (place);
                }
            }
        }

        // The tiles on screen, on every monitor.
        private IEnumerable<Toplevel> TilesShown => _tiles.Where (w => !w.Minimized && w.Cell is not null && Toplevels.Contains (w));

        /// <summary>The nearest tile in a direction, on whichever screen.</summary>
        private Toplevel? Beside (Toplevel window, Direction way)
        {
            var from = window.Cell ?? window.Bounds;
            (int Away, int Shared) Seen (SKRectI to) => way switch {
                Direction.Left => (from.Left - to.Right, Overlap (from.Top, from.Bottom, to.Top, to.Bottom)),
                Direction.Right => (to.Left - from.Right, Overlap (from.Top, from.Bottom, to.Top, to.Bottom)),
                Direction.Up => (from.Top - to.Bottom, Overlap (from.Left, from.Right, to.Left, to.Right)),
                _ => (to.Top - from.Bottom, Overlap (from.Left, from.Right, to.Left, to.Right))
            };
            static int Overlap (int a, int b, int c, int d) => Math.Min (b, d) - Math.Max (a, c);

            // The nearest, and of several as near the one last used: going back leads to where one came from.
            // One that floats covers some of them, which are then told apart by their middles.
            return TilesShown.Where (w => w != window)
                .Select (w => (Window: w, Seen: Seen (w.Cell!.Value)))
                .Where (w => w.Seen.Shared > 0 && (window.Cell is null ? Beyond (w.Window.Cell!.Value) : w.Seen.Away >= 0))
                .OrderBy (w => w.Seen.Away).ThenByDescending (w => Toplevels.IndexOf (w.Window))
                .Select (w => w.Window).FirstOrDefault ();

            bool Beyond (SKRectI to) => way switch {
                Direction.Left => to.MidX < from.MidX,
                Direction.Right => to.MidX > from.MidX,
                Direction.Up => to.MidY < from.MidY,
                _ => to.MidY > from.MidY
            };
        }

        /// <summary>Gives the keyboard to the tile beside a window.</summary>
        public void FocusBeside (Toplevel window, Direction way)
        {
            if (Beside (window, way) is { } next)
                Activate (next);
        }

        /// <summary>Changes places with the tile in a direction, or goes to an empty screen there.</summary>
        public void MoveTile (Toplevel window, Direction way)
        {
            if (window.Cell is null)
                return;

            Seat.CancelDrag ();
            if (Beside (window, way) is { } other) {
                Exchange (window, other);
                return;
            }

            var at = _outputs.IndexOf (window.Home) + (way == Direction.Left ? -1 : 1);
            if (way is Direction.Left or Direction.Right && at >= 0 && at < _outputs.Count) {
                Rehome (window, _outputs[at]);
                Retile ();
            }
        }

        private void Exchange (Toplevel one, Toplevel other)
        {
            var (a, b) = (_tiles.IndexOf (one), _tiles.IndexOf (other));
            (_tiles[a], _tiles[b]) = (other, one);
            // The places keep their sizes; the windows change.
            (one.TileWeight, other.TileWeight) = (other.TileWeight, one.TileWeight);
            var (here, there) = (one.Home, other.Home);
            if (here != there) {
                Rehome (one, there);
                Rehome (other, here);
            }

            Retile ();
        }

        // On the screen it is to be tiled on, which goes by where it would float.
        private static void Rehome (Toplevel window, Output output)
            => window.MoveTo (new SKPointI (output.WorkArea.Left + CascadeStep, output.WorkArea.Top + 2 * CascadeStep));

        /// <summary>Makes a tile larger or smaller a step at a time, at its neighbours' cost.</summary>
        public void GrowTile (Toplevel window, Direction way)
        {
            const int step = 40;
            if (window.Cell is not { } cell)
                return;

            if (_groups.Values.Select (g => g.Windows).FirstOrDefault (g => g.Any (c => c.Contains (window))) is not { } columns)
                return;

            var larger = way is Direction.Right or Direction.Down;
            var across = way is Direction.Left or Direction.Right;
            // The last has its neighbour before it, and grows the other way.
            var last = across ? columns[^1].Contains (window) : columns.First (c => c.Contains (window))[^1] == window;
            var edge = across ? last ? XdgToplevelResizeEdge.Left : XdgToplevelResizeEdge.Right
                : last ? XdgToplevelResizeEdge.Top : XdgToplevelResizeEdge.Bottom;
            var by = larger == last ? -step : step;
            SizeTile (window, edge, across ? by : 0, across ? 0 : by, cell);
        }

        /// <summary>Moves the edge between tiles that an edge of this one is, or else the one opposite.</summary>
        /// <param name="window">The tile.</param>
        /// <param name="edges">Which edges are moved.</param>
        /// <param name="x">How far across since the start.</param>
        /// <param name="y">How far down since the start.</param>
        /// <param name="start">Where the tile was then.</param>
        public void SizeTile (Toplevel window, XdgToplevelResizeEdge edges, int x, int y, SKRectI start)
        {
            if (_groups.Values.FirstOrDefault (g => g.Windows.Any (c => c.Contains (window))) is not { } group)
                return;

            var bits = (uint) edges;
            bool Has (XdgToplevelResizeEdge edge) => (bits & (uint) edge) != 0;
            var column = Array.FindIndex (group.Windows, c => c.Contains (window));
            var row = Array.IndexOf (group.Windows[column], window);
            SKRectI Place (Toplevel tile) => tile.Cell ?? _liftedFrom;

            if ((Has (XdgToplevelResizeEdge.Left) || Has (XdgToplevelResizeEdge.Right)) && group.Windows.Length > 1) {
                // At the edge of the screen there is nothing to take from, so the side that has a neighbour moves.
                var right = column == 0 || Has (XdgToplevelResizeEdge.Right) && column < group.Windows.Length - 1;
                var (before, after) = right ? (column, column + 1) : (column - 1, column);
                var (a, b) = (Place (group.Windows[before][0]), Place (group.Windows[after][0]));
                var length = (right ? start.Right + x : start.Left + x - (b.Left - a.Right)) - a.Left;
                if (_tiling.Layout == TileLayout.Main) {
                    var main = group.Main ?? _tiling.Main / 100.0;
                    group.Main = TileGrid.Share ((main, a.Width), (1 - main, b.Width), length).First;
                } else {
                    (group.Columns[before], group.Columns[after]) = TileGrid.Share ((group.Columns[before], a.Width), (group.Columns[after], b.Width), length);
                }
            }

            var rows = group.Windows[column];
            if ((Has (XdgToplevelResizeEdge.Top) || Has (XdgToplevelResizeEdge.Bottom)) && rows.Length > 1) {
                var bottom = row == 0 || Has (XdgToplevelResizeEdge.Bottom) && row < rows.Length - 1;
                var (above, below) = bottom ? (window, rows[row + 1]) : (rows[row - 1], window);
                var (a, b) = (Place (above), Place (below));
                var length = (bottom ? start.Bottom + y : start.Top + y - (b.Top - a.Bottom)) - a.Top;
                (above.TileWeight, below.TileWeight) = TileGrid.Share ((above.TileWeight, a.Height), (below.TileWeight, b.Height), length);
            }

            Retile ();
        }

        /// <summary>Takes a tile out from among the others to follow the pointer; its room is kept for it.</summary>
        public void Lift (Toplevel window)
        {
            if (window.Cell is not { } cell)
                return;

            (_lifted, _liftedFrom) = (window, cell);
            window.Tile (null);
        }

        public bool IsLifted (Toplevel window) => _lifted == window;

        /// <summary>Outlines the tile that would be had by dropping the lifted one here.</summary>
        public void PreviewTile (double x, double y)
        {
            var place = TileAt (x, y)?.Cell ?? (_liftedFrom.Contains ((int) x, (int) y) ? _liftedFrom : null);
            if (place == _dropOn)
                return;

            _dropOn = place;
            ScheduleFrame ();
        }

        private Toplevel? TileAt (double x, double y) => TilesShown.FirstOrDefault (w => w.Cell!.Value.Contains ((int) x, (int) y));

        /// <summary>Puts the lifted tile down: in place of the one there, on that screen, or back.</summary>
        public void DropTile (double x, double y)
        {
            if (_lifted is not { } window)
                return;

            var onto = TileAt (x, y);
            var output = OutputAt (new SKPointI ((int) x, (int) y));
            var away = !output.WorkArea.Contains (_liftedFrom);
            // By the pointer, not by the corner of the window, which may reach onto the next screen.
            if (window.Home != output)
                Rehome (window, output);
            if (onto is not null && !away) {
                var (a, b) = (_tiles.IndexOf (window), _tiles.IndexOf (onto));
                (_tiles[a], _tiles[b]) = (onto, window);
                (window.TileWeight, onto.TileWeight) = (onto.TileWeight, window.TileWeight);
            } else if (away) {
                // From another screen it joins the others there, before the one it is dropped on.
                _tiles.Remove (window);
                _tiles.Insert (onto is null ? _tiles.Count : _tiles.IndexOf (onto), window);
                window.TileWeight = 1;
            }

            PutBack ();
        }

        /// <summary>Ends the lifting of a tile, which goes where it is in the order.</summary>
        public void PutBack ()
        {
            if (_lifted is null)
                return;

            (_lifted, _dropOn) = (null, null);
            Retile ();
        }

        // Gone, or off to another workspace, where it comes after those already there.
        private void ForgetTile (Toplevel window)
        {
            if (_lifted == window)
                (_lifted, _dropOn) = (null, null);
            _tiles.Remove (window);
            window.TileWeight = 1;
        }

        // Whether a window belongs under those that float: a tile, unless it fills the screen and is in use.
        private bool LiesUnder (Toplevel window)
        {
            if (window.Cell is null)
                return false;
            if (!window.IsMaximized && !window.IsFullscreen)
                return true;

            var used = Active;
            while (used is not null && used != window)
                used = used.Parent;
            return used is null;
        }
    }
}
