using Majorsilence.Shell;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // All the workspaces at once, each a small picture of the screens with its windows where they are. A click
    // goes to a window or a workspace, and a window can be dragged from one to another, or to another screen.
    internal sealed partial class Compositor
    {
        /// <summary>The workspaces laid out, while they are up.</summary>
        public Overview? Overview { get; private set; }

        public void ToggleOverview ()
        {
            if (Overview is not null) {
                CloseOverview ();
                return;
            }

            if (IsLocked || SelectingArea)
                return;

            Seat.CancelDrag ();
            CloseAssist ();
            DismissPopups ();
            // Those with something on them, the one being used, and an empty one to start afresh on.
            var shown = Enumerable.Range (0, WorkspaceCount).Where (i => i == Workspace || WindowsOn (i).Count > 0).ToList ();
            var spare = Enumerable.Range (0, WorkspaceCount).Except (shown).FirstOrDefault (-1);
            if (spare >= 0)
                shown.Add (spare);
            shown.Sort ();
            Overview = new Overview (this, OutputAt (Seat.PointerPosition), shown);
            Seat.Refresh ();
            ScheduleFrame ();
        }

        public void CloseOverview ()
        {
            if (Overview is null)
                return;

            Overview = null;
            Seat.Refresh ();
            ScheduleFrame ();
        }
    }

    /// <summary>Where each workspace and window is drawn, and what is being done with them.</summary>
    internal sealed class Overview (Compositor compositor, Output output, IReadOnlyList<int> workspaces)
    {
        private const int Gap = 24, Margin = 40;
        // Further than this from where it was pressed, a window is being dragged rather than chosen.
        private const double Slop = 8;

        private static readonly SKTypeface typeface = SKFontManager.Default.MatchCharacter ('1') ?? SKTypeface.Default;

        private Toplevel? _held;
        private SKPoint _from, _at;
        private bool _dragged;

        /// <summary>The workspaces shown, by number from 0.</summary>
        public IReadOnlyList<int> Workspaces => workspaces;

        // The part of the desktop that has all the screens in it. They change only with the overview down.
        private readonly SKRectI _all = compositor.Outputs.Select (o => o.Bounds).Aggregate (SKRectI.Union);

        /// <summary>Where the small screens of the workspace at this place in <see cref="Workspaces"/> are, all together.</summary>
        public SKRect Screen (int index)
        {
            // As many side by side as lets them be largest: screens in a row are better put one above another.
            var (scale, columns, rows) = Enumerable.Range (1, workspaces.Count).Select (Fit).MaxBy (f => f.Scale);
            var (width, height) = (_all.Width * scale, _all.Height * scale);
            var (row, column) = (index / columns, index % columns);
            var across = Math.Min (columns, workspaces.Count - row * columns);
            var left = output.Bounds.Left + (output.Width - across * width - (across - 1) * Gap) / 2;
            var top = output.Bounds.Top + (output.Height - rows * height - (rows - 1) * Gap) / 2;
            return SKRect.Create (left + column * (width + Gap), top + row * (height + Gap), width, height);

            (float Scale, int Columns, int Rows) Fit (int columns)
            {
                var rows = (workspaces.Count + columns - 1) / columns;
                return (Math.Min ((output.Width - 2f * Margin - (columns - 1) * Gap) / columns / _all.Width,
                    (output.Height - 2f * Margin - (rows - 1) * Gap) / rows / _all.Height), columns, rows);
            }
        }

        /// <summary>Where a window on the workspace at that place is drawn.</summary>
        public SKRect Small (int index, Toplevel window) => Small (index, window.Bounds);

        /// <summary>Where one of the screens is drawn, for the workspace at that place.</summary>
        public SKRect Small (int index, Output screen) => Small (index, screen.Bounds);

        private SKRect Small (int index, SKRectI bounds)
        {
            var screen = Screen (index);
            var scale = screen.Width / _all.Width;
            return new SKRect (screen.Left + (bounds.Left - _all.Left) * scale, screen.Top + (bounds.Top - _all.Top) * scale,
                screen.Left + (bounds.Right - _all.Left) * scale, screen.Top + (bounds.Bottom - _all.Top) * scale);
        }

        public void Press (double x, double y)
        {
            _from = _at = new SKPoint ((float) x, (float) y);
            _dragged = false;
            _held = At (_at)?.Window;
        }

        public void Move (double x, double y)
        {
            _at = new SKPoint ((float) x, (float) y);
            _dragged |= _held is not null && SKPoint.Distance (_from, _at) > Slop;
            compositor.ScheduleFrame ();
        }

        public void Release ()
        {
            var (held, dragged) = (_held, _dragged);
            (_held, _dragged) = (null, false);
            var over = At (_at);
            if (held is not null && dragged) {
                if (over is { } onto) {
                    compositor.MoveToWorkspace (held, onto.Workspace);
                    compositor.MoveToOutput (held, onto.Screen);
                }

                compositor.ScheduleFrame ();
                return;
            }

            // Pressed on one thing and let go on another chooses neither.
            if (At (_from) is { } pressed && over is { } chosen && pressed.Workspace == chosen.Workspace) {
                compositor.CloseOverview ();
                compositor.SwitchWorkspace (chosen.Workspace);
                if (held is not null && held == chosen.Window)
                    compositor.Activate (held);
            } else if (over is null && At (_from) is null) {
                compositor.CloseOverview ();
            }
        }

        // The workspace and screen at a point, and the window there if the point is on one; top window first.
        private (int Workspace, Output Screen, Toplevel? Window)? At (SKPoint point)
        {
            for (var i = 0; i < workspaces.Count; i++) {
                if (!Screen (i).Contains (point))
                    continue;

                var window = compositor.WindowsOn (workspaces[i]).LastOrDefault (w => !w.Minimized && Small (i, w).Contains (point));
                var (screen, scale) = (Screen (i), _all.Width / Screen (i).Width);
                var on = compositor.OutputAt (new SKPointI (
                    _all.Left + (int) ((point.X - screen.Left) * scale), _all.Top + (int) ((point.Y - screen.Top) * scale)));
                return (workspaces[i], on, window);
            }

            return null;
        }

        public void Draw (SKCanvas canvas)
        {
            var over = At (_at);
            using var paint = new SKPaint { Color = Palette.Current.Ink.ToSk (), IsAntialias = true };
            canvas.DrawRect (output.Bounds, paint);
            for (var i = 0; i < workspaces.Count; i++) {
                var screen = Screen (i);
                paint.Color = Palette.Current.Bar.ToSk ();
                using var screens = new SKPathBuilder ();
                foreach (var each in compositor.Outputs) {
                    var part = Small (i, each);
                    // A line of what is behind between one and the next.
                    if (each.Bounds.Right < _all.Right)
                        part.Right -= 2;
                    canvas.DrawRoundRect (part, 8, 8, paint);
                    screens.AddRect (part);
                }

                canvas.Save ();
                using var inside = screens.Detach ();
                canvas.ClipPath (inside);
                canvas.Translate (screen.Left, screen.Top);
                canvas.Scale (screen.Width / _all.Width);
                canvas.Translate (-_all.Left, -_all.Top);
                foreach (var window in compositor.WindowsOn (workspaces[i]))
                    if (!window.Minimized && !(_dragged && window == _held))
                        window.Draw (canvas);
                canvas.Restore ();

                paint.Color = Palette.Current.Words.ToSk ();
                FallbackText.Draw (canvas, (workspaces[i] + 1).ToString (System.Globalization.CultureInfo.CurrentCulture),
                    screen.Left + 8, screen.Top + 18, typeface, 14, paint);
                // The one in use is marked, or while dragging the one it would be dropped on.
                if (_dragged ? over?.Workspace == workspaces[i] : workspaces[i] == compositor.Workspace) {
                    using var edge = new SKPaint { Color = Palette.Current.Mark.ToSk (), IsStroke = true, StrokeWidth = 3, IsAntialias = true };
                    canvas.DrawRoundRect (_dragged ? Small (i, over!.Value.Screen) : screen, 8, 8, edge);
                }
            }

            if (!_dragged || _held is not { } held)
                return;

            // Carried under the pointer.
            var small = Screen (0).Width / _all.Width;
            canvas.Save ();
            canvas.Translate (_at.X - held.Bounds.Width * small / 2, _at.Y - held.Bounds.Height * small / 2);
            canvas.Scale (small);
            canvas.Translate (-held.Bounds.Left, -held.Bounds.Top);
            held.Draw (canvas);
            canvas.Restore ();
        }
    }
}
