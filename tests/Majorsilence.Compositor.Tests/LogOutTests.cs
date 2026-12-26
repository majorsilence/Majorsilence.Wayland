using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland.Windowing;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed class LogOutTests : IDisposable
    {
        private readonly CompositorHost _host = new ();
        private readonly WindowSystem _system;
        private int _quit, _held;

        public LogOutTests ()
        {
            _system = _host.ConnectWindows ();
            _host.Do (compositor => {
                compositor.Quit = () => _quit++;
                compositor.LogOutHeld += () => _held++;
                compositor.LogOutPatience = TimeSpan.FromMilliseconds (300);
            });
        }

        public void Dispose () => _host.Dispose ();

        private void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                _system.Loop.RunOnce (10);
            }
        }

        private void Window (Action<Majorsilence.Wayland.Windowing.Toplevel> asked)
        {
            var window = _system.CreateToplevel ();
            window.Size = new Size (100, 80);
            window.Render += _ => { };
            window.CloseRequested += () => asked (window);
            window.Show ();
            var had = _host.Invoke (() => 0);
            Until (() => _host.Invoke (() => _host.Compositor.AllToplevels.Count ()) > had);
        }

        [Fact]
        public void TheSessionEndsOnceTheWindowsHaveClosed ()
        {
            var asked = 0;
            Window (window => {
                asked++;
                window.Dispose ();
            });

            _host.Do (compositor => compositor.LogOut ());

            Until (() => Volatile.Read (ref _quit) == 1);
            Assert.Equal (1, asked);
            Assert.Equal (0, _held);
        }

        [Fact]
        public void AWindowThatStaysOpenKeepsTheSessionUntilAskedAgain ()
        {
            Window (_ => { });

            _host.Do (compositor => compositor.LogOut ());
            Until (() => Volatile.Read (ref _held) == 1);
            Assert.Equal (0, _quit);

            _host.Do (compositor => compositor.LogOut ());
            Until (() => Volatile.Read (ref _quit) == 1);
        }

        [Fact]
        public void WithNoWindowsItEndsAtOnce ()
        {
            _host.Do (compositor => compositor.LogOut ());

            Until (() => Volatile.Read (ref _quit) == 1);
        }
    }
}
