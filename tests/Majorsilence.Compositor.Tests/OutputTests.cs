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
        public void EachScreenHasAScaleOfItsOwn ()
        {
            var second = Second ();
            var system = _host.ConnectWindows ();
            var window = Show (system);
            MoveTo (420, 10);
            Until (system, () => On () == "400" && window.Scale == 1);

            _host.Do (compositor => compositor.SetScale (o => o == second ? 1.25 : 2));

            // The same pixels hold less, and the window is still on its screen.
            Until (system, () => system.Outputs[0].Bounds == new Rectangle (0, 0, 200, 150)
                && system.Outputs[1].Bounds == new Rectangle (200, 0, 160, 120) && window.Scale == 1.25);
            Assert.Equal (new SKPointI (220, 10), Place ());
            Assert.Equal (new SKSizeI (200, 150), _host.Invoke (() => second.Pixels));
        }

        [Fact]
        public void TheScreensCanChangePlacesWithTheirWindows ()
        {
            var second = Second ();
            var system = _host.ConnectWindows ();
            Show (system);
            MoveTo (20, 10);

            _host.Do (compositor => compositor.Reorder ([second, compositor.PrimaryOutput]));

            Until (system, () => system.Outputs.Count == 2 && system.Outputs.Single (o => o.Name == "HEADLESS-1").Bounds.X == 200
                && system.Outputs.Single (o => o.Name == "HEADLESS-2").Bounds.X == 0);
            Assert.Equal (new SKPointI (220, 10), Place ());
            Assert.Same (second, _host.Invoke (() => _host.Compositor.PrimaryOutput));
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

        private static unsafe void Fill (Majorsilence.Wayland.Windowing.Window window, SKColor color) => window.Render += frame => {
            for (var y = 0; y < frame.Height; y++)
                new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) color);
        };

        // Of the second screen, in its own pixels.
        private SKColor Pixel (int x, int y) => _host.Invoke (() => _host.Compositor.PictureOf (_host.Compositor.Outputs[1]).GetPixel (x, y));

        private static Window Red (WindowSystem system)
        {
            var window = system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (100, 80);
            Fill (window, SKColors.Red);
            window.Show ();
            return window;
        }

        [Fact]
        public void EachScreenShowsItsOwnPartAtItsOwnScale ()
        {
            Second (scale: 2);
            var system = _host.ConnectWindows ();
            Red (system);
            Until (system, () => _host.Pixel (0, 0) == SKColors.Red);
            Assert.NotEqual (SKColors.Red, Pixel (0, 0));

            // Half on each: 50 units on the second are 100 of its pixels.
            MoveTo (350, 0);

            Until (system, () => _host.Pixel (399, 0) == SKColors.Red && Pixel (99, 159) == SKColors.Red);
            Assert.NotEqual (SKColors.Red, _host.Pixel (349, 0));
            Assert.NotEqual (SKColors.Red, Pixel (101, 0));
            Assert.NotEqual (SKColors.Red, Pixel (0, 161));
        }

        [Theory]
        [InlineData (450, 100, 450, 100)]
        // Off the bottom of the shorter one, and off the far side.
        [InlineData (450, 290, 450, 149)]
        [InlineData (900, 20, 599, 20)]
        // Off everything, it stays on the screen it was on.
        [InlineData (-5, -5, 400, 0)]
        [InlineData (20, 290, 20, 290)]
        public void ThePointerCrossesBetweenScreensAndStaysOnThem (double x, double y, double toX, double toY)
        {
            Second ();
            _host.Do (compositor => compositor.Seat.PointerMoved (450, 100));

            Assert.Equal ((toX, toY), _host.Invoke (() => _host.Compositor.Confine (x, y)));
        }

        [Fact]
        public void APanelTakesRoomOnlyOnItsOwnScreen ()
        {
            var second = Second ();
            var system = _host.ConnectWindows ();
            var panel = system.CreateLayerSurface (Layer.Top, "panel");
            panel.Anchor = Edges.Top | Edges.Left | Edges.Right;
            panel.Size = new Size (1, 30);
            panel.ExclusiveZone = 30;
            Fill (panel, SKColors.Blue);
            panel.Show ();

            // It did not say, so the main one.
            Until (system, () => _host.Pixel (399, 29) == SKColors.Blue);
            Assert.NotEqual (SKColors.Blue, Pixel (0, 0));
            Assert.Equal ((new SKRectI (0, 30, 400, 300), new SKRectI (400, 0, 600, 150)),
                _host.Invoke (() => (_host.Compositor.WorkArea, second.WorkArea)));

            // A window that fills the other screen leaves it be.
            var window = Show (system);
            MoveTo (420, 10);
            window.Fullscreen ();
            Until (system, () => window.Size == new Size (200, 150));
            Assert.Equal (SKColors.Blue, _host.Pixel (399, 29));
        }

        [Fact]
        public void NoScreenShowsTheSessionWhileItIsLocked ()
        {
            Second ();
            var system = _host.ConnectWindows ();
            Red (system);
            Until (system, () => _host.Pixel (0, 0) == SKColors.Red);
            MoveTo (350, 0);
            Until (system, () => Pixel (0, 0) == SKColors.Red);

            var session = system.LockSession ();
            Majorsilence.Wayland.Windowing.LockSurface Cover (int screen, SKColor color)
            {
                var surface = session.CreateSurface (system.Outputs[screen]);
                Fill (surface, color);
                surface.Show ();
                return surface;
            }

            // One not covered is black rather than left as it was.
            Cover (0, SKColors.Lime);
            Until (system, () => session.IsLocked && _host.Pixel (399, 0) == SKColors.Lime);
            Assert.Equal (SKColors.Black, Pixel (0, 0));

            var other = Cover (1, SKColors.Blue);
            Until (system, () => Pixel (199, 149) == SKColors.Blue);
            Assert.Equal ((new Size (200, 150), SKColors.Lime), (other.Size, _host.Pixel (399, 0)));

            // The keyboard is where the pointer is.
            _host.Do (compositor => compositor.Seat.PointerMoved (450, 50));
            Until (system, () => other.HasFocus);

            // One plugged in while locked shows nothing either until it is covered.
            _host.Do (compositor => {
                compositor.RemoveOutput (compositor.Outputs[1]);
                compositor.AddOutput ("HEADLESS-3", 200, 150);
            });
            Assert.Equal (SKColors.Black, Pixel (0, 0));
            Until (system, () => system.Outputs.Count == 2 && system.Outputs[1].Name == "HEADLESS-3");
            Cover (1, SKColors.Yellow);
            Until (system, () => Pixel (199, 149) == SKColors.Yellow);

            session.Unlock ();
            Until (system, () => _host.Pixel (399, 0) != SKColors.Lime && Pixel (199, 149) != SKColors.Yellow);
        }

        [Fact]
        public void TheSwitcherAndOverviewComeUpWhereThePointerIs ()
        {
            var second = Second ();
            var system = _host.ConnectWindows ();
            Show (system);
            MoveTo (20, 10);

            _host.Do (compositor => {
                compositor.Seat.PointerMoved (500, 75);
                compositor.StepSwitcher (1);
                var card = compositor.Switcher!.Card (0);
                Assert.True (second.Bounds.Contains (card), $"The card is at {card}.");
                // They stay where they came up.
                compositor.Seat.PointerMoved (10, 10);
                Assert.Equal (card, compositor.Switcher!.Card (0));
                compositor.CloseSwitcher ();

                compositor.ToggleOverview ();
                Assert.True (compositor.Outputs[0].Bounds.Contains (SKRectI.Round (compositor.Overview!.Screen (0))));
                compositor.CloseOverview ();
                compositor.Seat.PointerMoved (500, 75);
                compositor.ToggleOverview ();
                Assert.True (second.Bounds.Contains (SKRectI.Round (compositor.Overview!.Screen (0))));

                // They do not outlast the screen they are on.
                compositor.RemoveOutput (second);
                Assert.Null (compositor.Overview);
            });
        }

        [Fact]
        public void AWindowIsDraggedToAnotherScreenInTheOverview ()
        {
            var second = Second ();
            var system = _host.ConnectWindows ();
            var window = Show (system);
            MoveTo (20, 10);

            void Drag (int workspace, Output to) => _host.Do (compositor => {
                compositor.Seat.PointerMoved (30, 200);
                compositor.ToggleOverview ();
                var overview = compositor.Overview!;
                var held = compositor.AllToplevels.Single ();
                var (from, onto) = (overview.Small (compositor.WindowsOn (0).Contains (held) ? 0 : 1, held), overview.Small (workspace, to));
                compositor.Seat.PointerMoved (from.MidX, from.MidY);
                compositor.Seat.PointerButton (0x110, true);
                compositor.Seat.PointerMoved (onto.MidX, onto.MidY);
                compositor.Seat.PointerButton (0x110, false);
                compositor.CloseOverview ();
            });

            Drag (0, second);
            Until (system, () => On () == "400");
            Assert.Equal (new SKPointI (420, 10), Place ());

            // To another workspace and the other screen at once, which it fills if it filled this one.
            window.Maximize ();
            Until (system, () => window.Size == new Size (200, 150));
            Drag (1, _host.Compositor.PrimaryOutput);
            Until (system, () => window.Size == new Size (400, 300));
            Assert.Equal (new SKPointI (0, 0), Place ());
            Assert.Single (_host.Invoke (() => _host.Compositor.WindowsOn (1).ToArray ()));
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
