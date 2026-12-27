using Majorsilence.Forms;

namespace Majorsilence.Shell
{
    /// <summary>A button on the panel whose picture says how something is, and which the wheel may turn.</summary>
    internal sealed class StatusButton (Glyph glyph) : GlyphButton (glyph)
    {
        /// <summary>The wheel was turned over it: up is 1, down -1.</summary>
        public event Action<int>? Turned;

        protected override void OnMouseWheel (MouseEventArgs e)
        {
            base.OnMouseWheel (e);
            if (e.Delta != 0)
                Turned?.Invoke (Math.Sign (e.Delta));
        }
    }
}
