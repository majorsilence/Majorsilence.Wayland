using Xunit;
using Color = System.Drawing.Color;

namespace Majorsilence.Shell.Tests
{
    public sealed class AccentTests
    {
        [Theory]
        [InlineData ("#000000")]
        [InlineData ("#ffffff")]
        [InlineData ("#ffff00")]
        [InlineData ("#0000ff")]
        [InlineData ("#808080")]
        [InlineData ("#3584e4")]
        public void AnyColourCanBeSeenOnEachBackgroundAndHasWordsThatCanBeReadOnIt (string number)
        {
            var accent = Accent.Find (number)!;
            foreach (var dark in (bool[]) [true, false]) {
                var palette = new Palette (dark, accent);
                Assert.True (Accent.Contrast (palette.Mark, palette.Slate) >= 4.5);
                Assert.True (Accent.Contrast (palette.Mark, palette.Ink) >= 4.5);
                Assert.True (Accent.Contrast (palette.Mark, palette.OnMark) >= 4.5);
            }
        }

        [Fact]
        public void AColourThatCanBeSeenIsLeftAsItIs () => Assert.Equal (Color.FromArgb (255, 0xff, 0xa0, 0x40), Accent.Find ("#ffa040")!.OnDark);

        [Theory]
        [InlineData ("#12345")]
        [InlineData ("#12345g")]
        [InlineData ("mauve")]
        [InlineData ("")]
        public void WhatIsNotAColourIsNotAnAccent (string text) => Assert.Null (Accent.Find (text));

        [Theory]
        [InlineData ("tide", "teal")]
        [InlineData ("pink", "pink")]
        [InlineData ("#ff0010", "red")]
        [InlineData ("#00ff00", "green")]
        [InlineData ("#777777", "slate")]
        public void GnomeIsToldTheNearestOfItsOwn (string name, string expected) => Assert.Equal (expected, Accent.Named (name).Gnome);

        [Theory]
        [InlineData (0xff, 0, 0)]
        [InlineData (0x12, 0x34, 0x56)]
        [InlineData (0xfe, 0xdc, 0xba)]
        [InlineData (0, 0, 0)]
        [InlineData (0xff, 0xff, 0xff)]
        public void AColourPickedIsTheSameColour (int red, int green, int blue)
            => Assert.Equal (Color.FromArgb (red, green, blue), Hsv.From (Color.FromArgb (red, green, blue)).ToColor ());
    }
}
