using Majorsilence.Wayland;
using SkiaSharp;

namespace Spike
{
    internal sealed class SpikeWindow : IDisposable
    {
        private const uint FormatArgb8888 = 0;

        private readonly WaylandConnection _connection = WaylandConnection.Connect ();
        private readonly Dictionary<string, (uint Name, uint Version)> _globals = new ();

        private uint _compositor, _shm, _wmBase, _surface, _xdgSurface, _toplevel;
        private uint _buffer;
        private SharedMemory? _memory;
        private int _width = 480, _height = 320;
        private int _drawnWidth, _drawnHeight;
        private bool _closed, _presented;

        public int Run (bool smoke)
        {
            var registry = _connection.CreateObject (OnRegistry);
            Writer.Begin (WaylandConnection.DisplayId, 1).UInt (registry);   // wl_display.get_registry
            _connection.Send ();
            _connection.Roundtrip ();

            _compositor = Bind (registry, "wl_compositor", 4);
            _shm = Bind (registry, "wl_shm", 1);
            _wmBase = Bind (registry, "xdg_wm_base", 1, OnWmBase);

            _surface = _connection.CreateObject ();
            Writer.Begin (_compositor, 0).UInt (_surface);                   // create_surface
            _connection.Send ();

            _xdgSurface = _connection.CreateObject (OnXdgSurface);
            Writer.Begin (_wmBase, 2).UInt (_xdgSurface).UInt (_surface);    // get_xdg_surface
            _connection.Send ();

            _toplevel = _connection.CreateObject (OnToplevel);
            Writer.Begin (_xdgSurface, 1).UInt (_toplevel);                  // get_toplevel
            _connection.Send ();

            Writer.Begin (_toplevel, 2).String ("Majorsilence.Wayland spike"); // set_title
            _connection.Send ();
            Writer.Begin (_toplevel, 3).String ("com.majorsilence.wayland.spike"); // set_app_id
            _connection.Send ();

            // The first commit has no buffer: it asks for the initial configure.
            Commit ();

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

        private WaylandMessageWriter Writer => _connection.Writer;

        private uint Bind (uint registry, string name, uint version, WaylandEventListener? handler = null)
        {
            if (!_globals.TryGetValue (name, out var global))
                throw new InvalidOperationException ($"The compositor does not offer {name}.");
            if (global.Version < version)
                throw new InvalidOperationException ($"{name} version {version} is required, found {global.Version}.");

            var id = _connection.CreateObject (handler);
            // wl_registry.bind has an untyped new_id: interface name and version precede the id.
            Writer.Begin (registry, 0).UInt (global.Name).String (name).UInt (version).UInt (id);
            _connection.Send ();
            return id;
        }

        private void OnRegistry (ushort opcode, ReadOnlySpan<byte> body)
        {
            if (opcode != 0)   // global
                return;

            var reader = new WaylandMessageReader (body);
            var name = reader.UInt ();
            var iface = reader.String ()!;
            _globals[iface] = (name, reader.UInt ());
        }

        private void OnWmBase (ushort opcode, ReadOnlySpan<byte> body)
        {
            if (opcode != 0)   // ping
                return;

            Writer.Begin (_wmBase, 3).UInt (new WaylandMessageReader (body).UInt ());   // pong
            _connection.Send ();
        }

        private void OnToplevel (ushort opcode, ReadOnlySpan<byte> body)
        {
            var reader = new WaylandMessageReader (body);
            switch (opcode) {
                case 0: {   // configure: zero means "you choose"
                    var width = reader.Int ();
                    var height = reader.Int ();
                    if (width > 0 && height > 0)
                        (_width, _height) = (width, height);
                    break;
                }
                case 1:     // close
                    _closed = true;
                    break;
            }
        }

        private void OnXdgSurface (ushort opcode, ReadOnlySpan<byte> body)
        {
            if (opcode != 0)   // configure
                return;

            Writer.Begin (_xdgSurface, 4).UInt (new WaylandMessageReader (body).UInt ());   // ack_configure
            _connection.Send ();

            if (_width != _drawnWidth || _height != _drawnHeight)
                Draw ();
            else
                Commit ();
        }

        private void Draw ()
        {
            var stride = checked (_width * 4);
            var size = checked (stride * _height);

            var memory = new SharedMemory (size);
            Paint (memory.Address, stride);

            var pool = _connection.CreateObject ();
            Writer.Begin (_shm, 0).UInt (pool).Descriptor (memory.Descriptor).Int (size);   // create_pool
            _connection.Send ();

            var buffer = _connection.CreateObject ();
            Writer.Begin (pool, 0).UInt (buffer).Int (0).Int (_width).Int (_height).Int (stride).UInt (FormatArgb8888);
            _connection.Send ();

            Writer.Begin (pool, 1);   // destroy; the buffer keeps the memory alive
            _connection.Send ();
            _connection.RemoveHandler (pool);

            Writer.Begin (_surface, 1).UInt (buffer).Int (0).Int (0);          // attach
            _connection.Send ();
            Writer.Begin (_surface, 2).Int (0).Int (0).Int (_width).Int (_height);   // damage
            _connection.Send ();

            var frame = _connection.CreateObject ((_, _) => _presented = true);
            Writer.Begin (_surface, 3).UInt (frame);                           // frame
            _connection.Send ();
            Commit ();

            // The new buffer has replaced the old one. Each frame has its own memory, so the spike never
            // writes into pixels the compositor might still be reading.
            if (_buffer != 0) {
                Writer.Begin (_buffer, 0);   // destroy
                _connection.Send ();
                _connection.RemoveHandler (_buffer);
            }

            _memory?.Dispose ();
            (_buffer, _memory) = (buffer, memory);
            (_drawnWidth, _drawnHeight) = (_width, _height);
        }

        private void Commit ()
        {
            Writer.Begin (_surface, 6);
            _connection.Send ();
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
