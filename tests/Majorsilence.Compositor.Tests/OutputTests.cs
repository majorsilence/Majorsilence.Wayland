using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed class OutputTests
    {
        [Theory]
        [InlineData (10, 10, 0)]
        // The edge two screens share belongs to the one on the right.
        [InlineData (1919, 500, 0)]
        [InlineData (1920, 500, 1)]
        // Off every screen, the nearest one: below the shorter of the two, and far to the left.
        [InlineData (2500, 1050, 1)]
        [InlineData (-5000, 0, 0)]
        public void APointBelongsToTheScreenItIsOnOrNearest (int x, int y, int screen)
        {
            SKRectI[] screens = [SKRectI.Create (0, 0, 1920, 1080), SKRectI.Create (1920, 0, 1280, 720)];

            Assert.Equal (screen, Compositor.Nearest (screens, new SKPointI (x, y)));
        }
    }
}
