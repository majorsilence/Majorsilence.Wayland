using System.Diagnostics;
using System.Drawing;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing;
using Majorsilence.Wayland.Windowing.Input;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    using Toplevel = Majorsilence.Wayland.Windowing.Toplevel;

    public sealed class InputMethodTests : IDisposable
    {
        private const uint KeyA = 30;

        private readonly CompositorHost _host = new ();
        private readonly WaylandConnection _method;
        private readonly ZwpInputMethodV2 _input;
        private readonly ZwpInputMethodKeyboardGrabV2 _grab;
        private readonly ZwpVirtualKeyboardV1 _virtual;
        private readonly WindowSystem _system;
        private readonly Toplevel _window;
        private readonly List<string> _typed = new ();
        private readonly List<uint> _grabbed = new ();
        private int _done;
        private bool _active;

        public InputMethodTests ()
        {
            _host.Do (compositor => compositor.InputMethod.Allow ());

            // The input method, with the keyboard grabbed and a virtual one to pass keys on with.
            _method = _host.Connect ();
            var registry = _method.Display.GetRegistry ();
            var names = new Dictionary<string, uint> ();
            registry.Global += (name, iface, _) => names[iface] = name;
            _method.Roundtrip ();
            var seat = registry.Bind<WlSeat> (names["wl_seat"], 1);
            _input = registry.Bind<ZwpInputMethodManagerV2> (names["zwp_input_method_manager_v2"], 1).GetInputMethod (seat);
            _input.Activate += () => _active = true;
            _input.Deactivate += () => _active = false;
            _input.Done += () => _done++;
            _grab = _input.GrabKeyboard ();
            _virtual = registry.Bind<ZwpVirtualKeyboardManagerV1> (names["zwp_virtual_keyboard_manager_v1"], 1).CreateVirtualKeyboard (seat);
            _grab.Keymap += (format, fd, size) => _virtual.Keymap ((uint) format, fd, size);
            _grab.Key += (_, _, key, state) => {
                if (state == WlKeyboardKeyState.Pressed)
                    _grabbed.Add (key);
            };
            _method.Roundtrip ();

            // An application with somewhere to type.
            _system = _host.ConnectWindows ();
            _window = _system.CreateToplevel ();
            _window.Size = new Size (100, 80);
            _window.Render += static frame => { };
            _window.TextCommitted += text => _typed.Add ("text " + text);
            _window.PreeditChanged += preedit => {
                if (preedit.Text.Length > 0)
                    _typed.Add ("composing " + preedit.Text);
            };
            _window.KeyDown += key => _typed.Add ("key " + key.KeyCode);
            _window.Show ();
            Until (() => _window.HasFocus);
        }

        public void Dispose ()
        {
            var failures = _host.Failures.ToArray ();
            _host.Dispose ();
            Assert.Empty (failures);
        }

        private void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (5), "Timed out.");
                _system.Loop.RunOnce (10);
                _method.Roundtrip ();
            }
        }

        private void Press (uint key) => _host.Do (compositor => {
            compositor.Seat.Key (key, true);
            compositor.Seat.Key (key, false);
        });

        [Fact]
        public void WhatIsComposedArrivesInTheTextField ()
        {
            _window.StartTextInput (TextPurpose.Normal, new Rectangle (10, 10, 1, 16));
            Until (() => _active);

            Press (KeyA);
            Until (() => _grabbed.Contains (KeyA));
            _input.SetPreeditString ("ni", 2, 2);
            _input.Commit ((uint) _done);
            Until (() => _typed.Contains ("composing ni"));
            _input.CommitString ("\u4f60");
            _input.Commit ((uint) _done);
            Until (() => _typed.Contains ("text \u4f60"));

            // The application never saw the key itself.
            Assert.DoesNotContain ("key " + KeyA, _typed);
        }

        [Fact]
        public void AKeyTheInputMethodDoesNotWantIsTypedAsItWas ()
        {
            _window.StartTextInput (TextPurpose.Normal, default);
            Until (() => _active);

            _virtual.Key (0, KeyA, 1);
            _virtual.Key (0, KeyA, 0);

            Until (() => _typed.Contains ("key " + KeyA));
        }

        [Fact]
        public void WithNoTextFieldKeysGoStraightToTheApplication ()
        {
            Press (KeyA);

            Until (() => _typed.Contains ("key " + KeyA));
            Assert.Empty (_grabbed);
        }

        [Fact]
        public void AnInputMethodHearsNothingWhileTheScreenIsLocked ()
        {
            _window.StartTextInput (TextPurpose.Normal, default);
            Until (() => _active);
            var locker = _host.Connect ();
            var registry = locker.Display.GetRegistry ();
            var names = new Dictionary<string, uint> ();
            registry.Global += (name, iface, _) => names[iface] = name;
            locker.Roundtrip ();
            registry.Bind<ExtSessionLockManagerV1> (names["ext_session_lock_manager_v1"], 1).Lock ();
            locker.Roundtrip ();
            Until (() => !_active);

            Press (KeyA);
            _method.Roundtrip ();

            Assert.Empty (_grabbed);
        }

        [Fact]
        public void WithoutLeaveThereIsNoInputMethod ()
        {
            using var plain = new CompositorHost ();
            var connection = plain.Connect ();
            var registry = connection.Display.GetRegistry ();
            var names = new List<string> ();
            registry.Global += (_, iface, _) => names.Add (iface);
            connection.Roundtrip ();

            Assert.DoesNotContain ("zwp_input_method_manager_v2", names);
            Assert.DoesNotContain ("zwp_virtual_keyboard_manager_v1", names);
            Assert.Contains ("zwp_text_input_manager_v3", names);
        }
    }
}
