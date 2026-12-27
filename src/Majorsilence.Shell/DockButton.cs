using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using SkiaSharp;
using Rectangle = System.Drawing.Rectangle;

namespace Majorsilence.Shell
{
    /// <summary>One open window in the panel's dock: its application's icon.</summary>
    internal sealed class DockButton : GlyphButton
    {
        private readonly Image? _picture;

        public DockButton (OpenWindow window, AppIcons.App app, Glyph glyph) : base (glyph)
        {
            Window = window;
            Application = app.Name;
            AccessibleName = app.Name.Length > 0 && app.Name != window.Title ? $"{app.Name}, {window.Title}" : window.Title;
            StyleClasses.Add ("chip");
            StyleClasses.Add ("app");
            if (glyph != Glyph.None)
                return;

            if (app.Icon is { } icon) {
                // Faded: it is open, but nowhere to be seen.
                using var faded = window.Minimized ? Fade (icon) : null;
                using var png = (faded ?? icon).Encode (SKEncodedImageFormat.Png, 100);
                _picture = Image.FromStream (new MemoryStream (png.ToArray ()));
            } else {
                var name = app.Name.Length > 0 ? app.Name : window.Title;
                Text = TaskList.Verbatim (name.Length > 0 ? name[..1].ToUpperInvariant () : "?");
            }
        }

        public OpenWindow Window { get; }

        /// <summary>The application's name, or empty if it is not known.</summary>
        public string Application { get; }

        /// <summary>It was pressed with the right button.</summary>
        public event Action? MenuWanted;

        // The button last let go on it: a press with the right one is a click to the toolkit too.
        private MouseButtons _with = MouseButtons.Left;

        protected override void OnMouseUp (MouseEventArgs e)
        {
            _with = e.Button;
            base.OnMouseUp (e);
        }

        protected override void OnClick (EventArgs e)
        {
            var with = _with;
            _with = MouseButtons.Left;
            if (with == MouseButtons.Right)
                MenuWanted?.Invoke ();
            else
                base.OnClick (e);
        }

        /// <summary>The pointer came over it, or with false left it.</summary>
        public event Action<bool>? Hover;

        private static SKBitmap Fade (SKBitmap icon)
        {
            var faded = new SKBitmap (icon.Width, icon.Height);
            using var canvas = new SKCanvas (faded);
            canvas.Clear (SKColors.Transparent);
            using var paint = new SKPaint { Color = SKColors.White.WithAlpha (110) };
            canvas.DrawBitmap (icon, 0, 0, SKSamplingOptions.Default, paint);
            return faded;
        }

        protected override void OnMouseEnter (EventArgs e)
        {
            base.OnMouseEnter (e);
            Hover?.Invoke (true);
        }

        protected override void OnMouseLeave (EventArgs e)
        {
            base.OnMouseLeave (e);
            Hover?.Invoke (false);
        }

        protected override void OnPaint (PaintEventArgs e)
        {
            base.OnPaint (e);
            if (_picture is null)
                return;

            // Painting is in the screen's own pixels. A little above the middle, over the mark of the window in use.
            var side = (int) (Math.Max (12, Math.Min (Width, Height) - 8) * Scaling);
            e.Graphics.DrawImage (_picture, new Rectangle ((ScaledWidth - side) / 2, (ScaledHeight - side) / 2 - (int) Scaling, side, side));
        }

        protected override void Dispose (bool disposing)
        {
            if (disposing)
                _picture?.Dispose ();
            base.Dispose (disposing);
        }
    }
}
