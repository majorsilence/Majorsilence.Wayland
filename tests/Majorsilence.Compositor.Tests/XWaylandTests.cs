using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Majorsilence.Compositor.XWayland;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    // With a real Xwayland, and an X11 program of the test's own. Where Xwayland is not installed there is
    // nothing to check.
    public sealed partial class XWaylandTests : IDisposable
    {
        private const uint KeyPressed = 1;
        private readonly CompositorHost _host = new (800, 600);
        private readonly XServer? _server;

        public XWaylandTests () => _server = _host.Invoke (() => XServer.TryStart (_host.Compositor));

        public void Dispose ()
        {
            _host.Do (_ => _server?.Dispose ());
            _host.Dispose ();
        }

        private static void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (15), "Timed out.");
                Thread.Sleep (10);
            }
        }

        // Connecting is what starts the server.
        private Xcb Connect ()
        {
            using var socket = new Socket (AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect (new UnixDomainSocketEndPoint ($"/tmp/.X11-unix/X{_server!.Number}"));
            return new Xcb (Duplicate ((int) socket.Handle));
        }

        private T On<T> (Func<Compositor, T> ask) => _host.Invoke (() => ask (_host.Compositor));

        [Fact]
        public void AnX11WindowIsShownTypedIntoAndClosed ()
        {
            if (_server is null)
                return;

            using var program = Connect ();
            var window = program.CreateWindow ();
            program.SetText (window, Xcb.AtomWmName, Xcb.AtomString, "Old style");
            program.Listen (window, KeyPressed);
            program.Map (window);
            program.Flush ();

            Until (() => On (c => c.Toplevels.Count == 1));
            Assert.Equal ("Old style", On (c => c.Toplevels[0].Title));
            var id = On (c => c.Toplevels[0].Id);

            // A change of name is followed.
            program.SetText (window, program.Atom ("_NET_WM_NAME"), program.Atom ("UTF8_STRING"), "Nöw");
            program.Flush ();
            Until (() => On (c => c.Toplevels[0].Title == "Nöw"));

            // It has the keyboard, on both sides.
            Until (() => program.Numbers (program.Root, program.Atom ("_NET_ACTIVE_WINDOW")) is [var active] && active == window);
            var heard = new byte[32];
            Until (() => {
                _host.Do (c => {
                    c.Seat.Key (30, true);
                    c.Seat.Key (30, false);
                });
                while (program.Poll (heard))
                    // KeyPress of the key X numbers 8 higher.
                    if (heard[0] == 2 && heard[1] == 38)
                        return true;
                return false;
            });

            // It asks for nothing when closed, so is made to go.
            _host.Do (c => c.Toplevels.Single (w => w.Id == id).Close ());
            Until (() => On (c => c.Toplevels.Count == 0));
            Until (() => {
                while (program.Poll (heard)) {
                }

                return program.Broken;
            });
            Assert.Empty (_host.Failures);
        }

        // What comes while the server is being asked something is not announced by the socket afterwards.
        [Fact]
        public void AWindowThatAsksToBeShownWhileTheServerIsBeingAskedSomethingIsShown ()
        {
            if (_server is null)
                return;

            using var program = Connect ();
            program.Map (program.CreateWindow ());
            program.Flush ();
            Until (() => On (c => c.Toplevels.Count == 1));
            // Until nothing more is being said about the first.
            Thread.Sleep (300);

            var second = program.CreateWindow ();
            _host.Do (c => {
                program.Map (second);
                program.Flush ();
                Thread.Sleep (100);
                _ = ((X11Window) c.Toplevels[0]).ProcessId;
            });
            Until (() => On (c => c.Toplevels.Count == 2));
            Assert.Empty (_host.Failures);
        }

        [Fact]
        public void AMenuThatPlacesItselfIsLeftWhereItIs ()
        {
            if (_server is null)
                return;

            using var program = Connect ();
            var menu = program.CreateWindow ();
            program.OverrideRedirect (menu);
            program.Configure (menu, 15, [120, 90, 60, 40]);
            program.Map (menu);
            program.Flush ();

            Until (() => On (c => c.XPopups.Count == 1));
            Assert.Equal (new SkiaSharp.SKPointI (120, 90), On (c => c.XPopups[0].Position));
            Assert.Equal (0, On (c => c.Toplevels.Count));

            program.Configure (menu, 3, [200, 150]);
            program.Flush ();
            Until (() => On (c => c.XPopups[0].Position == new SkiaSharp.SKPointI (200, 150)));
            Assert.Empty (_host.Failures);
        }

        [Fact]
        public async Task TextIsCopiedFromAnX11ProgramAndToOne ()
        {
            if (_server is null)
                return;

            using var program = Connect ();
            var window = program.CreateWindow ();
            program.Map (window);
            program.Flush ();
            Until (() => On (c => c.Toplevels.Count == 1 && c.Active is not null));

            var clipboard = program.Atom ("CLIPBOARD");
            var utf8 = program.Atom ("UTF8_STRING");
            var heard = new byte[32];
            static uint Word (byte[] e, int at) => BitConverter.ToUInt32 (e, at);

            // Copied in the X11 program, which is then asked for it.
            program.Own (window, clipboard);
            program.Flush ();
            Until (() => {
                while (program.Poll (heard)) {
                    if ((heard[0] & 0x7f) != Xcb.SelectionRequest)
                        continue;

                    var (time, requestor, target, property) = (Word (heard, 4), Word (heard, 12), Word (heard, 20), Word (heard, 24));
                    if (target == program.Atom ("TARGETS"))
                        program.SetNumbers (requestor, property, Xcb.AtomAtom, [utf8]);
                    else
                        program.SetText (requestor, property, utf8, "from X — ünï");
                    program.Answer (requestor, clipboard, target, property, time);
                    program.Flush ();
                }

                return On (c => c.Clipboard.Selection?.Types.Contains ("text/plain;charset=utf-8") == true);
            });

            using var pipe = new AnonymousPipeServerStream (PipeDirection.In);
            _host.Do (c => {
                var write = Duplicate ((int) pipe.ClientSafePipeHandle.DangerousGetHandle ());
                c.Clipboard.Selection!.Send ("text/plain;charset=utf-8", write);
                _ = CloseDescriptor (write);
            });
            pipe.DisposeLocalCopyOfClientHandle ();
            var read = Task.Run (() => new StreamReader (pipe).ReadToEnd ());
            Until (() => {
                while (program.Poll (heard)) {
                    if ((heard[0] & 0x7f) != Xcb.SelectionRequest)
                        continue;

                    var (time, requestor, target, property) = (Word (heard, 4), Word (heard, 12), Word (heard, 20), Word (heard, 24));
                    program.SetText (requestor, property, utf8, "from X — ünï");
                    program.Answer (requestor, clipboard, target, property, time);
                    program.Flush ();
                }

                return read.IsCompleted;
            });
            Assert.Equal ("from X — ünï", await read);

            // Copied elsewhere, and pasted by the X11 program.
            var source = new object ();
            _host.Do (c => c.Clipboard.Set (new Offering (source, ["text/plain;charset=utf-8"], (type, descriptor) => {
                var bytes = Encoding.UTF8.GetBytes ("to X — ünï");
                _ = Write (descriptor, bytes, bytes.Length);
            }, () => { })));
            var into = program.Atom ("PASTED");
            byte[]? pasted = null;
            Until (() => {
                program.Convert (window, clipboard, utf8, into);
                program.Flush ();
                Thread.Sleep (50);
                while (program.Poll (heard))
                    if ((heard[0] & 0x7f) == Xcb.SelectionNotify && Word (heard, 20) == into)
                        pasted = program.TakeProperty (window, into, out _);
                return pasted is { Length: > 0 };
            });
            Assert.Equal ("to X — ünï", Encoding.UTF8.GetString (pasted!));
            Assert.Empty (_host.Failures);
        }

        [Fact]
        public void AFramelessWindowTheSizeOfTheScreenFillsIt ()
        {
            if (_server is null)
                return;

            using var program = Connect ();
            var game = program.CreateWindow ();
            // Motif's way of asking for no frame.
            program.SetNumbers (game, program.Atom ("_MOTIF_WM_HINTS"), program.Atom ("_MOTIF_WM_HINTS"), [2, 0, 0, 0, 0]);
            program.Configure (game, 12, [800, 600]);
            program.Map (game);
            program.Flush ();
            Until (() => On (c => c.Toplevels.Count == 1));
            Assert.True (On (c => c.Toplevels[0].IsFullscreen));
            Assert.Equal (default, On (c => c.Toplevels[0].Position));

            // A smaller picture is a window again, and the screen's size fills it once more.
            program.Configure (game, 12, [400, 300]);
            program.Flush ();
            Until (() => On (c => !c.Toplevels[0].IsFullscreen));
            program.Configure (game, 12, [800, 600]);
            program.Flush ();
            Until (() => On (c => c.Toplevels[0].IsFullscreen));
            Assert.Empty (_host.Failures);
        }

        [Fact]
        public void AWindowThatAsksForTheScreenBeforeItIsShownGetsIt ()
        {
            if (_server is null)
                return;

            using var program = Connect ();
            var window = program.CreateWindow ();
            program.SetNumbers (window, program.Atom ("_NET_WM_STATE"), Xcb.AtomAtom, [program.Atom ("_NET_WM_STATE_FULLSCREEN")]);
            program.Map (window);
            program.Flush ();
            Until (() => On (c => c.Toplevels.Count == 1));
            Assert.True (On (c => c.Toplevels[0].IsFullscreen));
            Assert.Empty (_host.Failures);
        }

        [LibraryImport ("libc", EntryPoint = "close")]
        private static partial int CloseDescriptor (int descriptor);

        [LibraryImport ("libc", EntryPoint = "write")]
        private static partial nint Write (int descriptor, byte[] bytes, nint count);

        [LibraryImport ("libc", EntryPoint = "dup")]
        private static partial int Duplicate (int descriptor);
    }
}
