namespace Majorsilence.Compositor
{
    /// <summary>
    /// Lets the keys of a shortcut be pressed one after another: Shift, Ctrl, Alt or Super tapped by itself stays
    /// down until the next other key has been pressed and let go, or until it is tapped again.
    /// </summary>
    internal sealed class StickyKeys
    {
        // Left and right of Ctrl, Shift, Alt and Super, as the kernel numbers them.
        private static readonly uint[] Modifiers = [29, 97, 42, 54, 56, 100, 125, 126];

        private readonly List<uint> _held = new ();
        private uint _alone;

        /// <summary>False while a key behaves as it always did.</summary>
        public bool Enabled { get; set; }

        /// <summary>
        /// What is to be heard of when <paramref name="code"/> is pressed or let go: nothing, that, or that and
        /// the letting go of what was held down.
        /// </summary>
        public IReadOnlyList<(uint Code, bool Pressed)> Take (uint code, bool pressed)
        {
            var heard = new List<(uint, bool)> ();
            if (!Enabled) {
                // Turned off with something held: it goes up with the next key.
                foreach (var held in _held)
                    heard.Add ((held, false));
                _held.Clear ();
                _alone = 0;
                heard.Add ((code, pressed));
                return heard;
            }

            var modifier = Array.IndexOf (Modifiers, code) >= 0;
            if (pressed) {
                // Tapped again: it is still down to everyone else, so only the letting go is news.
                if (modifier && _held.Remove (code)) {
                    _alone = 0;
                    return heard;
                }

                _alone = modifier ? code : 0;
                heard.Add ((code, true));
            } else if (modifier && _alone == code) {
                _alone = 0;
                _held.Add (code);
            } else {
                heard.Add ((code, false));
                if (!modifier) {
                    foreach (var held in _held)
                        heard.Add ((held, false));
                    _held.Clear ();
                }
            }

            return heard;
        }
    }
}
