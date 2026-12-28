using Color = System.Drawing.Color;

namespace Majorsilence.Shell
{
    internal enum Appearance { System, Light, Dark }

    /// <summary>A colour that may be chosen to mark what is chosen, in a shade for each background.</summary>
    /// <param name="Name">How it is kept in the settings, and what GNOME calls it.</param>
    internal sealed record Accent (string Name, Color OnDark, Color OnLight)
    {
        /// <summary>The desktop's own, which GNOME has no name for.</summary>
        public const string Own = "tide";

        private static Accent One (string name, int onDark, int onLight) => new (name, Rgb (onDark), Rgb (onLight));

        private static Color Rgb (int value) => Color.FromArgb (255, Color.FromArgb (value));

        public static IReadOnlyList<Accent> All { get; } = [
            One (Own, 0x6fd3c1, 0x14806f), One ("blue", 0x6ea8fe, 0x1c64c8), One ("teal", 0x4cc2d6, 0x1b7385),
            One ("green", 0x6fce7d, 0x2c7a39), One ("yellow", 0xe5b53d, 0x8a6100), One ("orange", 0xf5864a, 0xb84a00),
            One ("red", 0xf37079, 0xc01c2e), One ("pink", 0xee8fbb, 0xa83c74), One ("purple", 0xc08be0, 0x80379d),
            One ("slate", 0x9fb0c4, 0x526477)
        ];

        public static Accent Named (string name) => All.FirstOrDefault (a => a.Name == name) ?? All[0];
    }

    /// <summary>
    /// The colours everything the desktop draws is drawn in: the stylesheet's, what the panel and launcher paint,
    /// and the compositor's title bars and wallpaper.
    /// </summary>
    internal sealed record Palette (bool Dark, Accent Accent, bool High = false)
    {
        /// <summary>What is in use. Replaced whole, so that any thread may read it.</summary>
        public static Palette Current { get; set; } = new (true, Accent.All[0]);

        private Color Pick (int dark, int light) => Color.FromArgb (255, Color.FromArgb (Dark ? dark : light));

        public Color Mark => Dark ? Accent.OnDark : Accent.OnLight;

        /// <summary>Words on <see cref="Mark"/>.</summary>
        public Color OnMark => Pick (0x0c141a, 0xffffff);

        // In high contrast: black or white behind, the other in front, and edges that can be seen.
        private Color Pick (int dark, int light, int highDark, int highLight)
            => High ? Pick (highDark, highLight) : Pick (dark, light);

        public Color Ink => Pick (0x141922, 0xf3f5f9, 0x000000, 0xffffff);

        public Color Slate => Pick (0x1c2330, 0xffffff, 0x000000, 0xffffff);

        public Color Raised => Pick (0x2a3345, 0xdde3ed, 0x333333, 0xd6d6d6);

        public Color Line => Pick (0x323d53, 0xd0d7e3, 0xffffff, 0x000000);

        public Color Words => Pick (0xeef2f8, 0x1a2030, 0xffffff, 0x000000);

        public Color Faint => Pick (0x9aa6ba, 0x566176, 0xe6e6e6, 0x1a1a1a);

        /// <summary>The bar of the window in use, and of the others.</summary>
        public Color Bar => Pick (0x232b3b, 0xe3e8f1, 0x262626, 0xe0e0e0);

        public Color BarAway => Pick (0x171c27, 0xf0f2f7, 0x000000, 0xffffff);

        public Color Zenith => Pick (0x121726, 0xc9daf0, 0x000000, 0xffffff);

        public Color Horizon => Pick (0x1f4a57, 0xeef4f4, 0x000000, 0xffffff);

        /// <summary>The colours <paramref name="settings"/> ask for.</summary>
        public static Palette For (Settings settings, ISystemAppearance? system)
        {
            var dark = settings.Appearance switch {
                Appearance.Light => false,
                Appearance.System => system?.ColorScheme == "prefer-dark",
                _ => true
            };
            return new Palette (dark, Accent.Named (settings.Accent ?? Accent.Own), settings.HighContrast);
        }

        /// <summary>The head of the stylesheet: what <c>Theme.css</c> is written in terms of.</summary>
        public string Css (string rules)
        {
            static string Hex (Color c) => $"#{c.R:x2}{c.G:x2}{c.B:x2}";
            // Laid over a surface, to show that the pointer is on it: light on dark, and dark on light.
            var over = Dark ? "255 255 255" : "0 0 0";
            return $$"""
                @theme "Majorsilence" extends {{(Dark ? "Dark" : "Light")}};

                :root {
                  --tide: {{Hex (Mark)}};
                  --tide-soft: rgb({{Mark.R}} {{Mark.G}} {{Mark.B}} / 35%);
                  --on-tide: {{Hex (OnMark)}};
                  --ink: {{Hex (Ink)}};
                  --slate: {{Hex (Slate)}};
                  --raised: {{Hex (Raised)}};
                  --line: {{Hex (Line)}};
                  --words: {{Hex (Words)}};
                  --mist: {{Hex (Faint)}};
                  --ember: #f0a34a;
                  --rose: {{Hex (Pick (0xee6f76, 0xc93642))}};
                  --warning: {{Hex (Pick (0xffb4b8, 0x8f1520))}};
                  --on-rose: {{Hex (Pick (0x2b0608, 0xffffff))}};
                  --faint: rgb({{over}} / {{(Dark ? "5%" : "4%")}});
                  --held: rgb({{over}} / 7%);
                  --hover: rgb({{over}} / {{(Dark ? "11%" : "8%")}});
                  --pressed: rgb({{over}} / {{(Dark ? "18%" : "14%")}});
                }

                """ + rules + (High ? """

                /* Every control is outlined, not only shaded. */
                Button { border: 1px solid var(--line); }
                TextBox { border: 2px solid var(--line); }

                """ : string.Empty);
        }
    }
}
