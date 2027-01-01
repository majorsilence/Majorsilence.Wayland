using System.Globalization;
using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using Majorsilence.Forms.Drawing.Drawing2D;
using Color = System.Drawing.Color;
using Rectangle = System.Drawing.Rectangle;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>A colour as it is picked: how far round the rainbow, how strong and how bright, the last two from 0 to 1.</summary>
    /// <param name="Hue">In degrees, from 0 to 360.</param>
    internal readonly record struct Hsv (float Hue, float Strength, float Brightness)
    {
        public static Hsv From (Color colour)
        {
            float high = Math.Max (colour.R, Math.Max (colour.G, colour.B)), low = Math.Min (colour.R, Math.Min (colour.G, colour.B));
            return new Hsv (colour.GetHue (), high == 0 ? 0 : (high - low) / high, high / 255);
        }

        public Color ToColor ()
        {
            var (hue, strength, brightness) = (Hue, Strength, Brightness);
            int Part (int n)
            {
                var k = (n + hue / 60) % 6;
                return (int) MathF.Round (255 * brightness * (1 - strength * Math.Clamp (Math.Min (k, 4 - k), 0, 1)));
            }

            return Color.FromArgb (Part (5), Part (3), Part (1));
        }
    }

    /// <summary>Picks any colour: from a square of every strength and brightness, a bar of hues, or by its number.</summary>
    internal sealed class ColourWindow : Form
    {
        private const int Across = 340, Pad = 20, Tall = 180, Bar = 22;

        private readonly Action<Color> _then;
        private readonly Shade _shade = new ();
        private readonly Rainbow _rainbow = new ();
        private readonly Panel _sample = new ();
        private Hsv _colour;
        private bool _typing;

        /// <param name="then">Given the colour once it is settled on.</param>
        public ColourWindow (Color start, Action<Color> then)
        {
            _then = then;
            Text = "Choose a colour";
            KeyPreview = true;
            _shade.SetBounds (Pad, Pad, Across - 2 * Pad, Tall);
            _shade.Picked += (strength, brightness) => Colour = _colour with { Strength = strength, Brightness = brightness };
            _rainbow.SetBounds (Pad, Pad + Tall + 12, Across - 2 * Pad, Bar);
            _rainbow.Picked += hue => Colour = _colour with { Hue = hue };
            var top = Pad + Tall + Bar + 26;
            _sample.SetBounds (Pad, top, 36, 36);
            Number = new TextBox { AccessibleName = "The colour's number, such as #3584e4", Padding = new Padding (10, 0, 10, 0) };
            Number.SetBounds (Pad + 48, top, 120, 36);
            Number.TextChanged += (_, _) => {
                if (_typing || Accent.ParseColour (Number.Text.Trim ()) is not { } typed)
                    return;
                // What is being typed is left as it is.
                _typing = true;
                Colour = Hsv.From (typed);
                _typing = false;
            };
            var hint = new Label { Text = "Adjusted where it would be hard to see." };
            hint.StyleClasses.Add ("muted");
            hint.SetBounds (Pad, top + 42, Across - 2 * Pad, 22);
            top += 76;
            Use = new Button { Text = "Use it" };
            Use.StyleClasses.Add ("primary");
            Use.SetBounds (Across - Pad - 110, top, 110, 34);
            Use.Click += (_, _) => Finish ();
            Cancel = new Button { Text = "Cancel" };
            Cancel.StyleClasses.Add ("action");
            Cancel.SetBounds (Across - Pad - 218, top, 100, 34);
            Cancel.Click += (_, _) => Close ();
            foreach (var control in (Control[]) [_shade, _rainbow, _sample, Number, hint, Use, Cancel])
                Controls.Add (control);
            ClientSize = new Size (Across, top + 34 + Pad);
            Shown += (_, _) => Number.Focus ();
            KeyDown += (_, e) => {
                if (e.KeyCode == Keys.Escape)
                    Close ();
                else if (e.KeyCode == Keys.Enter && !Cancel.Focused)
                    Finish ();
                else
                    return;
                e.Handled = e.SuppressKeyPress = true;
            };
            Colour = Hsv.From (start);
        }

        public Hsv Colour {
            get => _colour;
            set {
                _colour = value;
                var plain = value.ToColor ();
                _shade.Show (value);
                _rainbow.Show (value.Hue);
                _sample.BackColor = plain;
                if (_typing)
                    return;
                _typing = true;
                Number.Text = Accent.Number (plain);
                _typing = false;
            }
        }

        public TextBox Number { get; }

        public Button Use { get; }

        public Button Cancel { get; }

        private void Finish ()
        {
            var colour = _colour.ToColor ();
            Close ();
            _then (colour);
        }

        // Something that is pressed or dragged on, or moved with the arrows.
        private abstract class Field : Control
        {
            private bool _held;

            protected Field () => TabStop = true;

            protected abstract void At (float x, float y);

            protected abstract void Step (int x, int y);

            protected override void OnMouseDown (MouseEventArgs e)
            {
                base.OnMouseDown (e);
                if (e.Button != MouseButtons.Left)
                    return;
                _held = true;
                Follow (e);
            }

            protected override void OnMouseMove (MouseEventArgs e)
            {
                base.OnMouseMove (e);
                if (_held)
                    Follow (e);
            }

            protected override void OnMouseUp (MouseEventArgs e)
            {
                base.OnMouseUp (e);
                _held = false;
            }

            private void Follow (MouseEventArgs e)
                => At (Math.Clamp (e.X / (float) Math.Max (1, Width - 1), 0, 1), Math.Clamp (e.Y / (float) Math.Max (1, Height - 1), 0, 1));

            protected override bool IsInputKey (Keys keyData) => (keyData & Keys.KeyCode) is Keys.Up or Keys.Down or Keys.Left or Keys.Right;

            protected override void OnKeyDown (KeyEventArgs e)
            {
                base.OnKeyDown (e);
                var (x, y) = e.KeyCode switch { Keys.Left => (-1, 0), Keys.Right => (1, 0), Keys.Up => (0, -1), Keys.Down => (0, 1), _ => (0, 0) };
                if ((x, y) == (0, 0))
                    return;
                Step (x, y);
                e.Handled = true;
            }

            protected override void OnPaint (PaintEventArgs e)
            {
                base.OnPaint (e);
                var state = e.Graphics.Save ();
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Draw (e.Graphics);
                e.Graphics.Restore (state);
            }

            protected abstract void Draw (Graphics graphics);

            // Seen on any colour: white with black round it.
            protected static void Ring (Graphics graphics, float x, float y)
            {
                using var dark = new Pen (Color.FromArgb (160, 0, 0, 0), 4);
                using var light = new Pen (Color.White, 2);
                graphics.DrawEllipse (dark, x - 7, y - 7, 14, 14);
                graphics.DrawEllipse (light, x - 7, y - 7, 14, 14);
            }
        }

        // Stronger to the right, and brighter to the top.
        private sealed class Shade : Field
        {
            private Hsv _shown;

            public event Action<float, float>? Picked;

            public void Show (Hsv colour)
            {
                _shown = colour;
                AccessibleName = string.Create (CultureInfo.CurrentCulture, $"Strength {colour.Strength * 100:0}%, brightness {colour.Brightness * 100:0}%");
                Invalidate ();
            }

            protected override void At (float x, float y) => Picked?.Invoke (x, 1 - y);

            protected override void Step (int x, int y)
                => Picked?.Invoke (Math.Clamp (_shown.Strength + x * 0.02f, 0, 1), Math.Clamp (_shown.Brightness - y * 0.02f, 0, 1));

            protected override void Draw (Graphics graphics)
            {
                var all = new Rectangle (0, 0, Width, Height);
                using (var hue = new SolidBrush (new Hsv (_shown.Hue, 1, 1).ToColor ()))
                    graphics.FillRectangle (hue, all);
                using (var paler = new LinearGradientBrush (all, Color.White, Color.FromArgb (0, 255, 255, 255), LinearGradientMode.Horizontal))
                    graphics.FillRectangle (paler, all);
                using (var darker = new LinearGradientBrush (all, Color.FromArgb (0, 0, 0, 0), Color.Black, LinearGradientMode.Vertical))
                    graphics.FillRectangle (darker, all);
                Ring (graphics, Math.Clamp (_shown.Strength * Width, 8, Width - 8), Math.Clamp ((1 - _shown.Brightness) * Height, 8, Height - 8));
            }
        }

        private sealed class Rainbow : Field
        {
            private float _hue;

            public event Action<float>? Picked;

            public void Show (float hue)
            {
                _hue = hue;
                AccessibleName = string.Create (CultureInfo.CurrentCulture, $"Hue {hue:0} degrees");
                Invalidate ();
            }

            protected override void At (float x, float y) => Picked?.Invoke (x * 359);

            protected override void Step (int x, int y) => Picked?.Invoke ((_hue + (x - y) * 3 + 360) % 360);

            protected override void Draw (Graphics graphics)
            {
                // From each of the six plain colours to the next.
                for (var i = 0; i < 6; i++) {
                    var (left, right) = (i * Width / 6, (i + 1) * Width / 6);
                    var part = new Rectangle (left, 0, right - left, Height);
                    using var blend = new LinearGradientBrush (part, new Hsv (i * 60, 1, 1).ToColor (), new Hsv ((i + 1) * 60 % 360, 1, 1).ToColor (), LinearGradientMode.Horizontal);
                    graphics.FillRectangle (blend, part);
                }

                Ring (graphics, Math.Clamp (_hue / 360 * Width, 8, Width - 8), Height / 2f);
            }
        }
    }
}
