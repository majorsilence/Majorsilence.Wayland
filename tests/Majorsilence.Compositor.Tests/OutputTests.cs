using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    // Inside the namespace, or the compositor's own type would be found first.
    using Window = Majorsilence.Wayland.Windowing.Toplevel;

    public sealed class OutputTests : IDisposable
    {
        private readonly CompositorHost _host = new (400, 300);

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private static void Until (WindowSystem system, Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                system.Loop.RunOnce (10);
            }
        }

        private Output Second (double scale = 1) => _host.Invoke (() => _host.Compositor.AddOutput ("HEADLESS-2", 200, 150, scale));

        // Where the screens begin that the compositor has told the only window it is on.
        private string On () => _host.Invoke (() => string.Join (" ", _host.Compositor.AllToplevels.Single ().Surface.Outputs.Select (o => o.Location.X)));

        private SKPointI Place () => _host.Invoke (() => _host.Compositor.AllToplevels.Single ().Position);

        private void MoveTo (int x, int y) => _host.Do (compositor => compositor.AllToplevels.Single ().MoveTo (new SKPointI (x, y)));

        private Window Show (WindowSystem system)
        {
            var window = system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (100, 80);
            window.Show ();
            Until (system, () => _host.Invoke (() => _host.Compositor.AllToplevels.Any ()));
            return window;
        }

        [Fact]
        public void AScreenAddedLiesToTheRightOfTheFirstAndClientsHearOfIt ()
        {
            var system = _host.ConnectWindows ();
            Assert.Single (system.Outputs);

            Second ();

            Until (system, () => system.Outputs.Count == 2 && system.Outputs[1].Bounds == new Rectangle (400, 0, 200, 150));
            Assert.Equal ("HEADLESS-2", system.Outputs[1].Name);
            Assert.Equal (new Rectangle (0, 0, 400, 300), system.Outputs[0].Bounds);
        }

        [Fact]
        public void AScreenToTheRightMovesAlongWhenTheFirstChangesSize ()
        {
            Second ();
            var system = _host.ConnectWindows ();
            Show (system);
            MoveTo (420, 10);

            _host.Do (compositor => compositor.Resize (600, 300));

            Until (system, () => system.Outputs[1].Bounds == new Rectangle (600, 0, 200, 150));
            // And the window on it with it.
            Assert.Equal (new SKPointI (620, 10), Place ());
        }

        [Fact]
        public void AWindowIsToldTheScreensItIsOnAndDrawsForTheFinest ()
        {
            Second (scale: 2);
            var system = _host.ConnectWindows ();
            var window = Show (system);
            Until (system, () => On () == "0" && window.Scale == 1);

            // Across the boundary.
            MoveTo (350, 10);
            Until (system, () => On () == "0 400" && window.Scale == 2);

            MoveTo (420, 10);
            Until (system, () => On () == "400" && window.Scale == 2);

            MoveTo (10, 10);
            Until (system, () => On () == "0" && window.Scale == 1);
        }

        [Fact]
        public void AMaximizedWindowFillsTheScreenItIsOn ()
        {
            Second ();
            var system = _host.ConnectWindows ();
            var window = Show (system);
            MoveTo (420, 10);

            window.Maximize ();

            Until (system, () => window.Size == new Size (200, 150) && On () == "400");
            Assert.Equal (new SKPointI (400, 0), Place ());
        }

        [Fact]
        public void TheWindowsOfAScreenThatGoesComeBackToTheFirst ()
        {
            var second = Second ();
            var system = _host.ConnectWindows ();
            var window = Show (system);
            Until (system, () => system.Outputs.Count == 2);
            MoveTo (420, 10);
            Until (system, () => On () == "400");

            _host.Do (compositor => compositor.RemoveOutput (second));

            Until (system, () => system.Outputs.Count == 1);
            Assert.Equal ((new SKPointI (20, 10), "0"), (Place (), On ()));

            // One that filled it fills the one it comes to.
            var third = Second ();
            MoveTo (420, 10);
            window.Maximize ();
            Until (system, () => window.Size == new Size (200, 150));
            _host.Do (compositor => compositor.RemoveOutput (third));
            Until (system, () => window.Size == new Size (400, 300));
        }

        [Fact]
        public void TheNextScreenBecomesTheFirstWhenThatGoes ()
        {
            var first = _host.Invoke (() => _host.Compositor.PrimaryOutput);
            var second = Second ();
            var system = _host.ConnectWindows ();
            Show (system);
            // Further right than the screen that is left is wide.
            MoveTo (290, 200);

            _host.Do (compositor => compositor.RemoveOutput (first));

            Until (system, () => system.Outputs.Count == 1 && system.Outputs[0].Bounds == new Rectangle (0, 0, 200, 150));
            // Wholly on it.
            Assert.Equal (new SKPointI (100, 70), Place ());
            Assert.Equal ((200, 150), _host.Invoke (() => (_host.Compositor.Picture.Width, _host.Compositor.Picture.Height)));
            Assert.Same (second, _host.Invoke (() => _host.Compositor.PrimaryOutput));
        }

        [Fact]
        public void TheLastScreenCannotBeTakenAway ()
            => _host.Do (compositor => Assert.Throws<InvalidOperationException> (() => compositor.RemoveOutput (compositor.PrimaryOutput)));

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
