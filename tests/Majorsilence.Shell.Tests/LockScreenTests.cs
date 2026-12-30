using System.Diagnostics;
using Majorsilence.Compositor.Tests;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class LockScreenTests
    {
        private const uint Escape = 1, Backspace = 14, Q = 16, Enter = 28, A = 30, F4 = 62, Alt = 8;

        [Fact]
        public void EveryScreenIsLockedAndOnlyTheRightPasswordUnlocksThem ()
        {
            using var host = new CompositorHost (800, 600);
            host.Do (compositor => compositor.AddOutput ("HEADLESS-2", 640, 480));
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();

            var tried = new List<string> ();
            var done = new List<string> ();
            var found = new TaskCompletionSource<LockActions> ();
            var step = 0;
            var clock = Stopwatch.StartNew ();
            LockScreen? screen = null;

            void Type (params uint[] keys) => host.Do (compositor => {
                foreach (var key in keys) {
                    compositor.Seat.Key (key, true);
                    compositor.Seat.Key (key, false);
                }
            });

            static void Click (Majorsilence.Forms.Button button) => button.PerformClick ();

            void Picture (string name)
            {
                if (Environment.GetEnvironmentVariable ("PANEL_PICTURES") is not { } folder)
                    return;

                for (var i = 0; i < 60; i++) {
                    backend.DoEvents ();
                    Thread.Sleep (10);
                }

                host.Do (compositor => {
                    using var picture = File.Create (Path.Combine (folder, name));
                    compositor.Picture.Encode (picture, SkiaSharp.SKEncodedImageFormat.Png, 100);
                });
            }

            // A screen without its lock screen is black.
            bool Covered () => host.Invoke (() => host.Compositor.IsSecured && host.Compositor.Outputs.All (o => {
                var picture = host.Compositor.PictureOf (o);
                return picture.GetPixel (1, picture.Height - 2) != SkiaSharp.SKColors.Black;
            }));

            bool IsLocked () => host.Invoke (() => host.Compositor.IsLocked);

            // The locker runs a loop of its own, so the test is driven from inside it.
            var (watched, swapped, unlockedOn) = (false, false, 0);
            using var timer = new Majorsilence.Forms.Timer { Interval = 50 };
            timer.Tick += (_, _) => {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (15), $"Stuck at step {step}.");
                // The first screen's, which is where the keyboard is.
                screen ??= Majorsilence.Forms.Application.OpenForms.OfType<LockScreen> ().FirstOrDefault (s => s.ClientSize.Width == 800);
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
                    if (!Covered ())
                        return;
                    if (!swapped) {
                        // Another monitor in place of the second, while locked: it is covered too.
                        swapped = true;
                        host.Do (compositor => {
                            compositor.RemoveOutput (compositor.Outputs[1]);
                            compositor.AddOutput ("HEADLESS-3", 1024, 768);
                        });
                        return;
                    }

                    // Ways a window is usually got rid of.
                    screen.Close ();
                    host.Do (compositor => compositor.Seat.Modifiers (Alt, 0, 0, 0));
                    Type (F4);
                    host.Do (compositor => compositor.Seat.Modifiers (0, 0, 0, 0));
                    Type (A, A, Escape, Q, Enter);
                    step = 1;
                } else if (step == 1 && screen.Message.StartsWith ("That is not it", StringComparison.Ordinal)) {
                    Assert.True (IsLocked ());
                    // Said first: taking the picture runs the loop, and this timer with it.
                    step = 2;
                    Assert.False (screen.SwitchUser.Visible);
                    found.SetResult (new LockActions (
                        () => {
                            done.Add ("switch");
                            return Task.FromResult<string?> (null);
                        },
                        () => {
                            done.Add ("shut down");
                            return Task.FromResult<string?> ("Not now");
                        }));
                    step = 3;
                } else if (step == 3 && screen.SwitchUser.Visible && screen.ShutDown.Visible) {
                    step = 4;
                    Assert.All (Majorsilence.Forms.Application.OpenForms.OfType<LockScreen> (), s => Assert.True (s.ShutDown.Visible));
                    Click (screen.SwitchUser);
                    Assert.Equal (["switch"], done);
                    Click (screen.ShutDown);
                    Assert.Equal ("Shut down now?", screen.ShutDown.Text);
                    Assert.StartsWith ("Work that is not saved", screen.Message, StringComparison.Ordinal);
                    Picture ("lock-asking.png");
                    // Thought better of, it has to be asked again from the start.
                    screen.ShutDown.Focus ();
                    screen.Password.Focus ();
                    Assert.Equal ("Shut down", screen.ShutDown.Text);
                    Click (screen.ShutDown);
                    Assert.Equal (["switch"], done);
                    Click (screen.ShutDown);
                    Assert.Equal (["switch", "shut down"], done);
                    Assert.Equal ("Not now", screen.Message);
                    Assert.True (IsLocked ());
                    // With the pointer alone: a wrong key taken back, then the password.
                    Click (screen.KeyboardToggle!);
                    var keys = screen.Keyboard!;
                    Assert.True (keys.Visible);
                    Assert.Equal ("a", keys.KeyButtons[A].Text);
                    foreach (var code in new uint[] { A, Q, Backspace, A })
                        Click (keys.KeyButtons[code]);
                    Assert.Equal ("aa", screen.Password.Text);
                    Picture ("lock-keyboard.png");
                    Click (keys.KeyButtons[Enter]);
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
            }, found.Task);

            Assert.True (unlocked);
            Assert.Equal (Environment.CurrentManagedThreadId, unlockedOn);
            Assert.Equal (new[] { "q", "aa" }, tried);
            Assert.False (IsLocked ());
            Assert.Empty (host.Failures);
        }
    }
}
