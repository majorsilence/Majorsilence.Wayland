using System.Diagnostics;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Protocols;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed class CaptureTests : IDisposable
    {
        private static readonly uint background = 0xff334155;

        private readonly CompositorHost _host = new (200, 100, 2);
        private readonly WaylandConnection _connection;
        private readonly WlShm _shm;
        private readonly WlOutput _output;
        private readonly ZwlrScreencopyManagerV1 _manager;

        public CaptureTests ()
        {
            _connection = _host.Connect ();
            var registry = _connection.Display.GetRegistry ();
            var names = new Dictionary<string, uint> ();
            registry.Global += (name, iface, _) => names[iface] = name;
            _connection.Roundtrip ();
            _shm = registry.Bind<WlShm> (names["wl_shm"], 1);
            _output = registry.Bind<WlOutput> (names["wl_output"], 4);
            _manager = registry.Bind<ZwlrScreencopyManagerV1> (names["zwlr_screencopy_manager_v1"], 3);
        }

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private sealed class Shot (ZwlrScreencopyFrameV1 frame)
        {
            public ZwlrScreencopyFrameV1 Frame { get; } = frame;
            public int Width, Height, Stride;
            public bool Offered, Ready, Failed, Damaged;
        }

        private Shot Watch (ZwlrScreencopyFrameV1 frame)
        {
            var shot = new Shot (frame);
            frame.Buffer += (_, width, height, stride) => (shot.Width, shot.Height, shot.Stride) = ((int) width, (int) height, (int) stride);
            frame.BufferDone += () => shot.Offered = true;
            frame.Ready += (_, _, _) => shot.Ready = true;
            frame.Failed += () => shot.Failed = true;
            frame.Damage += (_, _, _, _) => shot.Damaged = true;
            _connection.Roundtrip ();
            return shot;
        }

        private (SharedMemory Memory, WlBuffer Buffer) Buffer (Shot shot)
        {
            var memory = new SharedMemory (shot.Stride * shot.Height);
            var pool = _shm.CreatePool (memory.Descriptor, memory.Size);
            return (memory, pool.CreateBuffer (0, shot.Width, shot.Height, shot.Stride, WlShmFormat.Xrgb8888));
        }

        private static unsafe uint Pixel (SharedMemory memory, Shot shot, int x, int y)
            => ((uint*) memory.Address)[y * shot.Width + x];

        private void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                _connection.Roundtrip ();
                Thread.Sleep (10);
            }
        }

        [Fact]
        public void TheWholeOutputIsCopiedInItsOwnPixels ()
        {
            var shot = Watch (_manager.CaptureOutput (0, _output));
            Assert.True (shot.Offered);
            Assert.Equal ((400, 200, 1600), (shot.Width, shot.Height, shot.Stride));

            var (memory, buffer) = Buffer (shot);
            using (memory) {
                shot.Frame.Copy (buffer);
                Until (() => shot.Ready);

                Assert.Equal (background, Pixel (memory, shot, 0, 0));
                Assert.Equal (background, Pixel (memory, shot, 399, 199));
            }
        }

        [Fact]
        public void TheCursorIsIncludedOnlyWhenAskedFor ()
        {
            _host.Do (compositor => {
                // The arrow the compositor draws itself, as on hardware.
                compositor.Seat.DrawsPointer = true;
                compositor.Seat.PointerMoved (50, 50);
            });
            var bare = Watch (_manager.CaptureOutputRegion (0, _output, 50, 50, 10, 16));
            var drawn = Watch (_manager.CaptureOutputRegion (1, _output, 50, 50, 10, 16));
            Assert.Equal ((20, 32), (bare.Width, bare.Height));

            var (first, firstBuffer) = Buffer (bare);
            var (second, secondBuffer) = Buffer (drawn);
            using (first)
            using (second) {
                bare.Frame.Copy (firstBuffer);
                drawn.Frame.Copy (secondBuffer);
                Until (() => bare.Ready && drawn.Ready);

                var differs = 0;
                for (var y = 0; y < 32; y++) {
                    for (var x = 0; x < 20; x++) {
                        Assert.Equal (background, Pixel (first, bare, x, y));
                        differs += Pixel (second, drawn, x, y) != background ? 1 : 0;
                    }
                }

                Assert.True (differs > 0);
            }
        }

        [Fact]
        public void CopyingWithDamageWaitsForTheScreenToChange ()
        {
            var shot = Watch (_manager.CaptureOutput (0, _output));
            var (memory, buffer) = Buffer (shot);
            using (memory) {
                // One that has not seen the screen is given it, without anything having to happen there.
                shot.Frame.CopyWithDamage (buffer);
                Until (() => shot.Ready);
                Assert.True (shot.Damaged);
            }

            var next = Watch (_manager.CaptureOutput (0, _output));
            var (other, second) = Buffer (next);
            using (other) {
                next.Frame.CopyWithDamage (second);
                _connection.Roundtrip ();
                Thread.Sleep (100);
                _connection.Roundtrip ();
                Assert.False (next.Ready);

                _host.Do (compositor => compositor.ScheduleFrame ());
                Until (() => next.Ready);
            }
        }

        [Fact]
        public void TheOutputsLogicalSizeIsToldAndFollowsIt ()
        {
            var registry = _connection.Display.GetRegistry ();
            uint name = 0;
            registry.Global += (global, iface, _) => {
                if (iface == "zxdg_output_manager_v1")
                    name = global;
            };
            _connection.Roundtrip ();
            var extended = registry.Bind<ZxdgOutputManagerV1> (name, 3).GetXdgOutput (_output);
            var size = (Width: 0, Height: 0);
            extended.LogicalSize += (width, height) => size = (width, height);
            _connection.Roundtrip ();
            Assert.Equal ((200, 100), size);

            _host.Do (compositor => compositor.Resize (300, 150));
            _connection.Roundtrip ();

            Assert.Equal ((300, 150), size);
        }

        [Fact]
        public void ARegionOffTheOutputFails ()
        {
            var shot = Watch (_manager.CaptureOutputRegion (0, _output, 300, 0, 10, 10));

            Assert.True (shot.Failed);
        }

        [Fact]
        public void AWrongBufferIsRefused ()
        {
            var shot = Watch (_manager.CaptureOutput (0, _output));
            using var memory = new SharedMemory (64);
            var buffer = _shm.CreatePool (memory.Descriptor, memory.Size).CreateBuffer (0, 4, 4, 16, WlShmFormat.Xrgb8888);

            shot.Frame.Copy (buffer);

            var error = Assert.Throws<WaylandProtocolException> (() => _connection.Roundtrip ());
            // Error 1 is invalid_buffer.
            Assert.Matches ("error 1\\b|code 1\\b|invalid|size and format", error.Message);
        }
    }
}
