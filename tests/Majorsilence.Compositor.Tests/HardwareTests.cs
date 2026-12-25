using Majorsilence.Compositor.Hardware;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed class HardwareTests
    {
        private static DrmDisplay.Monitor Monitor (uint connector, bool builtIn)
            => new (connector, 1, default, "monitor", builtIn);

        [Theory]
        // Connectors with the built-in screen marked by a minus, the one in use, and the one to use.
        [InlineData (new[] { -1 }, 0, 1)]
        [InlineData (new[] { -1, 2 }, 1, 2)]
        [InlineData (new[] { -1, 2, 3 }, 3, 3)]
        [InlineData (new[] { -1 }, 2, 1)]
        [InlineData (new[] { 2, 3 }, 3, 3)]
        [InlineData (new[] { 2, 3 }, 4, 2)]
        public void AnExternalMonitorIsPreferredAndOtherwiseTheOneInUseKept (int[] connected, int current, int expected)
        {
            var monitors = connected.Select (c => Monitor ((uint) Math.Abs (c), builtIn: c < 0)).ToList ();

            Assert.Equal ((uint) expected, DrmDisplay.Choose (monitors, (uint) current)?.Connector);
        }

        [Fact]
        public void WithNoMonitorThereIsNoneToUse () => Assert.Null (DrmDisplay.Choose ([], 1));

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
