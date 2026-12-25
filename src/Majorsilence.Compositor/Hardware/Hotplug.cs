using System.Runtime.InteropServices;

namespace Majorsilence.Compositor.Hardware
{
    /// <summary>Hears from udev when something about the graphics cards changes, such as a monitor plugged in.</summary>
    internal sealed partial class Hotplug : IDisposable
    {
        private const string Library = "libudev.so.1";

        private nint _udev;
        private nint _monitor;

        public Hotplug ()
        {
            _udev = udev_new ();
            _monitor = udev_monitor_new_from_netlink (_udev, "udev");
            if (_monitor == 0 || udev_monitor_filter_add_match_subsystem_devtype (_monitor, "drm", 0) != 0 || udev_monitor_enable_receiving (_monitor) != 0) {
                Dispose ();
                throw new IOException ("udev would not report changes to the graphics cards.");
            }
        }

        /// <summary>Readable when <see cref="Dispatch"/> has something to do.</summary>
        public int Descriptor => udev_monitor_get_fd (_monitor);

        public event Action? Changed;

        public void Dispatch ()
        {
            var changed = false;
            nint device;
            // One rescan answers for however many reports there are.
            while ((device = udev_monitor_receive_device (_monitor)) != 0) {
                _ = udev_device_unref (device);
                changed = true;
            }

            if (changed)
                Changed?.Invoke ();
        }

        public void Dispose ()
        {
            if (_monitor != 0)
                _ = udev_monitor_unref (_monitor);
            if (_udev != 0)
                _ = udev_unref (_udev);
            _monitor = _udev = 0;
        }

        [LibraryImport (Library)]
        private static partial nint udev_new ();

        [LibraryImport (Library)]
        private static partial nint udev_unref (nint udev);

        [LibraryImport (Library, StringMarshalling = StringMarshalling.Utf8)]
        private static partial nint udev_monitor_new_from_netlink (nint udev, string name);

        [LibraryImport (Library, StringMarshalling = StringMarshalling.Utf8)]
        private static partial int udev_monitor_filter_add_match_subsystem_devtype (nint monitor, string subsystem, nint devtype);

        [LibraryImport (Library)]
        private static partial int udev_monitor_enable_receiving (nint monitor);

        [LibraryImport (Library)]
        private static partial int udev_monitor_get_fd (nint monitor);

        [LibraryImport (Library)]
        private static partial nint udev_monitor_receive_device (nint monitor);

        [LibraryImport (Library)]
        private static partial nint udev_monitor_unref (nint monitor);

        [LibraryImport (Library)]
        private static partial nint udev_device_unref (nint device);
    }
}
