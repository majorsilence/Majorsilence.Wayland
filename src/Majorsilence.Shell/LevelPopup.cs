using System.Globalization;
using Majorsilence.Forms;
using Color = System.Drawing.Color;
using Size = System.Drawing.Size;

namespace Majorsilence.Shell
{
    /// <summary>What the volume and brightness keys change.</summary>
    internal enum LevelKind { Volume, Microphone, Brightness }

    /// <summary>A word, briefly, on where a level now is.</summary>
    internal sealed class LevelPopup : Form
    {
        public const int Across = 260, Down = 64;
        private const int Pad = 18, Bar = Across - 2 * Pad;

        private readonly Label _text;
        private readonly Panel _fill;

        public LevelPopup ()
        {
            Text = "Level";
            BackColor = Color.Transparent;
            Size = new Size (Across, Down);
            var card = new Panel ();
            card.StyleClasses.Add ("card");
            card.SetBounds (0, 0, Across, Down);
            _text = new Label { TextAlign = ContentAlignment.MiddleCenter };
            _text.SetBounds (Pad, 10, Bar, 24);
            var track = new Panel ();
            track.StyleClasses.Add ("rule");
            track.SetBounds (Pad, 42, Bar, 6);
            _fill = new Panel ();
            _fill.StyleClasses.Add ("level");
            track.Controls.Add (_fill);
            card.Controls.Add (_text);
            card.Controls.Add (track);
            Controls.Add (card);
        }

        public string Message => _text.Text;

        public void Set (LevelKind kind, int percent, bool muted)
        {
            var name = kind switch { LevelKind.Volume => "Volume", LevelKind.Microphone => "Microphone", _ => "Brightness" };
            _text.Text = muted
                ? $"{name} muted"
                : string.Create (CultureInfo.CurrentCulture, $"{name} {percent}%");
            _fill.SetBounds (0, 0, muted ? 0 : Bar * Math.Clamp (percent, 0, 100) / 100, 6);
        }
    }
}
