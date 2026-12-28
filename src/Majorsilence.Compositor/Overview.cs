using Majorsilence.Shell;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // All the workspaces at once, each a small picture of the screen with its windows where they are. A click
    // goes to a window or a workspace, and a window can be dragged from one to another.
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
            Overview = new Overview (this, shown);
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
    internal sealed class Overview (Compositor compositor, IReadOnlyList<int> workspaces)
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

        /// <summary>Where the small screen of the workspace at this place in <see cref="Workspaces"/> is.</summary>
        public SKRect Screen (int index)
        {
            var output = compositor.PrimaryOutput;
            var columns = (int) Math.Ceiling (Math.Sqrt (workspaces.Count));
            var rows = (workspaces.Count + columns - 1) / columns;
            var scale = Math.Min ((output.Width - 2f * Margin - (columns - 1) * Gap) / columns / output.Width,
                (output.Height - 2f * Margin - (rows - 1) * Gap) / rows / output.Height);
            var (width, height) = (output.Width * scale, output.Height * scale);
            var (row, column) = (index / columns, index % columns);
            var across = Math.Min (columns, workspaces.Count - row * columns);
            var left = (output.Width - across * width - (across - 1) * Gap) / 2;
            var top = (output.Height - rows * height - (rows - 1) * Gap) / 2;
            return SKRect.Create (left + column * (width + Gap), top + row * (height + Gap), width, height);
        }

        /// <summary>Where a window on the workspace at that place is drawn.</summary>
        public SKRect Small (int index, Toplevel window)
        {
            var (screen, bounds) = (Screen (index), window.Bounds);
            var scale = screen.Width / compositor.PrimaryOutput.Width;
            return new SKRect (screen.Left + bounds.Left * scale, screen.Top + bounds.Top * scale,
                screen.Left + bounds.Right * scale, screen.Top + bounds.Bottom * scale);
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
                if (over is { } onto)
                    compositor.MoveToWorkspace (held, onto.Workspace);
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

        // The workspace at a point, and the window there if the point is on one; top window first.
        private (int Workspace, Toplevel? Window)? At (SKPoint point)
        {
            for (var i = 0; i < workspaces.Count; i++) {
                if (!Screen (i).Contains (point))
                    continue;

                var window = compositor.WindowsOn (workspaces[i]).LastOrDefault (w => !w.Minimized && Small (i, w).Contains (point));
                return (workspaces[i], window);
            }

            return null;
        }

        public void Draw (SKCanvas canvas)
        {
            var output = compositor.PrimaryOutput;
            var over = At (_at);
            using var paint = new SKPaint { Color = Palette.Current.Ink.ToSk (), IsAntialias = true };
            canvas.DrawRect (0, 0, output.Width, output.Height, paint);
            for (var i = 0; i < workspaces.Count; i++) {
                var screen = Screen (i);
                var scale = screen.Width / output.Width;
                paint.Color = Palette.Current.Bar.ToSk ();
                canvas.DrawRoundRect (screen, 8, 8, paint);

                canvas.Save ();
                canvas.ClipRect (screen);
                canvas.Translate (screen.Left, screen.Top);
                canvas.Scale (scale);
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
                    canvas.DrawRoundRect (screen, 8, 8, edge);
                }
            }

            if (!_dragged || _held is not { } held)
                return;

            // Carried under the pointer.
            var small = Screen (0).Width / output.Width;
            canvas.Save ();
            canvas.Translate (_at.X - held.Bounds.Width * small / 2, _at.Y - held.Bounds.Height * small / 2);
            canvas.Scale (small);
            canvas.Translate (-held.Bounds.Left, -held.Bounds.Top);
            held.Draw (canvas);
            canvas.Restore ();
        }
    }
}
