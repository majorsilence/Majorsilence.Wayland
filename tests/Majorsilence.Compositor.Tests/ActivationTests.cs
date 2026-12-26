using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    public sealed class ActivationTests : IDisposable
    {
        private const uint KeyA = 30;

        private readonly CompositorHost _host = new ();
        private readonly WindowSystem _system;
        private readonly Toplevel _first;
        private readonly Toplevel _second;
        private readonly XdgActivationV1 _activation;
        private readonly WlSeat _seat;
        private readonly WlKeyboard _keyboard;
        private uint _serial;

        public ActivationTests ()
        {
            _system = _host.ConnectWindows ();
            var registry = _system.Connection.Display.GetRegistry ();
            var names = new Dictionary<string, uint> ();
            registry.Global += (name, iface, _) => names[iface] = name;
            _system.Connection.Roundtrip ();
            _activation = registry.Bind<XdgActivationV1> (names["xdg_activation_v1"], 1);
            _seat = registry.Bind<WlSeat> (names["wl_seat"], 1);
            _keyboard = _seat.GetKeyboard ();
            _keyboard.Key += (serial, _, _, _) => _serial = serial;

            _first = Window (SKColors.Red);
            _second = Window (SKColors.Blue);
        }

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private Toplevel Window (SKColor color)
        {
            var window = _system.CreateToplevel ();
            window.Decorations = DecorationMode.None;
            window.Size = new Size (100, 80);
            window.Render += static frame => { };
            window.Show ();
            Until (() => window.HasFocus);
            return window;
        }

        private void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                _system.Loop.RunOnce (10);
            }
        }

        private string Token (uint? serial)
        {
            string? token = null;
            var request = _activation.GetActivationToken ();
            request.Done += value => token = value;
            if (serial is { } pressed)
                request.SetSerial (pressed, _seat);
            request.Commit ();
            Until (() => token is not null);
            return token!;
        }

        [Fact]
        public void AWindowComesForwardWhenTheRequestFollowsAKeyPress ()
        {
            _host.Do (compositor => {
                compositor.Seat.Key (KeyA, true);
                compositor.Seat.Key (KeyA, false);
            });
            Until (() => _serial != 0);
            var token = Token (_serial);

            // From another workspace, so that coming forward means going back too.
            _host.Do (compositor => compositor.SwitchWorkspace (1));
            _activation.Activate (token, _first.Surface!);

            Until (() => _first.HasFocus);
        }

        [Fact]
        public unsafe void AWindowsIconIsShownOnItsTitleBar ()
        {
            var registry = _system.Connection.Display.GetRegistry ();
            var names = new Dictionary<string, uint> ();
            registry.Global += (name, iface, _) => names[iface] = name;
            _system.Connection.Roundtrip ();
            var shm = registry.Bind<WlShm> (names["wl_shm"], 1);
            var icons = registry.Bind<XdgToplevelIconManagerV1> (names["xdg_toplevel_icon_manager_v1"], 1);
            using var memory = new SharedMemory (32 * 32 * 4);
            new Span<uint> ((void*) memory.Address, 32 * 32).Fill ((uint) SKColors.Lime);
            var buffer = shm.CreatePool (memory.Descriptor, memory.Size).CreateBuffer (0, 32, 32, 32 * 4, WlShmFormat.Argb8888);

            var window = _system.CreateToplevel ();
            window.Size = new Size (100, 80);
            window.Render += static frame => { };
            window.Show ();
            Until (() => window.HasFocus);
            var icon = icons.CreateIcon ();
            icon.AddBuffer (buffer, 1);
            icons.SetIcon (window.XdgToplevel!, icon);

            Until (() => _host.Invoke (() => {
                var picture = _host.Compositor.Picture;
                for (var y = 0; y < picture.Height; y++)
                    for (var x = 0; x < picture.Width; x++)
                        if (picture.GetPixel (x, y) == SKColors.Lime)
                            return true;
                return false;
            }));
        }

        [Fact]
        public void AnUninvitedRequestOnlyMarksTheWindow ()
        {
            _activation.Activate (Token (null), _first.Surface!);
            _system.Connection.Roundtrip ();

            Assert.True (_host.Invoke (() => _host.Compositor.Toplevels[0].Urgent));
            Assert.True (_second.HasFocus);

            // Looking at it is the end of it.
            _host.Do (compositor => compositor.Activate (compositor.Toplevels[0]));
            Assert.False (_host.Invoke (() => _host.Compositor.Toplevels[^1].Urgent));
        }
    }
}
