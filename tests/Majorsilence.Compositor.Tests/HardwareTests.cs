using Majorsilence.Compositor.Hardware;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed class HardwareTests
    {
        [Theory]
        // Each keeps the controller it has.
        [InlineData ("2:1,2 1:1,2", "2 1")]
        // Neither has one yet, or both were showing the same through one.
        [InlineData ("0:1,2 0:1,2", "1 2")]
        [InlineData ("1:1,2 1:1,2", "1 2")]
        // The first gives way, as the second can do with no other.
        [InlineData ("1:1,2 0:1", "2 1")]
        // More monitors than controllers.
        [InlineData ("0:1 0:1", "1 0")]
        public void EveryMonitorGetsAControllerOfItsOwn (string monitors, string expected)
        {
            var wanted = monitors.Split (' ').Select (m => m.Split (':'))
                .Select (m => (uint.Parse (m[0]), (IReadOnlyList<uint>) m[1].Split (',').Select (uint.Parse).ToArray ())).ToArray ();

            Assert.Equal (expected, string.Join (" ", DrmCard.Share (wanted)));
        }

        [Theory]
        [InlineData (null, "A B C")]
        [InlineData ("C A", "C A B")]
        // One that is not plugged in is passed over.
        [InlineData ("D B", "B A C")]
        public void ScreensLieInTheOrderChosen (string? order, string expected)
            => Assert.Equal (expected, string.Join (" ", HardwareBackend.InOrder (["A", "B", "C"], s => s, order)));

        [Fact]
        public void ColourRampsAreFittedToAMonitorWithMoreSteps ()
        {
            ushort[] ramps = [0, 100, 0, 50, 0, 10];

            Assert.Same (ramps, HardwareBackend.Fitted (ramps, 2));
            Assert.Equal ([0, 0, 100, 100, 0, 0, 50, 50, 0, 0, 10, 10], HardwareBackend.Fitted (ramps, 4));
        }

        // The numbers of drm.h carry the size of their structures, so a wrong layout shows here.
        [Fact]
        public void TheDisplayRequestsAreTheKernels ()
        {
            Assert.Equal ((nuint) 0xC04064A0, Drm.GetResources);
            Assert.Equal ((nuint) 0xC06864A1, Drm.GetCrtc);
            Assert.Equal ((nuint) 0xC06864A2, Drm.SetCrtc);
            Assert.Equal ((nuint) 0xC01464A6, Drm.GetEncoder);
            Assert.Equal ((nuint) 0xC05064A7, Drm.GetConnector);
            Assert.Equal ((nuint) 0xC01C64AE, Drm.AddFramebuffer);
            Assert.Equal ((nuint) 0xC00464AF, Drm.RemoveFramebuffer);
            Assert.Equal ((nuint) 0xC01864B0, Drm.PageFlip);
            Assert.Equal ((nuint) 0xC02064B2, Drm.CreateDumb);
            Assert.Equal ((nuint) 0xC01064B3, Drm.MapDumb);
            Assert.Equal ((nuint) 0xC00464B4, Drm.DestroyDumb);
        }
    }
}
