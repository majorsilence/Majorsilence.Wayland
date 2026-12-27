using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell
{
    /// <summary>A level from 0 to 100 that is dragged along a rounded track.</summary>
    internal sealed class Slider : Panel
    {
        private const int Knob = 14, Track = 6;

        private int _value;

        public int Value {
            get => _value;
            set {
                value = Math.Clamp (value, 0, 100);
                if (value == _value)
                    return;

                _value = value;
                Invalidate ();
                ValueChanged?.Invoke ();
            }
        }

        /// <summary>The pointer has hold of it.</summary>
        public bool Dragging { get; private set; }

        public event Action? ValueChanged;

        protected override void OnMouseDown (MouseEventArgs e)
        {
            base.OnMouseDown (e);
            if (e.Button != MouseButtons.Left)
                return;

            Dragging = true;
            Follow (e.Location.X);
        }

        protected override void OnMouseMove (MouseEventArgs e)
        {
            base.OnMouseMove (e);
            if (Dragging)
                Follow (e.Location.X);
        }

        protected override void OnMouseUp (MouseEventArgs e)
        {
            base.OnMouseUp (e);
            Dragging = false;
        }

        protected override void OnMouseWheel (MouseEventArgs e)
        {
            base.OnMouseWheel (e);
            if (e.Delta != 0)
                Value += 5 * Math.Sign (e.Delta);
        }

        private void Follow (int x) => Value = (int) Math.Round ((x - Knob / 2.0) * 100 / Math.Max (1, Width - Knob));

        protected override void OnPaint (PaintEventArgs e)
        {
            base.OnPaint (e);
            var graphics = e.Graphics;
            var state = graphics.Save ();
            // Painting is in the screen's own pixels; this draws in the desktop's.
            graphics.ScaleTransform ((float) Scaling, (float) Scaling);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            var at = Knob / 2f + (Width - Knob) * _value / 100f;
            var top = (Height - Track) / 2f;
            using var rest = new SolidBrush (Color.FromArgb (0x2a, 0x33, 0x45));
            using var filled = new SolidBrush (Color.FromArgb (0x6f, 0xd3, 0xc1));
            using var knob = new SolidBrush (Color.FromArgb (0xee, 0xf2, 0xf8));
            Shapes.FillRounded (graphics, rest, 0, top, Width, Track, Track / 2f);
            Shapes.FillRounded (graphics, filled, 0, top, at, Track, Track / 2f);
            graphics.FillEllipse (knob, at - Knob / 2f, (Height - Knob) / 2f, Knob, Knob);
            graphics.Restore (state);
        }
    }
}
