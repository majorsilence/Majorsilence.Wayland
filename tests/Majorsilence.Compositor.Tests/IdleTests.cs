using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    public sealed class IdleTests : IDisposable
    {
        private const uint KeyA = 30;
        private static readonly TimeSpan Soon = TimeSpan.FromMilliseconds (200);

        private readonly CompositorHost _host = new ();
        private readonly WindowSystem _system;
        private readonly Toplevel _window;
        private readonly List<uint> _typed = new ();
        private int _locks;

        public unsafe IdleTests ()
        {
            _system = _host.ConnectWindows ();
            _window = _system.CreateToplevel ();
            _window.Decorations = DecorationMode.None;
            _window.Size = new Size (100, 80);
            _window.Render += frame => {
                for (var y = 0; y < frame.Height; y++)
                    new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) SKColors.Red);
            };
            _window.KeyDown += e => _typed.Add (e.KeyCode);
            _window.Show ();
            Until (() => _window.HasFocus && _host.Pixel (50, 50) == SKColors.Red);
            _host.Do (compositor => compositor.LockWhenIdle = () => _locks++);
        }

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                _system.Loop.RunOnce (10);
            }
        }

        private void Wait (int milliseconds)
        {
            var clock = Stopwatch.StartNew ();
            while (clock.ElapsedMilliseconds < milliseconds)
                _system.Loop.RunOnce (10);
        }

        private bool Blanked => _host.Invoke (() => _host.Compositor.IsBlanked);

        private void Tap (uint key) => _host.Do (compositor => {
            compositor.Seat.Key (key, true);
            compositor.Seat.Key (key, false);
        });

        [Fact]
        public void LeftAloneTheScreenGoesDarkAndTheKeyThatWakesItIsNotTyped ()
        {
            _host.Do (compositor => compositor.SetIdle (Soon, TimeSpan.Zero));
            Until (() => Blanked && _host.Pixel (50, 50) == SKColors.Black);

            Tap (KeyA);
            Until (() => _host.Pixel (50, 50) == SKColors.Red);
            Tap (KeyA);

            Until (() => _typed.Count > 0);
            Wait (50);
            Assert.Single (_typed);
            Assert.Equal (0, _locks);
            // And dark again in its turn.
            Until (() => Blanked);
        }

        [Fact]
        public void LeftAloneLongEnoughTheMachineSleepsByWhereItsPowerComesFrom ()
        {
            var (asked, unplugged) = (0, false);
            _host.Do (compositor => {
                compositor.SuspendWhenIdle = () => asked++;
                compositor.SetSuspend (Soon, TimeSpan.Zero, () => unplugged);
            });
            // Plugged in, never.
            Wait (500);
            Assert.Equal (0, asked);

            unplugged = true;
            _host.Do (compositor => compositor.SetSuspend (Soon, TimeSpan.Zero, () => unplugged));
            Until (() => _host.Invoke (() => asked) == 1);
            // Once, not over and over while it is on its way.
            Wait (500);
            Assert.Equal (1, asked);
        }

        [Fact]
        public void LeftAloneForLongerTheScreenLocksOnce ()
        {
            _host.Do (compositor => compositor.SetIdle (TimeSpan.Zero, Soon));

            Until (() => Volatile.Read (ref _locks) == 1);
            Wait (500);

            Assert.Equal (1, Volatile.Read (ref _locks));
            Assert.False (Blanked);
        }

        [Fact]
        public void SomethingBeingWatchedKeepsTheScreenOnUntilItEnds ()
        {
            var registry = _system.Connection.Display.GetRegistry ();
            var names = new Dictionary<string, uint> ();
            registry.Global += (name, iface, _) => names[iface] = name;
            _system.Connection.Roundtrip ();
            var inhibitor = registry.Bind<ZwpIdleInhibitManagerV1> (names["zwp_idle_inhibit_manager_v1"], 1).CreateInhibitor (_window.Surface!);
            _system.Connection.Roundtrip ();

            _host.Do (compositor => compositor.SetIdle (Soon, Soon));
            Wait (600);
            Assert.False (Blanked);
            Assert.Equal (0, _locks);

            inhibitor.Destroy ();
            _system.Connection.Flush ();
            Until (() => Blanked && Volatile.Read (ref _locks) == 1);
        }
    }
}
