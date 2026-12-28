using System.Diagnostics;
using Majorsilence.Compositor.Hardware;
using Majorsilence.Wayland.Windowing;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed class LaptopTests : IDisposable
    {
        private const uint VolumeUp = 115, BrightnessDown = 224;

        private readonly CompositorHost _host = new ();
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory ("wl-laptop");

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            _directory.Delete (recursive: true);
            Assert.Empty (failures);
        }

        [Fact]
        public void MediaKeysAreTakenWhereTheyDoSomethingEvenOnALockedScreen ()
        {
            var system = _host.ConnectWindows ();
            var window = system.CreateToplevel ();
            var received = new List<uint> ();
            window.Render += _ => { };
            window.KeyDown += e => received.Add (e.KeyCode);
            window.Show ();
            Until (system, () => _host.Invoke (() => _host.Compositor.Toplevels.Count == 1));

            void Tap (uint key) => _host.Do (compositor => {
                compositor.Seat.Key (key, true);
                compositor.Seat.Key (key, false);
            });

            // In a window on another desktop, that desktop sees to these keys; here they are just keys.
            Tap (VolumeUp);
            Until (system, () => received.Count == 1);

            var pressed = new List<MediaKey> ();
            _host.Do (compositor => compositor.Bindings.Media = pressed.Add);
            Tap (VolumeUp);
            Tap (BrightnessDown);
            // Play/pause and next, as the kernel numbers them.
            Tap (164);
            Tap (163);
            _host.Do (_ => { });
            Assert.Equal ([MediaKey.VolumeUp, MediaKey.BrightnessDown, MediaKey.PlayPause, MediaKey.Next], pressed);

            var session = system.LockSession ();
            Until (system, () => _host.Invoke (() => _host.Compositor.IsLocked));
            Tap (VolumeUp);
            _host.Do (_ => { });
            Assert.Equal (5, pressed.Count);
            Assert.Single (received);
            GC.KeepAlive (session);
        }

        [Fact]
        public void SleepWaitsUntilTheScreenIsLocked ()
        {
            var system = _host.ConnectWindows ();
            var said = new List<string> ();
            var guard = _host.Invoke (() => new SuspendLock (_host.Compositor,
                () => said.Add ("start"), () => said.Add ("hold"), () => said.Add ("allow")));
            string Said () => _host.Invoke (() => string.Join (' ', said));

            Assert.Equal ("hold", Said ());
            _host.Do (_ => guard.Sleeping (true));
            Assert.Equal ("hold start", Said ());

            // The lock program arrives, and only once the screen is covered may the machine sleep.
            var session = system.LockSession ();
            Until (system, () => Said () == "hold start allow");

            _host.Do (_ => guard.Sleeping (false));
            Assert.Equal ("hold start allow hold", Said ());
            // Still locked: nothing to start, and nothing to wait for.
            _host.Do (_ => {
                guard.Lock ();
                guard.Sleeping (true);
            });
            Assert.Equal ("hold start allow hold allow", Said ());
            GC.KeepAlive (session);
        }

        [Fact]
        public void BrightnessGoesByStepsAndNeverToNothing ()
        {
            var device = _directory.CreateSubdirectory ("panel");
            void Write (string name, string text) => File.WriteAllText (Path.Combine (device.FullName, name), text + "\n");
            var backlight = new Backlight (_directory.FullName);
            Assert.Null (backlight.Step (1));

            Write ("max_brightness", "1000");
            Write ("brightness", "500");
            Assert.Equal (("panel", 550u, 55), backlight.Step (1));
            Assert.Equal (("panel", 450u, 45), backlight.Step (-1));
            Write ("brightness", "20");
            Assert.Equal (("panel", 1u, 0), backlight.Step (-1));
            Write ("brightness", "990");
            Assert.Equal (("panel", 1000u, 100), backlight.Step (1));
            Assert.Null (new Backlight (Path.Combine (_directory.FullName, "none")).Step (1));
        }

        private static void Until (WindowSystem system, Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                system.Loop.RunOnce (5);
            }
        }
    }
}
