using System.Diagnostics;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class LockScreenTests
    {
        private const uint Escape = 1, Q = 16, Enter = 28, A = 30, F4 = 62, Alt = 8;

        [Fact]
        public void OnlyTheRightPasswordUnlocksTheScreen ()
        {
            using var host = new CompositorHost (800, 600);
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();

            var tried = new List<string> ();
            var step = 0;
            var clock = Stopwatch.StartNew ();
            LockScreen? screen = null;

            void Type (params uint[] keys) => host.Do (compositor => {
                foreach (var key in keys) {
                    compositor.Seat.Key (key, true);
                    compositor.Seat.Key (key, false);
                }
            });

            bool IsLocked () => host.Invoke (() => host.Compositor.IsLocked);

            // The locker runs a loop of its own, so the test is driven from inside it.
            var (watched, unlockedOn) = (false, 0);
            using var timer = new Majorsilence.Forms.Timer { Interval = 50 };
            timer.Tick += (_, _) => {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (15), $"Stuck at step {step}.");
                screen ??= Majorsilence.Forms.Application.OpenForms.OfType<LockScreen> ().FirstOrDefault ();
                if (screen is null || !screen.Password.Focused)
                    return;

                if (!watched) {
                    screen.Unlocked += () => unlockedOn = Environment.CurrentManagedThreadId;
                    watched = true;
                }

                if (step == 0) {
                    // The form thinks it has the keyboard before the compositor has so much as heard of it.
                    if (!host.Invoke (() => host.Compositor.IsLocked && host.Compositor.KeyboardTarget is not null))
                        return;

                    // Ways a window is usually got rid of.
                    screen.Close ();
                    host.Do (compositor => compositor.Seat.Modifiers (Alt, 0, 0, 0));
                    Type (F4);
                    host.Do (compositor => compositor.Seat.Modifiers (0, 0, 0, 0));
                    Type (A, A, Escape, Q, Enter);
                    step = 1;
                } else if (step == 1 && screen.Message.StartsWith ("That is not it", StringComparison.Ordinal)) {
                    Assert.True (IsLocked ());
                    Type (A, A, Enter);
                    step = 2;
                }
            };
            timer.Start ();

            var unlocked = Locker.Run (password => {
                tried.Add (password);
                // Elsewhere and later, as PAM answers: what follows must still happen on the window's thread.
                return Task.Run (async () => {
                    await Task.Delay (50);
                    return password == "aa";
                });
            });

            Assert.True (unlocked);
            Assert.Equal (Environment.CurrentManagedThreadId, unlockedOn);
            Assert.Equal (new[] { "q", "aa" }, tried);
            Assert.False (IsLocked ());
            Assert.Empty (host.Failures);
        }
    }
}
