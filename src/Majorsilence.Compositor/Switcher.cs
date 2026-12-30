using Majorsilence.Shell;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // Alt+Tab, or Super+Tab: the windows side by side while the key is held, and the chosen one brought up
    // when it is let go.
    internal sealed partial class Compositor
    {
        /// <summary>The windows being chosen between, while they are up.</summary>
        public Switcher? Switcher { get; private set; }

        /// <summary>
        /// Moves the choice on, or with a negative number back, putting the windows up if they are not. The one
        /// being used comes first and the one after it is chosen.
        /// </summary>
        public void StepSwitcher (int direction)
        {
            if (Switcher is null) {
                if (Toplevels.Count == 0)
                    return;

                CloseAssist ();
                var windows = Enumerable.Reverse (Toplevels).ToList ();
                Switcher = new Switcher (OutputAt (Seat.PointerPosition), windows, Active is { } active ? windows.IndexOf (active) : -1);
                Seat.Refresh ();
            }

            Switcher.Step (direction);
            ScheduleFrame ();
        }

        /// <summary>Takes the windows down, bringing up <paramref name="chosen"/> if there is one.</summary>
        public void CloseSwitcher (Toplevel? chosen = null)
        {
            if (Switcher is null)
                return;

            Switcher = null;
            if (chosen is not null)
                Activate (chosen);
            Seat.Refresh ();
            ScheduleFrame ();
        }
    }

    /// <summary>The cards of the windows, in the middle of the screen the pointer is on.</summary>
    internal sealed class Switcher (Output output, IReadOnlyList<Toplevel> windows, int start)
    {
        private const int Gap = 14, CardWidth = 220, CardHeight = 170, Margin = 40;

        private int _selected = start;

        public IReadOnlyList<Toplevel> Windows => windows;

        public Toplevel Selected => windows[Math.Max (0, _selected)];

        public void Step (int direction)
        {
            // With none chosen yet, the first step is to the first.
            var from = _selected < 0 && direction < 0 ? 0 : _selected;
            _selected = ((from + direction) % windows.Count + windows.Count) % windows.Count;
        }

        /// <summary>Where each window is shown, in the order of <see cref="Windows"/>.</summary>
        public SKRectI Card (int index)
        {
            var columns = Math.Clamp ((output.Width - 2 * Margin + Gap) / (CardWidth + Gap), 1, windows.Count);
            var rows = (windows.Count + columns - 1) / columns;
            // Smaller, where there are too many to be shown at their usual size.
            var width = Math.Max (1, Math.Min (CardWidth, (output.Width - 2 * Margin - (columns - 1) * Gap) / columns));
            var height = Math.Max (1, Math.Min (CardHeight, (output.Height - 2 * Margin - (rows - 1) * Gap) / rows));
            var (row, column) = (index / columns, index % columns);
            // A last row that is not full is centred like the rest.
            var across = Math.Min (columns, windows.Count - row * columns);
            var left = output.Bounds.Left + (output.Width - across * width - (across - 1) * Gap) / 2;
            var top = output.Bounds.Top + (output.Height - rows * height - (rows - 1) * Gap) / 2;
            return SKRectI.Create (left + column * (width + Gap), top + row * (height + Gap), width, height);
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
            var behind = Card (0);
            for (var i = 1; i < windows.Count; i++)
                behind.Union (Card (i));
            behind.Inflate (Gap, Gap);
            using var paint = new SKPaint { Color = Palette.Current.Ink.ToSk ().WithAlpha (0xe0), IsAntialias = true };
            canvas.DrawRoundRect (behind.Left, behind.Top, behind.Width, behind.Height, 16, 16, paint);
            for (var i = 0; i < windows.Count; i++) {
                var card = Card (i);
                WindowCard.Draw (canvas, windows[i], card);
                if (i != Math.Max (0, _selected))
                    continue;

                using var edge = new SKPaint { Color = Palette.Current.Mark.ToSk (), IsStroke = true, StrokeWidth = 3, IsAntialias = true };
                canvas.DrawRoundRect (card.Left, card.Top, card.Width, card.Height, 10, 10, edge);
            }
        }
    }
}
