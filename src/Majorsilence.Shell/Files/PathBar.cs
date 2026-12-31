using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;
using Color = System.Drawing.Color;
using RectangleF = System.Drawing.RectangleF;

namespace Majorsilence.Shell.Files
{
    /// <summary>The folders that lead to the one shown, each of which can be gone to.</summary>
    internal sealed class PathBar : Control
    {
        private IReadOnlyList<(string Name, string Path)> _steps = [];
        private readonly List<(float Left, float Right, string Path)> _drawn = new ();
        private int _over = -1;

        public PathBar () => AccessibleName = "Path";

        public event Action<string>? Wanted;

        /// <summary>It was pressed where there is no name: the path is to be typed.</summary>
        public event Action? TypeWanted;

        /// <summary>The steps to a folder: from home for one inside it, else from the top.</summary>
        public static IReadOnlyList<(string Name, string Path)> Steps (string folder, string home)
        {
            if (folder == Places.Trash)
                return [("Trash", folder)];

            var inside = folder == home || folder.StartsWith (home + "/", StringComparison.Ordinal);
            var steps = new List<(string, string)> { inside ? ("Home", home) : ("Computer", "/") };
            var path = inside ? home : "/";
            foreach (var part in folder[(inside ? home.Length : 1)..].Split ('/', StringSplitOptions.RemoveEmptyEntries))
                steps.Add ((part, path = Path.Combine (path, part)));
            return steps;
        }

        public void Show (string folder)
        {
            _steps = Steps (folder, Places.Home);
            _over = -1;
            AccessibleName = "Path: " + folder;
            Invalidate ();
        }

        protected override void OnPaint (PaintEventArgs e)
        {
            base.OnPaint (e);
            var graphics = e.Graphics;
            var state = graphics.Save ();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var palette = Palette.Current;
            using (var ground = new SolidBrush (palette.Slate))
                Shapes.FillRounded (graphics, ground, 0, 0, Width, Height, 9);

            using var font = new Font (Font.FontFamily, 10);
            using var words = new SolidBrush (palette.Words);
            using var faint = new SolidBrush (palette.Faint);
            using var raised = new SolidBrush (palette.Raised);
            using var arrow = new Pen (palette.Faint, 1.4f);
            using var middle = new StringFormat {
                Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap, Trimming = StringTrimming.EllipsisCharacter
            };
            const float gap = 14, pad = 8;
            float Wide (string name) => MathF.Ceiling (graphics.MeasureString (name, font).Width) + 2 * pad;
            // The end of the path matters most, so what does not fit is left off the front.
            var (first, wide) = (_steps.Count - 1, 0f);
            for (var i = _steps.Count - 1; i >= 0 && (wide += Wide (_steps[i].Name) + gap) < Width - 40; i--)
                first = i;
            _drawn.Clear ();
            var x = 4f;
            if (first > 0) {
                graphics.DrawString ("…", font, faint, new RectangleF (x, 0, 20, Height), middle);
                x += 20 + gap;
            }

            for (var i = Math.Max (0, first); i < _steps.Count; i++) {
                if (i > 0) {
                    graphics.DrawLine (arrow, x - gap + 5, Height / 2f - 4, x - gap + 9, Height / 2f);
                    graphics.DrawLine (arrow, x - gap + 9, Height / 2f, x - gap + 5, Height / 2f + 4);
                }

                var width = Math.Min (Wide (_steps[i].Name), Width - x - 4);
                if (_drawn.Count == _over)
                    Shapes.FillRounded (graphics, raised, x, 4, width, Height - 8, 7);
                graphics.DrawString (TaskList.Verbatim (_steps[i].Name), font, i == _steps.Count - 1 ? words : faint, new RectangleF (x, 0, width, Height), middle);
                _drawn.Add ((x, x + width, _steps[i].Path));
                x += width + gap;
            }

            graphics.Restore (state);
        }

        protected override void OnMouseMove (MouseEventArgs e)
        {
            base.OnMouseMove (e);
            var over = _drawn.FindIndex (d => e.X >= d.Left && e.X < d.Right);
            if (over == _over)
                return;
            _over = over;
            Invalidate ();
        }

        protected override void OnMouseLeave (EventArgs e)
        {
            base.OnMouseLeave (e);
            _over = -1;
            Invalidate ();
        }

        protected override void OnMouseDown (MouseEventArgs e)
        {
            base.OnMouseDown (e);
            if (e.Button != MouseButtons.Left)
                return;
            if (_drawn.FindIndex (d => e.X >= d.Left && e.X < d.Right) is >= 0 and var hit)
                Wanted?.Invoke (_drawn[hit].Path);
            else
                TypeWanted?.Invoke ();
        }
    }
}
