using System.Globalization;
using System.Text;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// A line of text in one font where it has the characters, and in whichever other has them where it does not:
    /// titles are full of symbols, emoji and other scripts. Used on the compositor's thread.
    /// </summary>
    internal static class FallbackText
    {
        // Looking through the fonts is too slow to do for every frame. Null where none has the character. Bounded,
        // as the characters are whatever programs put in their titles.
        private static readonly Dictionary<int, SKTypeface?> found = new ();

        /// <summary>The text in stretches, each with the font to draw it in.</summary>
        public static List<(SKTypeface Typeface, string Text)> Runs (string text, SKTypeface primary)
        {
            var runs = new List<(SKTypeface, string)> ();
            var (current, start, at) = (primary, 0, 0);
            foreach (var rune in text.EnumerateRunes ()) {
                // Accents, joiners and the like belong with what they follow.
                var follows = at > 0 && Rune.GetUnicodeCategory (rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.Format;
                var wanted = follows ? current : For (rune.Value, primary);
                if (wanted != current) {
                    if (at > start)
                        runs.Add ((current, text[start..at]));
                    (current, start) = (wanted, at);
                }

                at += rune.Utf16SequenceLength;
            }

            if (at > start)
                runs.Add ((current, text[start..at]));
            return runs;
        }

        /// <summary>Draws from <paramref name="x"/> rightwards, on the baseline <paramref name="y"/>.</summary>
        public static void Draw (SKCanvas canvas, string text, float x, float y, SKTypeface primary, float size, SKPaint paint)
        {
            foreach (var (typeface, run) in Runs (text, primary)) {
                using var font = new SKFont (typeface, size);
                canvas.DrawText (run, x, y, SKTextAlign.Left, font, paint);
                x += font.MeasureText (run);
            }
        }

        /// <summary>Whether a font can draw a character, rather than an empty box.</summary>
        public static bool Has (SKTypeface typeface, int character)
        {
            using var font = new SKFont (typeface);
            return font.ContainsGlyph (character);
        }

        private static SKTypeface For (int character, SKTypeface primary)
        {
            if (Has (primary, character))
                return primary;

            if (!found.TryGetValue (character, out var other)) {
                if (found.Count >= 4096)
                    found.Clear ();
                found[character] = other = SKFontManager.Default.MatchCharacter (character);
            }

            return other ?? primary;
        }
    }
}
