using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Majorsilence.Compositor.Hardware
{
    /// <summary>Every keyboard, mouse and touchpad of the seat, those plugged in later included.</summary>
    internal sealed unsafe class InputDevices : IDisposable
    {
        private readonly Seat _seat;
        private readonly Keyboard _keyboard;
        private InputSettings _settings;
        private readonly Compositor _compositor;
        private GCHandle _session;
        private readonly LibInput.Interface* _callbacks;
        private nint _udev;
        private nint _context;
        private double _x, _y;
        private int _touchScreens;

        /// <param name="session">Opens the devices.</param>
        /// <param name="seat">Hears of the pointer.</param>
        /// <param name="keyboard">Hears of the keys.</param>
        /// <param name="compositor">Whose screens the pointer stays on.</param>
        /// <param name="settings">How touchpads and pointers are to behave.</param>
        public InputDevices (ISession session, Seat seat, Keyboard keyboard, Compositor compositor, InputSettings? settings = null)
        {
            _settings = settings ?? new InputSettings ();
            _seat = seat;
            _keyboard = keyboard;
            _compositor = compositor;
            var main = compositor.PrimaryOutput.Bounds;
            (_x, _y) = (main.MidX, main.MidY);
            _session = GCHandle.Alloc (session);
            _callbacks = (LibInput.Interface*) NativeMemory.Alloc ((nuint) sizeof (LibInput.Interface));
            _callbacks->Open = &OpenRestricted;
            _callbacks->Close = &CloseRestricted;

            _udev = LibInput.udev_new ();
            _context = LibInput.libinput_udev_create_context (_callbacks, (void*) GCHandle.ToIntPtr (_session), _udev);
            if (_context == 0 || LibInput.libinput_udev_assign_seat (_context, "seat0") != 0) {
                Dispose ();
                throw new IOException ("libinput could not take the input devices of seat0.");
            }
        }

        /// <summary>Readable when <see cref="Dispatch"/> has something to do.</summary>
        public int Descriptor => LibInput.libinput_get_fd (_context);

        /// <summary>Passes on everything that has happened. Call it once at the start too.</summary>
        public void Dispatch ()
        {
            _ = LibInput.libinput_dispatch (_context);
            nint input;
            while ((input = LibInput.libinput_get_event (_context)) != 0) {
                try {
                    Handle (input);
                } finally {
                    LibInput.libinput_event_destroy (input);
                }
            }
        }

        /// <summary>
        /// Has the devices behave as <paramref name="settings"/> say. They are let go and taken up again, which
        /// with <paramref name="active"/> false waits until they next are.
        /// </summary>
        public void Configure (InputSettings settings, bool active)
        {
            _settings = settings;
            if (!active)
                return;

            Suspend ();
            Resume ();
        }

        /// <summary>The screens have changed: the pointer is kept on them.</summary>
        public void ScreensChanged () => MoveTo (_x, _y);

        /// <summary>Lets go of every device. Keys and buttons that were held are released.</summary>
        public void Suspend ()
        {
            LibInput.libinput_suspend (_context);
            Dispatch ();
        }

        /// <summary>Takes them up again.</summary>
        public void Resume ()
        {
            if (LibInput.libinput_resume (_context) != 0)
                Console.Error.WriteLine ("The input devices could not all be opened again.");
            Dispatch ();
        }

        public void Dispose ()
        {
            if (_context != 0)
                _ = LibInput.libinput_unref (_context);
            if (_udev != 0)
                _ = LibInput.udev_unref (_udev);
            _context = _udev = 0;
            if (_session.IsAllocated) {
                _session.Free ();
                NativeMemory.Free (_callbacks);
            }
        }

        private void Handle (nint input)
        {
            var type = LibInput.libinput_event_get_type (input);
            switch (type) {
                case LibInput.DeviceAdded: {
                    var device = LibInput.libinput_event_get_device (input);
                    Configure (device);
                    if (LibInput.libinput_device_has_capability (device, LibInput.CapabilityTouch) != 0)
                        _seat.HasTouch = ++_touchScreens > 0;
                    break;
                }
                case LibInput.DeviceRemoved:
                    if (LibInput.libinput_device_has_capability (LibInput.libinput_event_get_device (input), LibInput.CapabilityTouch) != 0)
                        _seat.HasTouch = --_touchScreens > 0;
                    break;
                // One is taken to be the main screen's.
                case LibInput.TouchDown:
                case LibInput.TouchMotion: {
                    var touch = LibInput.libinput_event_get_touch_event (input);
                    var slot = LibInput.libinput_event_touch_get_seat_slot (touch);
                    var screen = _compositor.PrimaryOutput.Bounds;
                    var x = screen.Left + LibInput.libinput_event_touch_get_x_transformed (touch, (uint) screen.Width);
                    var y = screen.Top + LibInput.libinput_event_touch_get_y_transformed (touch, (uint) screen.Height);
                    if (type == LibInput.TouchDown)
                        _seat.TouchDown (slot, x, y);
                    else
                        _seat.TouchMotion (slot, x, y);
                    break;
                }
                case LibInput.TouchUp:
                    _seat.TouchUp (LibInput.libinput_event_touch_get_seat_slot (LibInput.libinput_event_get_touch_event (input)));
                    break;
                case LibInput.TouchCancel:
                    _seat.TouchCancel ();
                    break;
                case LibInput.KeyboardKey: {
                    var key = LibInput.libinput_event_get_keyboard_event (input);
                    var pressed = LibInput.libinput_event_keyboard_get_key_state (key) == 1;
                    // With two keyboards, a key is down until the last of them lets go.
                    var count = LibInput.libinput_event_keyboard_get_seat_key_count (key);
                    if (count == (pressed ? 1u : 0u))
                        _keyboard.Key (LibInput.libinput_event_keyboard_get_key (key), pressed);
                    break;
                }
                case LibInput.PointerMotion: {
                    var motion = LibInput.libinput_event_get_pointer_event (input);
                    var (dx, dy) = (LibInput.libinput_event_pointer_get_dx (motion), LibInput.libinput_event_pointer_get_dy (motion));
                    _seat.PointerRelative (dx, dy, LibInput.libinput_event_pointer_get_dx_unaccelerated (motion),
                        LibInput.libinput_event_pointer_get_dy_unaccelerated (motion));
                    MoveTo (_x + dx, _y + dy);
                    break;
                }
                case LibInput.PointerMotionAbsolute: {
                    var motion = LibInput.libinput_event_get_pointer_event (input);
                    var screen = _compositor.PrimaryOutput.Bounds;
                    MoveTo (screen.Left + LibInput.libinput_event_pointer_get_absolute_x_transformed (motion, (uint) screen.Width),
                        screen.Top + LibInput.libinput_event_pointer_get_absolute_y_transformed (motion, (uint) screen.Height));
                    break;
                }
                case LibInput.PointerButton: {
                    var button = LibInput.libinput_event_get_pointer_event (input);
                    var pressed = LibInput.libinput_event_pointer_get_button_state (button) == 1;
                    if (LibInput.libinput_event_pointer_get_seat_button_count (button) == (pressed ? 1u : 0u))
                        _seat.PointerButton (LibInput.libinput_event_pointer_get_button (button), pressed);
                    break;
                }
                case LibInput.ScrollWheel:
                case LibInput.ScrollFinger:
                case LibInput.ScrollContinuous: {
                    var scroll = LibInput.libinput_event_get_pointer_event (input);
                    _seat.PointerScroll (Notches (scroll, type, LibInput.HorizontalAxis), Notches (scroll, type, LibInput.VerticalAxis));
                    break;
                }
                case LibInput.SwipeBegin:
                case LibInput.PinchBegin:
                case LibInput.HoldBegin: {
                    var gesture = LibInput.libinput_event_get_gesture_event (input);
                    var kind = type == LibInput.SwipeBegin ? Seat.Gesture.Swipe : type == LibInput.PinchBegin ? Seat.Gesture.Pinch : Seat.Gesture.Hold;
                    _seat.GestureBegin (kind, LibInput.libinput_event_gesture_get_finger_count (gesture));
                    break;
                }
                case LibInput.SwipeUpdate:
                case LibInput.PinchUpdate: {
                    var gesture = LibInput.libinput_event_get_gesture_event (input);
                    var pinch = type == LibInput.PinchUpdate;
                    _seat.GestureUpdate (LibInput.libinput_event_gesture_get_dx (gesture), LibInput.libinput_event_gesture_get_dy (gesture),
                        pinch ? LibInput.libinput_event_gesture_get_scale (gesture) : 1,
                        pinch ? LibInput.libinput_event_gesture_get_angle_delta (gesture) : 0);
                    break;
                }
                case LibInput.SwipeEnd:
                case LibInput.PinchEnd:
                case LibInput.HoldEnd:
                    _seat.GestureEnd (LibInput.libinput_event_gesture_get_cancelled (LibInput.libinput_event_get_gesture_event (input)) != 0);
                    break;
            }
        }

        private void Configure (nint device)
        {
            // Only a touchpad can be tapped.
            if (LibInput.libinput_device_config_tap_get_finger_count (device) > 0) {
                _ = LibInput.libinput_device_config_tap_set_enabled (device, _settings.Tap ? LibInput.TapEnabled : 0);
                // A mouse's wheel keeps to the usual way round.
                if (LibInput.libinput_device_config_scroll_has_natural_scroll (device) != 0)
                    _ = LibInput.libinput_device_config_scroll_set_natural_scroll_enabled (device, _settings.NaturalScroll ? 1 : 0);
            }

            if (_settings.Speed is { } speed && LibInput.libinput_device_config_accel_is_available (device) != 0)
                _ = LibInput.libinput_device_config_accel_set_speed (device, speed);
        }

        private static double Notches (nint scroll, int type, int axis)
        {
            if (LibInput.libinput_event_pointer_has_axis (scroll, axis) == 0)
                return 0;

            // A wheel counts 120 to the notch; fingers move distances, of which 15 pass for one.
            return type == LibInput.ScrollWheel
                ? LibInput.libinput_event_pointer_get_scroll_value_v120 (scroll, axis) / 120
                : LibInput.libinput_event_pointer_get_scroll_value (scroll, axis) / 15;
        }

        private void MoveTo (double x, double y)
        {
            (_x, _y) = _compositor.Confine (x, y);
            _seat.PointerMoved (_x, _y);
            // Held or walled in, it may not have gone there.
            (_x, _y) = _seat.Position;
        }

        [UnmanagedCallersOnly]
        private static int OpenRestricted (byte* path, int flags, void* data)
        {
            var session = (ISession) GCHandle.FromIntPtr ((nint) data).Target!;
            try {
                var descriptor = session.Open (Marshal.PtrToStringUTF8 ((nint) path)!);
                // libinput wants a negative errno.
                return descriptor >= 0 ? descriptor : -13;
            } catch (Exception ex) {
                Console.Error.WriteLine (ex.Message);
                return -13;
            }
        }

        [UnmanagedCallersOnly]
        private static void CloseRestricted (int descriptor, void* data)
            => ((ISession) GCHandle.FromIntPtr ((nint) data).Target!).Close (descriptor);
    }
}
