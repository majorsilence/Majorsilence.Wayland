using System.Globalization;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell
{
    internal enum Appearance { System, Light, Dark }

    /// <summary>A colour that may be chosen to mark what is chosen, in a shade for each background.</summary>
    /// <param name="Name">How it is kept in the settings: what GNOME calls it, or the number of a colour of the person's own.</param>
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

        public static Accent Named (string name) => Find (name) ?? All[0];

        /// <summary>The one kept as <paramref name="name"/>, or null if that makes no sense.</summary>
        public static Accent? Find (string name)
            => All.FirstOrDefault (a => a.Name == name) ?? (ParseColour (name) is { } colour ? Of (colour) : null);

        /// <summary>One of the person's own, moved towards white or black as far as it must be to be seen on each background.</summary>
        public static Accent Of (Color colour)
            => new (Number (colour), Until (colour, Color.White, Rgb (0x2a3345)), Until (colour, Color.Black, Rgb (0xf3f5f9)));

        /// <summary>It is not one of those offered.</summary>
        public bool IsOwn => Name.StartsWith ('#');

        /// <summary>The nearest that GNOME has, which takes no others.</summary>
        public string Gnome {
            get {
                if (!IsOwn)
                    return Name == Own ? "teal" : Name;

                var colour = ParseColour (Name)!.Value;
                if (Hsv.From (colour).Strength < 0.25f)
                    return "slate";
                float Apart (Accent other)
                {
                    var between = Math.Abs (other.OnLight.GetHue () - colour.GetHue ());
                    return Math.Min (between, 360 - between);
                }

                return All.Where (a => a.Name is not (Own or "slate")).MinBy (Apart)!.Name;
            }
        }

        /// <summary>A colour written as <c>#rrggbb</c>, with or without the sign; null if it is not one.</summary>
        public static Color? ParseColour (string text)
        {
            var digits = text.StartsWith ('#') ? text[1..] : text;
            return digits.Length == 6 && int.TryParse (digits, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var value) ? Rgb (value) : null;
        }

        public static string Number (Color colour) => $"#{colour.R:x2}{colour.G:x2}{colour.B:x2}";

        // As readable as small text should be.
        private const double Readable = 4.5;

        private static Color Until (Color colour, Color end, Color ground)
        {
            for (var part = 0; part < 100; part += 2) {
                int Mix (int from, int to) => from + (to - from) * part / 100;
                var mixed = Color.FromArgb (Mix (colour.R, end.R), Mix (colour.G, end.G), Mix (colour.B, end.B));
                if (Contrast (mixed, ground) >= Readable)
                    return mixed;
            }

            return end;
        }

        /// <summary>How far apart two colours are in lightness, from 1 to 21, as the web's guidelines count it.</summary>
        public static double Contrast (Color one, Color other)
        {
            static double Light (Color c)
            {
                static double Part (byte value) => value / 255.0 is var v && v <= 0.04045 ? v / 12.92 : Math.Pow ((v + 0.055) / 1.055, 2.4);
                return 0.2126 * Part (c.R) + 0.7152 * Part (c.G) + 0.0722 * Part (c.B);
            }

            var (a, b) = (Light (one), Light (other));
            return (Math.Max (a, b) + 0.05) / (Math.Min (a, b) + 0.05);
        }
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
