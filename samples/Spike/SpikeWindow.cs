using Majorsilence.Wayland;
using Majorsilence.Wayland.Protocols;
using SkiaSharp;

namespace Spike
{
    internal sealed class SpikeWindow : IDisposable
    {
        private readonly WaylandConnection _connection = WaylandConnection.Connect ();
        private readonly Dictionary<string, (uint Name, uint Version)> _globals = new ();

        private WlRegistry _registry = null!;
        private WlShm _shm = null!;
        private WlSurface _surface = null!;
        private WlBuffer? _buffer;
        private SharedMemory? _memory;
        private int _width = 480, _height = 320;
        private int _drawnWidth, _drawnHeight;
        private bool _closed, _presented;

        public int Run (bool smoke)
        {
            _registry = _connection.Display.GetRegistry ();
            _registry.Global += (name, iface, version) => _globals[iface] = (name, version);
            _connection.Roundtrip ();

            var compositor = Bind<WlCompositor> (4);
            _shm = Bind<WlShm> (1);
            var wmBase = Bind<XdgWmBase> (1);
            wmBase.Ping += wmBase.Pong;

            _surface = compositor.CreateSurface ();
            var xdgSurface = wmBase.GetXdgSurface (_surface);
            xdgSurface.Configure += serial => {
                xdgSurface.AckConfigure (serial);
                if (_width != _drawnWidth || _height != _drawnHeight)
                    Draw ();
                else
                    _surface.Commit ();
            };

            var toplevel = xdgSurface.GetToplevel ();
            toplevel.Configure += (width, height, _) => {
                if (width > 0 && height > 0)   // zero means "you choose"
                    (_width, _height) = (width, height);
            };
            toplevel.Close += () => _closed = true;
            toplevel.SetTitle ("Majorsilence.Wayland spike");
            toplevel.SetAppId ("com.majorsilence.wayland.spike");

            // The first commit has no buffer: it asks for the initial configure.
            _surface.Commit ();

            var deadline = Environment.TickCount64 + 10_000;
            while (!_closed) {
                if (!smoke) {
                    _connection.Dispatch ();
                    continue;
                }

                if (_presented) {
                    // Any protocol error caused by the buffer arrives before this returns.
                    _connection.Roundtrip ();
                    Console.WriteLine ($"OK: presented a {_drawnWidth}x{_drawnHeight} frame.");
                    return 0;
                }

                if (Environment.TickCount64 > deadline)
                    throw new TimeoutException ("No frame was presented within 10 seconds.");
                _connection.Dispatch (500);
            }

            return 0;
        }

        public void Dispose ()
        {
            _memory?.Dispose ();
            _connection.Dispose ();
        }

        private T Bind<T> (uint version) where T : WaylandProxy, IWaylandProxy<T>
        {
            if (!_globals.TryGetValue (T.InterfaceName, out var global))
                throw new InvalidOperationException ($"The compositor does not offer {T.InterfaceName}.");
            if (global.Version < version)
                throw new InvalidOperationException ($"{T.InterfaceName} version {version} is required, found {global.Version}.");

            return _registry.Bind<T> (global.Name, version);
        }

        private void Draw ()
        {
            var stride = checked (_width * 4);
            var size = checked (stride * _height);

            var memory = new SharedMemory (size);
            Paint (memory.Address, stride);

            var pool = _shm.CreatePool (memory.Descriptor, size);
            var buffer = pool.CreateBuffer (0, _width, _height, stride, WlShmFormat.Argb8888);
            pool.Destroy ();   // the buffer keeps the memory alive

            _surface.Attach (buffer, 0, 0);
            _surface.Damage (0, 0, _width, _height);
            _surface.Frame ().Done += _ => _presented = true;
            _surface.Commit ();

            // The new buffer has replaced the old one. Each frame has its own memory, so the spike never
            // writes into pixels the compositor might still be reading.
            _buffer?.Destroy ();
            _memory?.Dispose ();
            (_buffer, _memory) = (buffer, memory);
            (_drawnWidth, _drawnHeight) = (_width, _height);
        }

        private void Paint (nint pixels, int stride)
        {
            // wl_shm ARGB8888 is BGRA in memory on little-endian: the format Majorsilence.Forms renders in.
            var info = new SKImageInfo (_width, _height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var surface = SKSurface.Create (info, pixels, stride)
                ?? throw new InvalidOperationException ("Skia could not draw into the shared buffer.");

            var canvas = surface.Canvas;
            canvas.Clear (new SKColor (0x1e, 0x29, 0x3b));

            using var paint = new SKPaint { Color = new SKColor (0x38, 0xbd, 0xf8), IsAntialias = true };
            canvas.DrawRoundRect (new SKRect (24, 24, _width - 24, _height - 24), 16, 16, paint);

            using var font = new SKFont (SKTypeface.Default, 20);
            paint.Color = SKColors.Black;
            canvas.DrawText ("C# on Wayland, Native AOT", _width / 2f, _height / 2f, SKTextAlign.Center, font, paint);
            canvas.Flush ();
        }
    }
}
