using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Majorsilence.Compositor.XWayland;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;
using Actions = Majorsilence.Wayland.Protocols.WlDataDeviceManagerDndAction;

namespace Majorsilence.Compositor.Tests
{
    // Dragging between X11 programs and the rest, and pasting more than X takes at once. The X11 program is
    // the test's own, speaking XDND as toolkits do. Where Xwayland is not installed there is nothing to check.
    public sealed partial class XDragTests : IDisposable
    {
        private const uint Button = 0x110;
        private const string Text = "text/plain;charset=utf-8";

        private readonly CompositorHost _host = new (800, 600);
        private readonly XServer? _server;
        private readonly ConcurrentQueue<string> _source = new ();
        private readonly byte[] _event = new byte[32];
        private Thread? _program;
        private volatile bool _stopping;

        public XDragTests () => _server = _host.Invoke (() => XServer.TryStart (_host.Compositor));

        public void Dispose ()
        {
            _stopping = true;
            _program?.Join (3000);
            var failures = _host.Failures.ToArray ();
            _host.Do (_ => _server?.Dispose ());
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private static void Until (Func<bool> condition, WindowSystem? system = null)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (15), "Timed out.");
                if (system is null)
                    Thread.Sleep (10);
                else
                    system.Loop.RunOnce (10);
            }
        }

        private static uint Word (byte[] e, int at) => BitConverter.ToUInt32 (e, at);

        // The next client message of a kind, as its five numbers.
        private uint[] Message (Xcb program, string type, WindowSystem? system = null)
        {
            uint[]? found = null;
            Until (() => {
                while (found is null && program.Poll (_event))
                    if ((_event[0] & 0x7f) == Xcb.ClientMessage && Word (_event, 8) == program.Atom (type))
                        found = Enumerable.Range (0, 5).Select (i => Word (_event, 12 + i * 4)).ToArray ();
                return found is not null;
            }, system);
            return found!;
        }

        // An X11 program with one window, at (20, 20) on screen.
        private (Xcb Program, uint Window) Start (bool takesDrops = false)
        {
            using var socket = new Socket (AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect (new UnixDomainSocketEndPoint ($"/tmp/.X11-unix/X{_server!.Number}"));
            var program = new Xcb (Duplicate ((int) socket.Handle));
            var window = program.CreateWindow ();
            if (takesDrops)
                program.SetNumbers (window, program.Atom ("XdndAware"), Xcb.AtomAtom, [5]);
            program.Configure (window, 12, [200, 150]);
            program.Map (window);
            program.Flush ();
            Until (() => _host.Invoke (() => _host.Compositor.Toplevels.Count == 1 && _host.Compositor.Active is not null));
            _host.Do (c => {
                c.Toplevels[0].MoveTo (new SKPointI (20, 20));
                c.ScheduleFrame ();
            });
            return (program, window);
        }

        private static unsafe Majorsilence.Wayland.Windowing.Toplevel Show (WindowSystem system)
        {
            var window = system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (100, 80);
            window.Render += frame => {
                for (var y = 0; y < frame.Height; y++)
                    new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) SKColors.Red);
            };
            window.Show ();
            Until (() => window.HasFocus, system);
            return window;
        }

        // Where a Wayland window has been put, once it is there.
        private SKPointI Put (int x, int y) => _host.Invoke (() => {
            var window = _host.Compositor.Toplevels.First (w => w is not X11Window);
            window.MoveTo (new SKPointI (x, y));
            _host.Compositor.ScheduleFrame ();
            return window.Origin;
        });

        private void MoveTo (double x, double y) => _host.Do (c => c.Seat.PointerMoved (x, y));

        private void Press (bool down) => _host.Do (c => c.Seat.PointerButton (Button, down));

        // A Wayland program that starts a drag of some text as soon as it is pressed on.
        private void Drag (ManualResetEventSlim shown)
        {
            var system = _host.ConnectWindows ();
            var source = Show (system);
            var pressed = false;
            source.PointerButton += input => pressed |= input.Pressed;
            shown.Set ();
            while (!pressed && !_stopping)
                system.Loop.RunOnce (10);
            if (_stopping)
                return;

            var seat = system.Seats.Single ();
            var data = system.DataDeviceManager!.CreateDataSource ();
            data.Send += (_, fd) => {
                using var pipe = new FileStream (new Microsoft.Win32.SafeHandles.SafeFileHandle (fd, ownsHandle: true), FileAccess.Write);
                pipe.Write (Encoding.UTF8.GetBytes ("to X"));
            };
            data.Cancelled += () => _source.Enqueue ("cancelled");
            data.DndDropPerformed += () => _source.Enqueue ("dropped");
            data.DndFinished += () => _source.Enqueue ("finished");
            data.Offer (Text);
            data.SetActions (Actions.Copy);
            seat.DataDevice!.Proxy.StartDrag (data, source.Surface!, null, seat.LastPressSerial);
            while (!_stopping)
                system.Loop.RunOnce (10);
        }

        private void StartDragging ()
        {
            var shown = new ManualResetEventSlim ();
            _program = new Thread (() => Drag (shown)) { IsBackground = true };
            _program.Start ();
            Assert.True (shown.Wait (5000, TestContext.Current.CancellationToken), "The source did not appear.");
            var at = Put (500, 300);
            MoveTo (at.X + 10, at.Y + 10);
            Press (true);
            Until (() => _host.Invoke (() => _host.Compositor.Clipboard.Dragging));
        }

        [Fact]
        public void WhatIsDraggedFromAWaylandProgramCanBeDroppedOnAnX11One ()
        {
            if (_server is null)
                return;

            var (program, window) = Start (takesDrops: true);
            using var disposed = program;
            StartDragging ();
            MoveTo (100, 90);

            var enter = Message (program, "XdndEnter");
            var source = enter[0];
            Assert.Equal (5u, enter[1] >> 24);
            Assert.Contains (program.Atom ("UTF8_STRING"), enter.Skip (2).Concat (program.Numbers (source, program.Atom ("XdndTypeList"))));
            var position = Message (program, "XdndPosition");
            Assert.Equal (100u << 16 | 90, position[2]);
            Assert.Equal (program.Atom ("XdndActionCopy"), position[4]);

            program.Tell (source, program.Atom ("XdndStatus"), window, 1, 0, 0, program.Atom ("XdndActionCopy"));
            program.Flush ();
            Until (() => _host.Invoke (() => _host.Compositor.Clipboard.DragShape == "copy"));

            Press (false);
            Assert.Equal (source, Message (program, "XdndDrop")[0]);
            var into = program.Atom ("DROPPED");
            program.Convert (window, program.Atom ("XdndSelection"), program.Atom ("UTF8_STRING"), into);
            program.Flush ();
            var got = Array.Empty<byte> ();
            Until (() => {
                while (program.Poll (_event))
                    if ((_event[0] & 0x7f) == Xcb.SelectionNotify && Word (_event, 20) == into)
                        got = program.TakeProperty (window, into, out var _);
                return got.Length > 0;
            });
            Assert.Equal ("to X", Encoding.UTF8.GetString (got));

            program.Tell (source, program.Atom ("XdndFinished"), window, 1, program.Atom ("XdndActionCopy"));
            program.Flush ();
            Until (() => _source.Contains ("finished"));
            Assert.Contains ("dropped", _source);
        }

        [Fact]
        public void LettingGoOverAnX11WindowThatTakesNoDropsCancels ()
        {
            if (_server is null)
                return;

            var (program, _) = Start ();
            using var disposed = program;
            StartDragging ();
            MoveTo (100, 90);
            Until (() => _host.Invoke (() => _host.Compositor.Clipboard.DragShape == "no-drop"));
            Press (false);
            Until (() => _source.Contains ("cancelled"));
        }

        // Presses on the X11 window, takes the selection as a toolkit does, and drags to where nothing of
        // X's is. Returns the window laid over the screen for it to find.
        private uint DragOut (Xcb program, uint window, WindowSystem system, SKPointI to)
        {
            program.Listen (program.Root, Xcb.SubstructureNotify);
            program.Flush ();
            MoveTo (100, 90);
            Press (true);
            program.Own (window, program.Atom ("XdndSelection"));
            program.Flush ();

            uint cover = 0;
            var step = 0;
            Until (() => {
                MoveTo (to.X + 20 + step++ % 2, to.Y + 20);
                while (program.Poll (_event))
                    if ((_event[0] & 0x7f) == Xcb.MapNotify && program.Numbers (Word (_event, 8), program.Atom ("XdndAware")).Length > 0)
                        cover = Word (_event, 8);
                return cover != 0;
            }, system);

            program.Tell (cover, program.Atom ("XdndEnter"), window, 5u << 24, program.Atom ("UTF8_STRING"));
            program.Tell (cover, program.Atom ("XdndPosition"), window, 0, 0, 0, program.Atom ("XdndActionCopy"));
            program.Flush ();
            return cover;
        }

        [Fact]
        public async Task WhatIsDraggedFromAnX11ProgramCanBeDroppedOnAWaylandOne ()
        {
            if (_server is null)
                return;

            var (program, window) = Start ();
            using var disposed = program;
            var system = _host.ConnectWindows ();
            var target = Show (system);
            string? dropped = null;
            target.DragOver += drag => drag.Accept = DragActions.Copy;
            target.Dropped += drag => dropped = drag.ReadText ();
            var cover = DragOut (program, window, system, Put (500, 300));

            // Told that letting go would copy.
            Until (() => Message (program, "XdndStatus", system) is var status && (status[1] & 1) != 0
                && status[4] == program.Atom ("XdndActionCopy"), system);

            Press (false);
            program.Tell (cover, program.Atom ("XdndDrop"), window, 0, 0);
            program.Flush ();

            // Asked for the data, and then told it has been had.
            uint[]? finished = null;
            var reading = Task.Run (() => {
                while (finished is null && !_stopping) {
                    while (program.Poll (_event)) {
                        var type = _event[0] & 0x7f;
                        if (type == Xcb.SelectionRequest) {
                            var (time, requestor, kind, property) = (Word (_event, 4), Word (_event, 12), Word (_event, 20), Word (_event, 24));
                            program.SetText (requestor, property, kind, "from X");
                            program.Answer (requestor, program.Atom ("XdndSelection"), kind, property, time);
                            program.Flush ();
                        } else if (type == Xcb.ClientMessage && Word (_event, 8) == program.Atom ("XdndFinished")) {
                            finished = [Word (_event, 12), Word (_event, 16)];
                        }
                    }

                    Thread.Sleep (10);
                }
            }, TestContext.Current.CancellationToken);
            Until (() => dropped is not null && reading.IsCompleted, system);
            await reading;
            Assert.Equal ("from X", dropped);
            Assert.Equal (1u, finished![1] & 1);
        }

        [Fact]
        public void ADragOutOfX11LetGoOverNothingLeavesTheScreenAsItWas ()
        {
            if (_server is null)
                return;

            var (program, window) = Start ();
            using var disposed = program;
            var system = _host.ConnectWindows ();
            Show (system);
            Put (500, 300);
            var cover = DragOut (program, window, system, new SKPointI (300, 400));
            Until (() => (Message (program, "XdndStatus", system)[1] & 1) == 0, system);

            Press (false);
            program.Tell (cover, program.Atom ("XdndLeave"), window);
            program.Flush ();

            // What was laid over the screen is taken away again.
            Until (() => {
                while (program.Poll (_event))
                    if ((_event[0] & 0x7f) == Xcb.UnmapNotify && Word (_event, 8) == cover)
                        return true;
                return false;
            }, system);
            Assert.False (_host.Invoke (() => _host.Compositor.Clipboard.Dragging));
        }

        [Fact]
        public void MoreThanFitsAtOnceIsPastedIntoAnX11ProgramInPieces ()
        {
            if (_server is null)
                return;

            var (program, window) = Start ();
            using var disposed = program;
            var bytes = Encoding.UTF8.GetBytes (string.Concat (Enumerable.Range (0, 300_000).Select (i => i.ToString ("D9", null) + " ")));
            _host.Do (c => c.Clipboard.Set (new Offering (new object (), [Text], (type, descriptor) => {
                // Written off the compositor's thread, which has it to read.
                var mine = Duplicate (descriptor);
                _ = Task.Run (() => {
                    using var pipe = new FileStream (new Microsoft.Win32.SafeHandles.SafeFileHandle (mine, ownsHandle: true), FileAccess.Write);
                    pipe.Write (bytes);
                });
            }, () => { })));

            var clipboard = program.Atom ("CLIPBOARD");
            var into = program.Atom ("PASTED");
            var got = new MemoryStream ();
            var (inPieces, done, pieces) = (false, false, 0);
            program.Listen (window, Xcb.PropertyChange);
            program.Convert (window, clipboard, program.Atom ("UTF8_STRING"), into);
            program.Flush ();
            Until (() => {
                while (!done && program.Poll (_event)) {
                    var type = _event[0] & 0x7f;
                    if (type == Xcb.SelectionNotify && Word (_event, 20) == into) {
                        // Taking the note away asks for the first piece.
                        program.TakeProperty (window, into, out var kind);
                        inPieces = kind == program.Atom ("INCR");
                    } else if (inPieces && type == Xcb.PropertyNotify && Word (_event, 8) == into && _event[16] == 0) {
                        var piece = program.TakeProperty (window, into, out var kind);
                        if (kind == program.Atom ("UTF8_STRING")) {
                            done = piece.Length == 0;
                            pieces++;
                            got.Write (piece);
                        }
                    }

                    program.Flush ();
                }

                return done;
            });
            Assert.True (pieces > 2);
            Assert.Equal (bytes, got.ToArray ());
        }

        [LibraryImport ("libc", EntryPoint = "dup")]
        private static partial int Duplicate (int descriptor);
    }
}
