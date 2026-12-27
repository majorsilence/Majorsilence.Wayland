using System.Collections.Concurrent;
using System.Diagnostics;
using Tmds.DBus.Protocol;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed class KeyMonitorTests
    {
        // Kernel codes, and the symbols of an ordinary keymap.
        private const uint CapsLock = 58, H = 35, A = 30;
        private const uint CapsSym = 0xffe5, HSym = 'h', ASym = 'a';

        private long _now = 10_000;

        private KeyMonitor Monitor (List<(string, KeyReport)> heard)
        {
            var monitor = new KeyMonitor (() => _now);
            monitor.Reported += (client, key) => heard.Add ((client, key));
            return monitor;
        }

        private static bool Press (KeyMonitor monitor, uint code, uint sym, uint state = 0, bool locked = false)
            => monitor.Offer (code, true, sym, 0, state, locked);

        private static bool Release (KeyMonitor monitor, uint code, uint sym, bool locked = false)
            => monitor.Offer (code, false, sym, 0, 0, locked);

        [Fact]
        public void AWatcherHearsEveryKeyAndTakesNone ()
        {
            var heard = new List<(string, KeyReport)> ();
            var monitor = Monitor (heard);
            monitor.Watch (":1.5", true);

            Assert.False (Press (monitor, A, ASym));
            Assert.False (Release (monitor, A, ASym));
            Assert.Equal ([(":1.5", new KeyReport (false, 0, ASym, 0, 38)), (":1.5", new KeyReport (true, 0, ASym, 0, 38))], heard);

            monitor.Watch (":1.5", false);
            Assert.False (monitor.Listening);
        }

        [Fact]
        public void TheReadersOwnModifierTakesWhateverIsPressedWithIt ()
        {
            var heard = new List<(string, KeyReport)> ();
            var monitor = Monitor (heard);
            monitor.Take (":1.5", [CapsSym], []);

            Assert.False (Press (monitor, H, HSym));
            Assert.False (Release (monitor, H, HSym));
            Assert.True (Press (monitor, CapsLock, CapsSym));
            Assert.True (Press (monitor, H, HSym));
            // Let go in the other order: each release goes the way its press did.
            Assert.True (Release (monitor, CapsLock, CapsSym));
            Assert.True (Release (monitor, H, HSym));
            Assert.False (Press (monitor, H, HSym));
            Assert.Equal (4, heard.Count);
        }

        [Fact]
        public void TwiceInSuccessionTheModifierGoesToTheApplication ()
        {
            var monitor = Monitor (new ());
            monitor.Take (":1.5", [CapsSym], []);

            Assert.True (Press (monitor, CapsLock, CapsSym));
            Assert.True (Release (monitor, CapsLock, CapsSym));
            _now += 200;
            Assert.False (Press (monitor, CapsLock, CapsSym));
            Assert.False (Release (monitor, CapsLock, CapsSym));
            // And the third is the reader's again, as is one too long after.
            _now += 100;
            Assert.True (Press (monitor, CapsLock, CapsSym));
            Assert.True (Release (monitor, CapsLock, CapsSym));
            _now += 2000;
            Assert.True (Press (monitor, CapsLock, CapsSym));
        }

        [Fact]
        public void AKeystrokeIsTakenOnlyWithExactlyItsModifiers ()
        {
            var monitor = Monitor (new ());
            monitor.Take (":1.5", [], [(HSym, KeyBindings.Control)]);

            Assert.False (Press (monitor, H, HSym));
            Assert.False (Release (monitor, H, HSym));
            Assert.True (Press (monitor, H, HSym, KeyBindings.Control));
            Assert.True (Release (monitor, H, HSym));
        }

        [Fact]
        public void NothingIsHeardOfALockedScreen ()
        {
            var heard = new List<(string, KeyReport)> ();
            var monitor = Monitor (heard);
            monitor.Grab (":1.5", true);

            Assert.False (Press (monitor, A, ASym, locked: true));
            Assert.False (Release (monitor, A, ASym, locked: true));
            Assert.Empty (heard);
            // One taken before the screen locked is still not passed on half.
            Assert.True (Press (monitor, A, ASym));
            Assert.True (Release (monitor, A, ASym, locked: true));
        }

        [Fact]
        public void TheNextMoveOfThePointerIsToldOfOnceAfterItIsAskedAfter ()
        {
            var monitor = new KeyMonitor ();
            var moves = 0;
            monitor.PointerMoved += () => moves++;

            monitor.Point (12, 1, 2);
            Assert.Equal ((12, 1d, 2d), monitor.Locate ());
            monitor.Point (12, 1, 2);
            Assert.Equal (0, moves);
            monitor.Point (12, 3, 4);
            monitor.Point (0, 5, 6);
            Assert.Equal (1, moves);
            Assert.Equal ((0, 5d, 6d), monitor.Locate ());
        }

        [Fact]
        public async Task OnlyTheScreenReaderIsAnsweredOnTheBus ()
        {
            var folder = Directory.CreateTempSubdirectory ();
            var configuration = Path.Combine (folder.FullName, "bus.conf");
            File.WriteAllText (configuration, """
                <busconfig><type>session</type><listen>unix:tmpdir=/tmp</listen><auth>EXTERNAL</auth>
                <policy context="default"><allow send_destination="*" eavesdrop="true"/><allow eavesdrop="true"/><allow own="*"/></policy></busconfig>
                """);
            using var bus = Process.Start (new ProcessStartInfo ("dbus-daemon", ["--config-file=" + configuration, "--nofork", "--print-address=1"]) {
                RedirectStandardOutput = true
            })!;
            try {
                var address = bus.StandardOutput.ReadLine ()!;
                using var host = new CompositorHost ();
                using var service = KeyMonitorService.TryStart (address, host.Compositor.KeyMonitor);
                Assert.NotNull (service);

                using var reader = new DBusConnection (address);
                await reader.ConnectAsync ();
                var heard = new ConcurrentQueue<(bool Released, uint Keysym, uint Unichar)> ();
                await reader.WatchSignalAsync (null, "/org/freedesktop/a11y/Manager", KeyMonitorService.Interface, "KeyEvent",
                    (Message m, object? _) => {
                        var body = m.GetBodyReader ();
                        var released = body.ReadBool ();
                        body.ReadUInt32 ();
                        return (released, body.ReadUInt32 (), body.ReadUInt32 ());
                    },
                    (Notification<(bool, uint, uint)> n) => {
                        if (n.HasValue)
                            heard.Enqueue (n.Value);
                    },
                    ObserverFlags.EmitAll, emitOnCapturedContext: false);

                MessageBuffer Call (string member, uint? modifier = null)
                {
                    using var writer = reader.GetMessageWriter ();
                    writer.WriteMethodCallHeader (KeyMonitorService.BusName, "/org/freedesktop/a11y/Manager", KeyMonitorService.Interface,
                        member, modifier is null ? null : "aua(uu)");
                    if (modifier is { } key) {
                        writer.WriteArray (new[] { key });
                        var array = writer.WriteArrayStart (DBusType.Struct);
                        writer.WriteStructureStart ();
                        writer.WriteUInt32 (HSym);
                        writer.WriteUInt32 (KeyBindings.Control);
                        writer.WriteArrayEnd (array);
                    }

                    return writer.CreateMessage ();
                }

                // Not yet the screen reader.
                var refused = await Assert.ThrowsAsync<DBusErrorReplyException> (() => reader.CallMethodAsync (Call ("GrabKeyboard")));
                Assert.Equal ("org.freedesktop.DBus.Error.AccessDenied", refused.ErrorName);

                Assert.True (await reader.TryRequestNameAsync (KeyMonitorService.Reader, RequestNameOptions.None));
                await reader.CallMethodAsync (Call ("SetKeyGrabs", CapsSym));
                await reader.CallMethodAsync (Call ("WatchKeyboard"));

                bool Key (uint code, bool pressed) => host.Invoke (() => host.Compositor.Seat.Key (code, pressed));
                Assert.False (Key (A, true));
                Assert.False (Key (A, false));
                Assert.True (Key (CapsLock, true));
                Assert.True (Key (A, true));
                Assert.True (Key (A, false));
                Assert.True (Key (CapsLock, false));

                var clock = Stopwatch.StartNew ();
                while (heard.Count < 6 && clock.Elapsed < TimeSpan.FromSeconds (5))
                    await Task.Delay (10, TestContext.Current.CancellationToken);
                Assert.Equal ([(false, ASym, ASym), (true, ASym, ASym), (false, CapsSym, 0), (false, ASym, ASym), (true, ASym, ASym), (true, CapsSym, 0)], heard.ToArray ());
                Assert.Empty (host.Failures);
            } finally {
                bus.Kill ();
                bus.WaitForExit ();
                folder.Delete (recursive: true);
            }
        }
    }
}
