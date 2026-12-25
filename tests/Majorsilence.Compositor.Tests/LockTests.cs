using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    // Inside the namespace, or the compositor's own types would be found first.
    using LockSurface = Majorsilence.Wayland.Windowing.LockSurface;
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;
    using Window = Majorsilence.Wayland.Windowing.Window;

    public sealed class LockTests : IDisposable
    {
        private const uint Left = 0x110, Enter = 28, A = 30, Super = 64;
        private static readonly SKColor background = new (0x33, 0x41, 0x55);

        private readonly CompositorHost _host = new ();
        private readonly WindowSystem _system;
        private int _terminals;
        private readonly List<string> _received = new ();

        public LockTests ()
        {
            _system = _host.ConnectWindows ();
            _host.Do (compositor => compositor.Bindings.OpenTerminal = () => _terminals++);
        }

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private static unsafe void Fill (Window window, SKColor color) => window.Render += frame => {
            for (var y = 0; y < frame.Height; y++)
                new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) color);
        };

        private void Until (Func<bool> condition, WindowSystem? also = null)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                _system.Loop.RunOnce (5);
                also?.Loop.RunOnce (5);
            }
        }

        private void Shows (int x, int y, SKColor color, WindowSystem? also = null) => Until (() => _host.Pixel (x, y) == color, also);

        private Toplevel Show (string name)
        {
            var window = _system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (100, 80);
            Fill (window, SKColors.Red);
            window.KeyDown += _ => _received.Add (name + " key");
            window.PointerButton += _ => _received.Add (name + " button");
            window.Show ();
            return window;
        }

        private (SessionLock Lock, LockSurface Surface) Lock (WindowSystem system, SKColor color)
        {
            var session = system.LockSession ();
            var surface = session.CreateSurface (system.Outputs[0]);
            Fill (surface, color);
            surface.KeyDown += _ => _received.Add ("lock key");
            surface.PointerButton += _ => _received.Add ("lock button");
            surface.Show ();
            return (session, surface);
        }

        private void Type (uint key, uint modifiers = 0) => _host.Do (compositor => {
            compositor.Seat.Modifiers (modifiers, 0, 0, 0);
            compositor.Seat.Key (key, true);
            compositor.Seat.Key (key, false);
            compositor.Seat.Modifiers (0, 0, 0, 0);
        });

        private void Click (double x, double y) => _host.Do (compositor => {
            compositor.Seat.PointerMoved (x, y);
            compositor.Seat.PointerButton (Left, true);
            compositor.Seat.PointerButton (Left, false);
        });

        [Fact]
        public void WhileLockedOnlyTheLockIsSeenOrGivenInput ()
        {
            var window = Show ("window");
            Shows (90, 70, SKColors.Red);
            Until (() => window.HasFocus);

            var (session, surface) = Lock (_system, SKColors.Lime);
            Until (() => session.IsLocked && surface.HasFocus);
            Shows (90, 70, SKColors.Lime);
            Assert.Equal (new Size (400, 300), surface.Size);
            Assert.Equal (SKColors.Lime, _host.Pixel (399, 299));

            Click (50, 50);
            Type (A);
            // The compositor's own shortcuts are off.
            Type (Enter, Super);
            Until (() => _received.Count >= 3);
            Assert.DoesNotContain (_received, r => r.StartsWith ("window", StringComparison.Ordinal));
            Assert.Equal (0, _terminals);

            session.Unlock ();
            Shows (90, 70, SKColors.Red);
            Until (() => window.HasFocus);
            Type (Enter, Super);
            Assert.Equal (1, _terminals);
        }

        [Fact]
        public void IfTheLockProgramDiesTheScreenStaysLocked ()
        {
            var locker = _host.ConnectWindows ();
            var (session, _) = Lock (locker, SKColors.Lime);
            Until (() => session.IsLocked, locker);
            Shows (90, 70, SKColors.Lime, locker);

            locker.Dispose ();
            Shows (90, 70, SKColors.Black);

            // A window that opens now is neither seen nor typed at.
            var window = Show ("late");
            Until (() => window.IsConfigured);
            Type (A);
            Click (50, 50);
            for (var i = 0; i < 20; i++)
                _system.Loop.RunOnce (5);
            Assert.Equal (SKColors.Black, _host.Pixel (90, 70));
            Assert.False (window.HasFocus);
            Assert.Empty (_received);

            // Another lock program can take over, and let the user back in.
            var (second, _) = Lock (_system, SKColors.Blue);
            Until (() => second.IsLocked);
            Shows (90, 70, SKColors.Blue);
            second.Unlock ();
            Shows (90, 70, SKColors.Red);
        }

        [Fact]
        public void ASecondLockIsRefusedWhileTheFirstIsAlive ()
        {
            var (first, _) = Lock (_system, SKColors.Lime);
            Until (() => first.IsLocked);

            var other = _host.ConnectWindows ();
            var second = other.LockSession ();
            var refused = false;
            second.Finished += () => refused = true;

            Until (() => refused, other);
            Shows (90, 70, SKColors.Lime);
        }

        [Theory]
        [InlineData (false)]
        [InlineData (true)]
        public void TheLockCannotBeThrownAway (bool unlockInstead)
        {
            var connection = _host.Connect ();
            var registry = connection.Display.GetRegistry ();
            uint name = 0;
            registry.Global += (global, iface, _) => {
                if (iface == "ext_session_lock_manager_v1")
                    name = global;
            };
            connection.Roundtrip ();
            var session = registry.Bind<ExtSessionLockManagerV1> (name, 1).Lock ();
            var locked = false;
            session.Locked += () => locked = true;

            if (unlockInstead) {
                // Unlocking a session not yet reported locked.
                session.UnlockAndDestroy ();
            } else {
                Until (() => {
                    connection.Roundtrip ();
                    return locked;
                });
                session.Destroy ();
            }

            Assert.Throws<WaylandProtocolException> (() => connection.Roundtrip ());
            Assert.True (_host.Invoke (() => _host.Compositor.IsLocked));
            Shows (90, 70, SKColors.Black);
        }
    }
}
