using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public class AccessibilityTests
    {
        private const uint Shift = 42, Ctrl = 29, A = 30;

        [Fact]
        public void AModifierTappedByItselfStaysDownForOneKey ()
        {
            var sticky = new StickyKeys { Enabled = true };
            var heard = new List<(uint, bool)> ();
            void Press (uint code) => heard.AddRange (sticky.Take (code, true));
            void Release (uint code) => heard.AddRange (sticky.Take (code, false));
            void Tap (uint code) { Press (code); Release (code); }

            Tap (Ctrl);
            Tap (Shift);
            Tap (A);
            Assert.Equal ([(Ctrl, true), (Shift, true), (A, true), (A, false), (Ctrl, false), (Shift, false)], heard);

            // Held in the usual way it is let go in the usual way.
            heard.Clear ();
            Press (Shift);
            Tap (A);
            Release (Shift);
            Assert.Equal ([(Shift, true), (A, true), (A, false), (Shift, false)], heard);

            // Tapped twice, it is up again.
            heard.Clear ();
            Tap (Shift);
            Tap (Shift);
            Assert.Equal ([(Shift, true), (Shift, false)], heard);

            heard.Clear ();
            Tap (Ctrl);
            sticky.Enabled = false;
            Tap (A);
            Assert.Equal ([(Ctrl, true), (Ctrl, false), (A, true), (A, false)], heard);
        }

        [Fact]
        public void TheMagnifierGrowsAboutThePointer ()
        {
            using var host = new CompositorHost (800, 600);
            host.Do (compositor => {
                Assert.Equal (1, compositor.Zoom);
                compositor.Magnify (1);
                compositor.Magnify (1);
                Assert.Equal (2, compositor.Zoom);
                for (var i = 0; i < 9; i++)
                    compositor.Magnify (1);
                Assert.Equal (6, compositor.Zoom);
                for (var i = 0; i < 9; i++)
                    compositor.Magnify (-1);
                Assert.Equal (1, compositor.Zoom);
            });
        }
    }
}
