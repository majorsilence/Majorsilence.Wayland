using Majorsilence.Forms;
using Majorsilence.Forms.Drawing;
using SkiaSharp;
using Rectangle = System.Drawing.Rectangle;

namespace Majorsilence.Shell
{
    /// <summary>The panel's row of tray icons.</summary>
    internal sealed class TrayArea : Panel
    {
        public const int Item = 26, Gap = 4;

        private readonly ITray _tray;

        private readonly bool _column;

        public TrayArea (ITray tray, bool column = false) => (_tray, _column) = (tray, column);

        /// <summary>The buttons, left to right.</summary>
        public List<TrayButton> Buttons { get; } = new ();

        /// <summary>How wide it is for what is in it.</summary>
        public int Wanted => Buttons.Count * (Item + Gap);

        /// <summary>A button was pressed with the mouse.</summary>
        public event Action<TrayButton, MouseButtons>? Pressed;

        /// <summary>Makes the buttons match what the tray now holds.</summary>
        public void Rebuild ()
        {
            foreach (var button in Buttons) {
                Controls.Remove (button);
                button.Dispose ();
            }

            Buttons.Clear ();
            foreach (var item in _tray.Items) {
                var button = new TrayButton (item);
                button.Press += with => Pressed?.Invoke (button, with);
                var at = Buttons.Count * (Item + Gap);
                button.SetBounds (_column ? 0 : at, _column ? at : 0, Item, Item);
                Controls.Add (button);
                Buttons.Add (button);
            }
        }
    }

    /// <summary>One tray icon, which answers to each of the mouse's buttons.</summary>
    internal sealed class TrayButton : GlyphButton
    {
        private readonly Image? _picture;

        public TrayButton (TrayItem item) : base (Glyph.None)
        {
            Tray = item;
            AccessibleName = item.Title;
            StyleClasses.Add ("tray");
            if (item.Icon is { } icon) {
                using var png = icon.Encode (SKEncodedImageFormat.Png, 100);
                _picture = Image.FromStream (new MemoryStream (png.ToArray ()));
            } else
                // No picture of it: its initial will have to do.
                Text = item.Title.Length > 0 ? item.Title[..1].ToUpperInvariant () : "?";
        }

        public TrayItem Tray { get; }

        public event Action<MouseButtons>? Press;

        protected override void OnMouseUp (MouseEventArgs e)
        {
            base.OnMouseUp (e);
            Press?.Invoke (e.Button);
        }

        protected override void OnPaint (PaintEventArgs e)
        {
            base.OnPaint (e);
            if (_picture is null)
                return;

            // Painting is in the screen's own pixels.
            var side = (int) (18 * Scaling);
            e.Graphics.DrawImage (_picture, new Rectangle ((ScaledWidth - side) / 2, (ScaledHeight - side) / 2, side, side));
        }

        protected override void Dispose (bool disposing)
        {
            if (disposing)
                _picture?.Dispose ();
            base.Dispose (disposing);
        }
    }
}
