using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public class FallbackTextTests
    {
        private static readonly SKTypeface primary = SKFontManager.Default.MatchCharacter ('a') ?? SKTypeface.Default;

        [Fact]
        public void TextTheFontHasStaysInOnePiece ()
            => Assert.Equal ([(primary, "Plain title")], FallbackText.Runs ("Plain title", primary));

        [Fact]
        public void ACharacterTheFontLacksIsDrawnInOneThatHasIt ()
        {
            // Whichever of these the first font lacks and another has; a bare system may have neither.
            foreach (var symbol in new[] { "✳", "😀", "漢" }) {
                var code = char.ConvertToUtf32 (symbol, 0);
                if (FallbackText.Has (primary, code) || SKFontManager.Default.MatchCharacter (code) is null)
                    continue;

                var runs = FallbackText.Runs ($"a {symbol} b", primary);
                Assert.Equal (["a ", symbol, " b"], runs.Select (r => r.Text));
                Assert.True (FallbackText.Has (runs[1].Typeface, code));
            }
        }
    }
}
