using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Majorsilence.Compositor.XWayland;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    // X11 programs at a fraction: they are given the screen's own pixels. A screen of 1000 by 750 pixels,
    // at one and a quarter. Where Xwayland is not installed there is nothing to check.
    public sealed partial class XScalingTests : IDisposable
    {
        private const byte ButtonPressed = 4;
        private const uint PressMask = 4;

        private readonly CompositorHost _host = new (800, 600, 1.25);
        private readonly XServer? _server;
        private readonly byte[] _event = new byte[32];

        public XScalingTests () => _server = _host.Invoke (() => XServer.TryStart (_host.Compositor));

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Do (_ => _server?.Dispose ());
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private static void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (15), "Timed out.");
                Thread.Sleep (10);
            }
        }

        private T On<T> (Func<Compositor, T> ask) => _host.Invoke (() => ask (_host.Compositor));

        private Xcb Connect ()
        {
            using var socket = new Socket (AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect (new UnixDomainSocketEndPoint ($"/tmp/.X11-unix/X{_server!.Number}"));
            return new Xcb (Duplicate ((int) socket.Handle));
        }

        // The size the X server has a window at, as it tells the program.
        private SKSizeI Told (Xcb program, SKSizeI expected)
        {
            var last = default (SKSizeI);
            Until (() => {
                while (program.Poll (_event))
                    if ((_event[0] & 0x7f) == Xcb.ConfigureNotify)
                        last = new SKSizeI (BitConverter.ToUInt16 (_event, 20), BitConverter.ToUInt16 (_event, 22));
                return last == expected;
            });
            return last;
        }

        private static string Resources (Xcb program) => Encoding.UTF8.GetString (program.Property (program.Root, program.Atom ("RESOURCE_MANAGER")));

        [Fact]
        public void AnX11WindowIsDrawnPixelForPixel ()
        {
            if (_server is null)
                return;

            using var program = Connect ();
            var window = program.CreateWindow ();
            program.Listen (window, PressMask | 0x20000);
            program.Configure (window, 12, [500, 250]);
            program.Map (window);
            program.Flush ();
            Until (() => On (c => c.Toplevels.Count == 1 && c.Active is not null));

            // 500 pixels of its own are 400 of ours.
            Assert.Equal (new SKSizeI (400, 200), On (c => new SKSizeI (c.Toplevels[0].Geometry.Width, c.Toplevels[0].Geometry.Height)));
            Assert.Contains ("Xft.dpi:\t120", Resources (program), StringComparison.Ordinal);
            Assert.Contains ("Xcursor.size:\t30", Resources (program), StringComparison.Ordinal);

            // Where it is clicked is said in its own pixels.
            _host.Do (c => {
                c.Toplevels[0].MoveTo (new SKPointI (40, 80));
                c.ScheduleFrame ();
            });
            var at = default ((int X, int Y));
            Until (() => {
                _host.Do (c => {
                    c.Seat.PointerMoved (140, 130);
                    c.Seat.PointerButton (0x110, true);
                    c.Seat.PointerButton (0x110, false);
                });
                while (program.Poll (_event))
                    if ((_event[0] & 0x7f) == ButtonPressed)
                        at = (BitConverter.ToInt16 (_event, 24), BitConverter.ToInt16 (_event, 26));
                return at != default;
            });
            Assert.Equal ((125, 62), (at.X, at.Y - at.Y % 2));

            // Filling the screen, it has all its pixels.
            _host.Do (c => ((X11Window) c.Toplevels[0]).SetFullscreen (true));
            Told (program, new SKSizeI (1000, 750));
        }

        [Fact]
        public void AChangeOfScaleKeepsTheWindowsSizeOnScreen ()
        {
            if (_server is null)
                return;

            using var program = Connect ();
            var window = program.CreateWindow ();
            program.Listen (window, 0x20000);
            program.Configure (window, 12, [500, 250]);
            program.Map (window);
            program.Flush ();
            Until (() => On (c => c.Toplevels.Count == 1));

            _host.Do (c => c.SetScale (2));
            Told (program, new SKSizeI (800, 400));
            Assert.Contains ("Xft.dpi:\t192", Resources (program), StringComparison.Ordinal);

            // Stretched instead, its units are ours.
            _host.Do (c => c.SharpX11 = false);
            Told (program, new SKSizeI (400, 200));
            Assert.Contains ("Xft.dpi:\t96", Resources (program), StringComparison.Ordinal);
        }

        [Fact]
        public void OnAScreenOfAnotherScaleAnX11WindowStillFillsIt ()
        {
            if (_server is null)
                return;

            _host.Do (c => c.AddOutput ("HEADLESS-2", 400, 300));
            using var program = Connect ();
            var window = program.CreateWindow ();
            program.Listen (window, 0x20000);
            program.Configure (window, 12, [100, 100]);
            program.Map (window);
            program.Flush ();
            Until (() => On (c => c.Toplevels.Count == 1));

            // The X server has one scale for all, the first screen's: 400 by 300 are 500 by 375 of its units.
            _host.Do (c => {
                c.Toplevels[0].MoveTo (new SKPointI (820, 40));
                ((X11Window) c.Toplevels[0]).SetFullscreen (true);
            });
            Told (program, new SKSizeI (500, 375));

            // With the other screen first the X server counts in its units, and the window has its pixels.
            _host.Do (c => c.Reorder (c.Outputs.Reverse ().ToList ()));
            Told (program, new SKSizeI (400, 300));
        }

        [LibraryImport ("libc", EntryPoint = "dup")]
        private static partial int Duplicate (int descriptor);
    }
}
