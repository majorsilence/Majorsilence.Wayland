using Xunit;
using C = Majorsilence.Wayland.Protocols;
using S = Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Wayland.Server.Tests
{
    public sealed class SharedMemoryTests : IDisposable
    {
        private readonly ServerHost _host = new ();
        private readonly List<S.WlBuffer?> _attached = new ();

        public void Dispose () => _host.Dispose ();

        private (WaylandConnection Connection, C.WlSurface Surface, C.WlShm Shm) Client (Action<S.WlBuffer> attached)
        {
            _host.Invoke (() => {
                _host.Server.InitializeSharedMemory ();
                _host.Server.InitializeSharedMemory ();
                _host.Server.CreateGlobal<S.WlCompositor> (6, compositor => compositor.CreateSurface += surface =>
                    surface.Attach += (buffer, _, _) => {
                        _attached.Add (buffer);
                        if (buffer is not null)
                            attached (buffer);
                    });
            });

            var (connection, _) = _host.Connect ();
            var registry = connection.Display.GetRegistry ();
            var names = new Dictionary<string, List<uint>> ();
            registry.Global += (name, iface, _) => {
                if (!names.TryGetValue (iface, out var list))
                    names[iface] = list = new List<uint> ();
                list.Add (name);
            };
            connection.Roundtrip ();

            var compositor = registry.Bind<C.WlCompositor> (Assert.Single (names["wl_compositor"]), 6);
            var shm = registry.Bind<C.WlShm> (Assert.Single (names["wl_shm"]), 1);
            return (connection, compositor.CreateSurface (), shm);
        }

        private static C.WlBuffer Buffer (C.WlShm shm, SharedMemory memory, int width, int height, int stride)
        {
            var pool = shm.CreatePool (memory.Descriptor, memory.Size);
            var buffer = pool.CreateBuffer (0, width, height, stride, C.WlShmFormat.Xrgb8888);
            pool.Destroy ();
            return buffer;
        }

        [Fact]
        public void TheCompositorReadsTheClientsPixelsAndReleasesTheBuffer ()
        {
            (int, int, int, S.WlShmFormat)? shape = null;
            byte[]? pixels = null;
            var (connection, surface, shm) = Client (buffer => {
                Assert.True (buffer.TryAccessSharedMemory (out var access));
                using (access) {
                    shape = (access.Width, access.Height, access.Stride, access.Format);
                    pixels = access.Pixels.ToArray ();
                }

                buffer.Release ();
            });
            using var memory = new SharedMemory (64);
            for (var i = 0; i < 64; i++)
                memory.AsSpan ()[i] = (byte) i;
            var buffer = Buffer (shm, memory, 2, 3, 12);
            var released = false;
            buffer.Release += () => released = true;

            surface.Attach (buffer, 0, 0);
            connection.Roundtrip ();

            Assert.True (released);
            Assert.Equal ((2, 3, 12, S.WlShmFormat.Xrgb8888), shape);
            Assert.Equal (Enumerable.Range (0, 36).Select (i => (byte) i), pixels);
            Assert.Empty (_host.Failures);
        }

        [Fact]
        public void ABufferIsOneObjectUntilTheClientDestroysIt ()
        {
            var (connection, surface, shm) = Client (_ => { });
            using var memory = new SharedMemory (64);
            var buffer = Buffer (shm, memory, 2, 2, 8);

            surface.Attach (buffer, 0, 0);
            surface.Attach (buffer, 0, 0);
            surface.Attach (null, 0, 0);
            connection.Roundtrip ();

            var seen = _host.Invoke (() => _attached.ToList ());
            Assert.NotNull (seen[0]);
            Assert.Same (seen[0], seen[1]);
            Assert.Null (seen[2]);

            var gone = false;
            _host.Invoke (() => seen[0]!.Destroyed += () => gone = true);
            buffer.Destroy ();
            connection.Roundtrip ();

            Assert.True (_host.Invoke (() => gone));
            Assert.False (_host.Invoke (() => seen[0]!.TryAccessSharedMemory (out _)));
        }

        [Fact]
        public void ABufferWithRowsTooShortIsAProtocolError ()
        {
            bool? opened = null;
            var (connection, surface, shm) = Client (buffer => opened = buffer.TryAccessSharedMemory (out _));
            using var memory = new SharedMemory (64);

            surface.Attach (Buffer (shm, memory, 4, 2, 8), 0, 0);

            Assert.Throws<WaylandProtocolException> (() => connection.Roundtrip (2000));
            Assert.False (_host.Invoke (() => opened));
        }

        [Fact]
        public void AClientThatShrinksItsFileIsDisconnectedWithoutCrashingTheCompositor ()
        {
            var sum = -1;
            SharedMemory? memory = null;
            var (connection, surface, shm) = Client (buffer => {
                Assert.Equal (0, LibC.Ftruncate (memory!.Descriptor, 0));
                Assert.True (buffer.TryAccessSharedMemory (out var access));
                using (access) {
                    sum = 0;
                    foreach (var value in access.Pixels)
                        sum += value;
                }
            });
            using var allocated = memory = new SharedMemory (8192);
            memory.AsSpan ().Fill (7);

            surface.Attach (Buffer (shm, memory, 32, 64, 128), 0, 0);

            Assert.Throws<WaylandProtocolException> (() => connection.Roundtrip (2000));
            Assert.Equal (0, _host.Invoke (() => sum));
            var (other, _) = _host.Connect ();
            other.Roundtrip ();
        }
    }
}
