using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing;
using Majorsilence.Wayland.Windowing.Input;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    public sealed class TouchTests : IDisposable
    {
        private readonly CompositorHost _host = new ();

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private static unsafe void Fill (Frame frame)
        {
            for (var y = 0; y < frame.Height; y++)
                new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) SKColors.Red);
        }

        private static void Until (WindowSystem system, Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                system.Loop.RunOnce (10);
            }
        }

        private Toplevel Window (WindowSystem system)
        {
            var window = system.CreateToplevel ();
            window.Size = new Size (200, 100);
            window.Render += Fill;
            window.Show ();
            Until (system, () => _host.Invoke (() => _host.Compositor.Active is not null));
            return window;
        }

        private SKPointI Position => _host.Invoke (() => _host.Compositor.Active!.Position);

        [Fact]
        public void AnApplicationIsToldOfEveryFingerWhereItIs ()
        {
            _host.Do (compositor => compositor.Seat.HasTouch = true);
            var system = _host.ConnectWindows ();
            var window = Window (system);
            var touches = new List<TouchInput> ();
            window.Touch += touches.Add;
            var at = Position;

            _host.Do (compositor => {
                compositor.Seat.TouchDown (0, at.X + 10, at.Y + 20);
                compositor.Seat.TouchDown (1, at.X + 50, at.Y + 60);
                compositor.Seat.TouchMotion (0, at.X + 15, at.Y + 25);
                compositor.Seat.TouchUp (0);
                compositor.Seat.TouchCancel ();
            });
            Until (system, () => touches.Count >= 5);

            Assert.Equal ([(TouchPhase.Down, 0, 10d, 20d), (TouchPhase.Down, 1, 50d, 60d), (TouchPhase.Move, 0, 15d, 25d)],
                touches.Take (3).Select (t => (t.Phase, t.Id, t.X, t.Y)));
            Assert.Equal (TouchPhase.Up, touches[3].Phase);
            Assert.Equal ((TouchPhase.Cancel, 1), (touches[4].Phase, touches[4].Id));
        }

        [Fact]
        public void AWindowCanBeMovedByAFingerOnWhatItDrewItself ()
        {
            _host.Do (compositor => compositor.Seat.HasTouch = true);
            var system = _host.ConnectWindows ();
            var window = Window (system);
            var cancelled = false;
            // As a program with a header bar of its own does.
            window.Touch += touch => {
                if (touch.Phase == TouchPhase.Down)
                    window.BeginMove ();
                cancelled |= touch.Phase == TouchPhase.Cancel;
            };
            var at = Position;

            _host.Do (compositor => compositor.Seat.TouchDown (0, at.X + 20, at.Y + 20));
            Until (system, () => cancelled);
            _host.Do (compositor => {
                compositor.Seat.TouchMotion (0, at.X + 70, at.Y + 45);
                compositor.Seat.TouchUp (0);
            });

            Assert.Equal (new SKPointI (at.X + 50, at.Y + 25), Position);
        }

        [Fact]
        public void AFingerOnATitleBarDragsTheWindowAndClosesIt ()
        {
            _host.Do (compositor => compositor.Seat.HasTouch = true);
            var system = _host.ConnectWindows ();
            var window = Window (system);
            var closing = false;
            window.CloseRequested += () => closing = true;
            var at = Position;

            _host.Do (compositor => {
                compositor.Seat.TouchDown (3, at.X + 60, at.Y - 10);
                compositor.Seat.TouchMotion (3, at.X + 90, at.Y + 30);
                compositor.Seat.TouchUp (3);
            });
            var moved = Position;
            Assert.Equal (new SKPointI (at.X + 30, at.Y + 40), moved);

            _host.Do (compositor => {
                compositor.Seat.TouchDown (4, moved.X + 200 - 12, moved.Y - 10);
                compositor.Seat.TouchUp (4);
            });
            Until (system, () => closing);
        }
    }
}
