using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Text;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    public sealed class DragAndDropTests : IDisposable
    {
        private const uint Button = 0x110, Escape = 1;

        private readonly CompositorHost _host = new ();
        private readonly WindowSystem _system;
        private readonly ConcurrentQueue<string> _source = new ();
        private Thread? _program;
        private volatile bool _stopping;
        private readonly List<string> _dropped = new ();
        private int _left;

        public DragAndDropTests () => _system = _host.ConnectWindows ();

        public void Dispose ()
        {
            _stopping = true;
            _program?.Join (3000);
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private void Until (Func<bool> condition) => Until (_system, condition);

        private static void Until (WindowSystem system, Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                system.Loop.RunOnce (10);
            }
        }

        private static unsafe Toplevel Show (WindowSystem system)
        {
            var window = system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (100, 80);
            window.Render += frame => {
                for (var y = 0; y < frame.Height; y++)
                    new Span<uint> ((void*) (frame.Pixels + y * frame.Stride), frame.Width).Fill ((uint) SKColors.Red);
            };
            window.Show ();
            Until (system, () => window.HasFocus);
            return window;
        }

        // Text dragged from the first window, at (5, 5), to the second, which lies from (32, 32) and on top.
        // The first belongs to another program: it has a thread of its own, to hand the data over while this
        // one waits for it.
        private Toplevel StartDragging (bool accepted = true)
        {
            var shown = new ManualResetEventSlim ();
            _program = new Thread (() => Drag (shown)) { IsBackground = true };
            _program.Start ();
            Assert.True (shown.Wait (5000), "The source did not appear.");

            var target = Show (_system);
            target.DragOver += drag => drag.Accept = accepted ? DragActions.Copy : DragActions.None;
            target.DragLeave += () => _left++;
            target.Dropped += drag => _dropped.Add (drag.ReadText () ?? "nothing");

            _host.Do (compositor => {
                compositor.Seat.PointerMoved (5, 5);
                compositor.Seat.PointerButton (Button, true);
            });
            Until (() => _host.Invoke (() => _host.Compositor.Clipboard.Dragging));
            return target;
        }

        // The program dragged from: it starts a drag as soon as it is pressed on.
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
                pipe.Write (Encoding.UTF8.GetBytes ("carried"));
                _source.Enqueue ("sent");
            };
            data.Cancelled += () => _source.Enqueue ("cancelled");
            data.DndDropPerformed += () => _source.Enqueue ("dropped");
            data.DndFinished += () => _source.Enqueue ("finished");
            data.Offer ("text/plain;charset=utf-8");
            data.SetActions (WlDataDeviceManagerDndAction.Copy);
            seat.DataDevice!.Proxy.StartDrag (data, source.Surface!, null, seat.LastPressSerial);
            while (!_stopping)
                system.Loop.RunOnce (10);
        }

        private void MoveTo (double x, double y) => _host.Do (compositor => compositor.Seat.PointerMoved (x, y));

        private void LetGo () => _host.Do (compositor => compositor.Seat.PointerButton (Button, false));

        [Fact]
        public void WhatIsDraggedFromOneWindowCanBeDroppedOnAnother ()
        {
            StartDragging ();
            MoveTo (110, 90);
            Until (() => _host.Invoke (() => _host.Compositor.Clipboard.DragShape == "copy"));

            LetGo ();
            Until (() => _source.Contains ("finished"));

            Assert.Equal (["carried"], _dropped);
            Assert.Equal (["dropped", "sent", "finished"], _source);
            Assert.False (_host.Invoke (() => _host.Compositor.Clipboard.Dragging));
        }

        [Theory]
        [InlineData (false, 110, 90)]
        [InlineData (true, 300, 250)]
        public void LettingGoWhereItIsNotWantedCancelsTheDrag (bool accepted, int x, int y)
        {
            StartDragging (accepted);
            MoveTo (x, y);
            Until (() => _host.Invoke (() => _host.Compositor.Clipboard.DragShape == "no-drop"));

            LetGo ();
            Until (() => _source.Contains ("cancelled"));

            Assert.Empty (_dropped);
        }

        [Fact]
        public void EscapeGivesTheDragUp ()
        {
            StartDragging ();
            MoveTo (110, 90);
            Until (() => _host.Invoke (() => _host.Compositor.Clipboard.DragShape == "copy"));

            _host.Do (compositor => {
                compositor.Seat.Key (Escape, true);
                compositor.Seat.Key (Escape, false);
            });
            Until (() => _source.Contains ("cancelled") && _left > 0);
            LetGo ();

            Assert.Empty (_dropped);
        }
    }
}
