using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Majorsilence.Compositor.Hardware
{
    // libinput, which turns what input devices report into pointer and keyboard events.
    internal static unsafe partial class LibInput
    {
        private const string Library = "libinput.so.10";
        private const string Udev = "libudev.so.1";

        public const int TouchDown = 500, TouchUp = 501, TouchMotion = 502, TouchCancel = 503, CapabilityTouch = 2;
        public const int DeviceAdded = 1, DeviceRemoved = 2, KeyboardKey = 300, PointerMotion = 400, PointerMotionAbsolute = 401,
            PointerButton = 402, ScrollWheel = 404, ScrollFinger = 405, ScrollContinuous = 406;
        public const int SwipeBegin = 800, SwipeUpdate = 801, SwipeEnd = 802, PinchBegin = 803, PinchUpdate = 804, PinchEnd = 805,
            HoldBegin = 806, HoldEnd = 807;
        public const int VerticalAxis = 0, HorizontalAxis = 1;
        public const int TapEnabled = 1;

        [StructLayout (LayoutKind.Sequential)]
        public struct Interface
        {
            public delegate* unmanaged<byte*, int, void*, int> Open;
            public delegate* unmanaged<int, void*, void> Close;
        }

        [LibraryImport (Udev)]
        public static partial nint udev_new ();

        [LibraryImport (Udev)]
        public static partial nint udev_unref (nint udev);

        [LibraryImport (Library)]
        public static partial nint libinput_udev_create_context (Interface* callbacks, void* data, nint udev);

        [LibraryImport (Library, StringMarshalling = StringMarshalling.Utf8)]
        public static partial int libinput_udev_assign_seat (nint context, string seat);

        [LibraryImport (Library)]
        public static partial int libinput_get_fd (nint context);

        [LibraryImport (Library)]
        public static partial int libinput_dispatch (nint context);

        [LibraryImport (Library)]
        public static partial nint libinput_get_event (nint context);

        [LibraryImport (Library)]
        public static partial void libinput_suspend (nint context);

        [LibraryImport (Library)]
        public static partial int libinput_resume (nint context);

        [LibraryImport (Library)]
        public static partial nint libinput_unref (nint context);

        [LibraryImport (Library)]
        public static partial void libinput_event_destroy (nint input);

        [LibraryImport (Library)]
        public static partial int libinput_event_get_type (nint input);

        [LibraryImport (Library)]
        public static partial nint libinput_event_get_device (nint input);

        [LibraryImport (Library)]
        public static partial int libinput_device_config_tap_get_finger_count (nint device);

        [LibraryImport (Library)]
        public static partial int libinput_device_config_tap_set_enabled (nint device, int enabled);

        [LibraryImport (Library)]
        public static partial int libinput_device_config_scroll_has_natural_scroll (nint device);

        [LibraryImport (Library)]
        public static partial int libinput_device_config_scroll_set_natural_scroll_enabled (nint device, int enabled);

        [LibraryImport (Library)]
        public static partial int libinput_device_config_accel_is_available (nint device);

        [LibraryImport (Library)]
        public static partial int libinput_device_config_accel_set_speed (nint device, double speed);

        [LibraryImport (Library)]
        public static partial nint libinput_event_get_gesture_event (nint input);

        [LibraryImport (Library)]
        public static partial nint libinput_event_get_touch_event (nint input);

        [LibraryImport (Library)]
        public static partial int libinput_event_touch_get_seat_slot (nint touch);

        [LibraryImport (Library)]
        public static partial double libinput_event_touch_get_x_transformed (nint touch, uint width);

        [LibraryImport (Library)]
        public static partial double libinput_event_touch_get_y_transformed (nint touch, uint height);

        [LibraryImport (Library)]
        public static partial int libinput_device_has_capability (nint device, int capability);

        [LibraryImport (Library)]
        public static partial double libinput_event_pointer_get_dx_unaccelerated (nint input);

        [LibraryImport (Library)]
        public static partial double libinput_event_pointer_get_dy_unaccelerated (nint input);

        [LibraryImport (Library)]
        public static partial int libinput_event_gesture_get_finger_count (nint input);

        [LibraryImport (Library)]
        public static partial int libinput_event_gesture_get_cancelled (nint input);

        [LibraryImport (Library)]
        public static partial double libinput_event_gesture_get_dx (nint input);

        [LibraryImport (Library)]
        public static partial double libinput_event_gesture_get_dy (nint input);

        [LibraryImport (Library)]
        public static partial double libinput_event_gesture_get_scale (nint input);

        [LibraryImport (Library)]
        public static partial double libinput_event_gesture_get_angle_delta (nint input);

        [LibraryImport (Library)]
        public static partial nint libinput_event_get_keyboard_event (nint input);

        [LibraryImport (Library)]
        public static partial uint libinput_event_keyboard_get_key (nint input);

        [LibraryImport (Library)]
        public static partial int libinput_event_keyboard_get_key_state (nint input);

        [LibraryImport (Library)]
        public static partial uint libinput_event_keyboard_get_seat_key_count (nint input);

        [LibraryImport (Library)]
        public static partial nint libinput_event_get_pointer_event (nint input);

        [LibraryImport (Library)]
        public static partial double libinput_event_pointer_get_dx (nint input);

        [LibraryImport (Library)]
        public static partial double libinput_event_pointer_get_dy (nint input);

        [LibraryImport (Library)]
        public static partial double libinput_event_pointer_get_absolute_x_transformed (nint input, uint width);

        [LibraryImport (Library)]
        public static partial double libinput_event_pointer_get_absolute_y_transformed (nint input, uint height);

        [LibraryImport (Library)]
        public static partial uint libinput_event_pointer_get_button (nint input);

        [LibraryImport (Library)]
        public static partial int libinput_event_pointer_get_button_state (nint input);

        [LibraryImport (Library)]
        public static partial uint libinput_event_pointer_get_seat_button_count (nint input);

        [LibraryImport (Library)]
        public static partial int libinput_event_pointer_has_axis (nint input, int axis);

        [LibraryImport (Library)]
        public static partial double libinput_event_pointer_get_scroll_value (nint input, int axis);

        [LibraryImport (Library)]
        public static partial double libinput_event_pointer_get_scroll_value_v120 (nint input, int axis);
    }
}
