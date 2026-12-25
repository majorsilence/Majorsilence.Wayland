using Majorsilence.Compositor.Hardware;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed class HardwareTests
    {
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
