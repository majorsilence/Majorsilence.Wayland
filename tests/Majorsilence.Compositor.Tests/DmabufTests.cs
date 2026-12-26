using System.Diagnostics;
using System.Runtime.InteropServices;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Protocols;
using Microsoft.Win32.SafeHandles;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    public sealed partial class DmabufTests
    {
        private const uint Xrgb = 0x34325258;

        // Stands in for a graphics card: a "dmabuf" is any file, read as it is.
        private sealed class FakeGpu : IGpu
        {
            public int Held;

            public ulong Device => 0x1234;

            public IReadOnlyList<(uint Format, ulong Modifier)> Formats => [(Xrgb, 0), (0x34325241, 0)];

            public IGpuBuffer? Import (DmabufDescription description)
            {
                var plane = description.Planes[0];
                if (plane.Stride < description.Width * 4)
                    return null;

                var pixels = new byte[description.Width * description.Height * 4];
                using var file = new SafeFileHandle (plane.Descriptor, ownsHandle: false);
                for (var y = 0; y < description.Height; y++)
                    _ = RandomAccess.Read (file, pixels.AsSpan (y * description.Width * 4, description.Width * 4), plane.Offset + y * plane.Stride);
                Held++;
                return new Imported (this, description, pixels);
            }

            public void Dispose () { }

            private sealed class Imported (FakeGpu gpu, DmabufDescription description, byte[] pixels) : IGpuBuffer
            {
                public int Width => description.Width;
                public int Height => description.Height;
                public uint Format => description.Format;

                public bool Read (SKBitmap target)
                {
                    Marshal.Copy (pixels, 0, target.GetPixels (), pixels.Length);
                    return true;
                }

                public void Dispose () => gpu.Held--;
            }
        }

        private sealed class Client : IDisposable
        {
            public readonly CompositorHost Host;
            public readonly WaylandConnection Connection;
            private readonly Dictionary<string, (uint Name, uint Version)> _globals = new ();
            private readonly WlRegistry _registry;

            public Client (Func<IGpu?>? gpu, bool composeOnGpu = false)
            {
                Host = new CompositorHost (gpu: gpu, composeOnGpu: composeOnGpu);
                Connection = Host.Connect ();
                _registry = Connection.Display.GetRegistry ();
                _registry.Global += (name, iface, version) => _globals[iface] = (name, version);
                Connection.Roundtrip ();
            }

            public bool Offers (string iface) => _globals.ContainsKey (iface);

            public ZwpLinuxDmabufV1 Dmabuf => _registry.Bind<ZwpLinuxDmabufV1> (_globals["zwp_linux_dmabuf_v1"].Name, 4);

            // A toplevel ready for its first buffer.
            public WlSurface Window ()
            {
                var surface = _registry.Bind<WlCompositor> (_globals["wl_compositor"].Name, 6).CreateSurface ();
                var shellSurface = _registry.Bind<XdgWmBase> (_globals["xdg_wm_base"].Name, 6).GetXdgSurface (surface);
                shellSurface.GetToplevel ();
                shellSurface.Configure += shellSurface.AckConfigure;
                surface.Commit ();
                Connection.Roundtrip ();
                return surface;
            }

            public WlBuffer Buffer (SharedMemory memory, int size, WlShmFormat format)
            {
                var pool = _registry.Bind<WlShm> (_globals["wl_shm"].Name, 1).CreatePool (memory.Descriptor, memory.Size);
                var buffer = pool.CreateBuffer (0, size, size, size * 4, format);
                pool.Destroy ();
                return buffer;
            }

            public void Show (WlSurface surface, WlBuffer buffer)
            {
                surface.Attach (buffer, 0, 0);
                surface.Commit ();
                Connection.Roundtrip ();
            }

            public void Shows (int x, int y, SKColor color)
            {
                var clock = Stopwatch.StartNew ();
                while (Host.Pixel (x, y) != color) {
                    Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), $"{x},{y} is {Host.Pixel (x, y)}, not {color}.");
                    Thread.Sleep (10);
                }
            }

            public void Dispose ()
            {
                var failures = Host.Failures.ToArray ();
                Host.Dispose ();
                Assert.Empty (failures);
            }
        }

        private static unsafe SharedMemory Solid (int width, int height, uint color)
        {
            var memory = new SharedMemory (width * height * 4);
            new Span<uint> ((void*) memory.Address, width * height).Fill (color);
            return memory;
        }

        private static ZwpLinuxBufferParamsV1 Params (ZwpLinuxDmabufV1 dmabuf, SharedMemory memory, int width)
        {
            var parameters = dmabuf.CreateParams ();
            parameters.Add (memory.Descriptor, 0, 0, (uint) width * 4, 0, 0);
            return parameters;
        }

        private static int OpenDescriptors () => Directory.GetFileSystemEntries ("/proc/self/fd").Length;

        [Fact]
        public void NothingIsOfferedWithoutAGraphicsCard ()
        {
            using var client = new Client (null);

            Assert.False (client.Offers ("zwp_linux_dmabuf_v1"));
        }

        [Fact]
        public void ABufferFromTheGpuIsShown ()
        {
            var gpu = new FakeGpu ();
            using var client = new Client (() => gpu);
            var dmabuf = client.Dmabuf;
            var surface = client.Window ();
            using var red = Solid (8, 8, 0x00ff0000);
            using var lime = Solid (8, 8, 0x0000ff00);

            var immediate = Params (dmabuf, red, 8).CreateImmed (8, 8, Xrgb, 0);
            client.Show (surface, immediate);
            client.Shows (7, 7, SKColors.Red);

            // The other way of asking: the compositor makes the buffer.
            var parameters = Params (dmabuf, lime, 8);
            WlBuffer? created = null;
            parameters.Created += buffer => created = buffer;
            parameters.CreateRequest (8, 8, Xrgb, 0);
            client.Connection.Roundtrip ();
            client.Show (surface, created!);
            client.Shows (7, 7, SKColors.Lime);

            immediate.Destroy ();
            created!.Destroy ();
            client.Connection.Roundtrip ();
            Assert.Equal (0, client.Host.Invoke (() => gpu.Held));
        }

        [Fact]
        public void NoDescriptorsAreLeftOpen ()
        {
            var gpu = new FakeGpu ();
            using var client = new Client (() => gpu);
            var dmabuf = client.Dmabuf;
            using var memory = Solid (4, 4, 0);
            void Cycle ()
            {
                Params (dmabuf, memory, 4).CreateImmed (4, 4, Xrgb, 0).Destroy ();
                // Parameters thrown away unused.
                Params (dmabuf, memory, 4).Destroy ();
                client.Connection.Roundtrip ();
            }

            Cycle ();
            var before = OpenDescriptors ();
            for (var i = 0; i < 100; i++)
                Cycle ();

            // Other tests running alongside account for a few.
            Assert.InRange (OpenDescriptors () - before, -50, 50);
        }

        [Fact]
        public void WhatCannotBeImportedIsSaidToHaveFailed ()
        {
            var gpu = new FakeGpu ();
            using var client = new Client (() => gpu);
            using var memory = Solid (4, 4, 0);
            var parameters = client.Dmabuf.CreateParams ();
            parameters.Add (memory.Descriptor, 0, 0, 1, 0, 0);
            var failed = false;
            parameters.Failed += () => failed = true;

            parameters.CreateRequest (4, 4, Xrgb, 0);
            client.Connection.Roundtrip ();

            Assert.True (failed);
        }

        [Theory]
        [InlineData ("plane given twice")]
        [InlineData ("no planes")]
        [InlineData ("format not offered")]
        [InlineData ("no size")]
        [InlineData ("used twice")]
        [InlineData ("cannot be imported")]
        public void MistakesEndTheConnection (string mistake)
        {
            var gpu = new FakeGpu ();
            using var client = new Client (() => gpu);
            using var memory = Solid (4, 4, 0);
            var dmabuf = client.Dmabuf;
            var parameters = mistake == "no planes" ? dmabuf.CreateParams () : Params (dmabuf, memory, mistake == "cannot be imported" ? 0 : 4);
            if (mistake == "plane given twice")
                parameters.Add (memory.Descriptor, 0, 0, 16, 0, 0);
            if (mistake == "used twice")
                parameters.CreateImmed (4, 4, Xrgb, 0);

            parameters.CreateImmed (mistake == "no size" ? 0 : 4, 4, mistake == "format not offered" ? 1u : Xrgb, 0);

            Assert.Throws<WaylandProtocolException> (() => client.Connection.Roundtrip ());
        }

        [Fact]
        public void FeedbackNamesTheDeviceAndTheFormats ()
        {
            using var client = new Client (() => new FakeGpu ());
            var feedback = client.Dmabuf.GetDefaultFeedback ();
            var table = new ulong[4];
            var device = 0ul;
            var indices = Array.Empty<ushort> ();
            feedback.FormatTable += (descriptor, size) => {
                using var file = new SafeFileHandle (descriptor, ownsHandle: true);
                Assert.Equal (32u, size);
                _ = RandomAccess.Read (file, MemoryMarshal.AsBytes (table.AsSpan ()), 0);
            };
            feedback.MainDevice += bytes => device = MemoryMarshal.Read<ulong> (bytes);
            feedback.TrancheFormats += bytes => indices = MemoryMarshal.Cast<byte, ushort> (bytes).ToArray ();

            client.Connection.Roundtrip ();

            Assert.Equal (0x1234ul, device);
            Assert.Equal (new ulong[] { Xrgb, 0, 0x34325241, 0 }, table);
            Assert.Equal (new ushort[] { 0, 1 }, indices);
        }

        private static void NeedsAGraphicsCard ()
        {
            using var probe = EglGpu.TryCreate ();
            if (probe is null || !probe.TryStartDrawing ())
                Assert.Skip ("No usable GPU here.");
        }

        [Theory]
        [InlineData (false)]
        [InlineData (true)]
        public unsafe void ARealGraphicsCardImportsWhatItAllocated (bool composeOnGpu)
        {
            NeedsAGraphicsCard ();

            EglGpu? gpu = null;
            using var client = new Client (() => gpu = EglGpu.TryCreate (), composeOnGpu);
            using var node = new FileStream (gpu!.Path, FileMode.Open, FileAccess.ReadWrite);
            var device = gbm_create_device ((int) node.SafeFileHandle.DangerousGetHandle ());
            // Linear, so that it can be painted from here.
            var buffer = gbm_bo_create (device, 64, 64, Xrgb, 1 << 4);
            Assert.NotEqual (0, buffer);
            uint stride;
            nint mapping = 0;
            var pixels = (byte*) gbm_bo_map (buffer, 0, 0, 64, 64, 2, &stride, &mapping);
            // Red above, blue below, to catch it being read upside down.
            for (var y = 0; y < 64; y++)
                new Span<uint> (pixels + y * stride, 64).Fill (y < 32 ? 0x00ff0000u : 0x000000ffu);
            gbm_bo_unmap (buffer, mapping);

            var descriptor = gbm_bo_get_fd (buffer);
            var modifier = gbm_bo_get_modifier (buffer);
            var parameters = client.Dmabuf.CreateParams ();
            parameters.Add (descriptor, 0, 0, gbm_bo_get_stride (buffer), (uint) (modifier >> 32), (uint) modifier);
            client.Show (client.Window (), parameters.CreateImmed (64, 64, Xrgb, 0));

            client.Shows (10, 10, SKColors.Red);
            client.Shows (10, 50, SKColors.Blue);
            using var closing = new SafeFileHandle (descriptor, ownsHandle: true);
            gbm_bo_destroy (buffer);
            gbm_device_destroy (device);
        }

        [Fact]
        public void SharedMemoryIsDrawnByTheGpuAsItIsInMemory ()
        {
            NeedsAGraphicsCard ();
            using var client = new Client (EglGpu.TryCreate, composeOnGpu: true);
            var surface = client.Window ();
            // Half see-through white, over the desktop's colour.
            using var veil = Solid (8, 8, 0x80808080);
            using var red = Solid (8, 8, 0x00ff0000);

            client.Show (surface, client.Buffer (veil, 8, WlShmFormat.Argb8888));
            client.Shows (7, 7, new SKColor (0x99, 0xa0, 0xaa));

            // The same surface again: what was uploaded for it must not be shown once more.
            client.Show (surface, client.Buffer (red, 8, WlShmFormat.Xrgb8888));
            client.Shows (7, 7, SKColors.Red);
            client.Shows (20, 20, new SKColor (0x33, 0x41, 0x55));
        }

        [LibraryImport ("libgbm.so.1")]
        private static partial nint gbm_create_device (int descriptor);

        [LibraryImport ("libgbm.so.1")]
        private static partial void gbm_device_destroy (nint device);

        [LibraryImport ("libgbm.so.1")]
        private static partial nint gbm_bo_create (nint device, uint width, uint height, uint format, uint flags);

        [LibraryImport ("libgbm.so.1")]
        private static unsafe partial nint gbm_bo_map (nint buffer, uint x, uint y, uint width, uint height, uint flags, uint* stride, nint* mapping);

        [LibraryImport ("libgbm.so.1")]
        private static partial void gbm_bo_unmap (nint buffer, nint mapping);

        [LibraryImport ("libgbm.so.1")]
        private static partial int gbm_bo_get_fd (nint buffer);

        [LibraryImport ("libgbm.so.1")]
        private static partial uint gbm_bo_get_stride (nint buffer);

        [LibraryImport ("libgbm.so.1")]
        private static partial ulong gbm_bo_get_modifier (nint buffer);

        [LibraryImport ("libgbm.so.1")]
        private static partial void gbm_bo_destroy (nint buffer);
    }
}
