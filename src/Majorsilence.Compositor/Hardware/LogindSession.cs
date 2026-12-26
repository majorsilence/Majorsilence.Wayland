using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Tmds.DBus.Protocol;
using DBusMessage = Tmds.DBus.Protocol.Message;

namespace Majorsilence.Compositor.Hardware
{
    /// <summary>
    /// Takes devices from systemd-logind, which needs no special rights of the user who is at the machine.
    /// logind quietens the console, takes the devices away while another one is in front, and puts things
    /// right if the compositor dies.
    /// </summary>
    internal sealed unsafe partial class LogindSession : ISession
    {
        private const string Service = "org.freedesktop.login1";
        private const string ManagerPath = "/org/freedesktop/login1";
        private const string ManagerInterface = "org.freedesktop.login1.Manager";
        private const string SessionInterface = "org.freedesktop.login1.Session";
        private const string SeatInterface = "org.freedesktop.login1.Seat";
        private const uint GraphicsMajor = 226;
        private const int Timeout = 10000;

        private readonly DBusConnection _connection;
        private readonly string _session = string.Empty;
        private readonly Dictionary<int, (uint Major, uint Minor)> _devices = new ();
        private readonly List<IDisposable> _watches = new ();
        // Signals arrive on the bus's thread and are dealt with on the compositor's.
        private readonly ConcurrentQueue<(uint Major, uint Minor, string? Pause)> _signals = new ();
        private readonly ConcurrentQueue<Action> _heard = new ();
        private readonly int _wake;
        private bool _controlling;
        // Open while logind is to wait for us before sleeping.
        private SafeFileHandle? _sleepHold;

        public LogindSession ()
        {
            var address = DBusAddress.System
                ?? throw new IOException ("There is no system message bus to reach logind on.");
            _wake = EventFd (0, Native.CloseOnExec | Native.NonBlocking);
            _connection = new DBusConnection (address);
            try {
                Wait (_connection.ConnectAsync ().AsTask ());
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Dispose ();
                throw new IOException ($"The system message bus could not be reached: {ex.Message}", ex);
            }

            try {
                var id = Environment.GetEnvironmentVariable ("XDG_SESSION_ID");
                _session = Ask (FindSession (id), static (message, _) => message.GetBodyReader ().ReadObjectPathAsString ());

                _watches.Add (Watch ("PauseDevice", static (message, _) => {
                    var reader = message.GetBodyReader ();
                    return (reader.ReadUInt32 (), reader.ReadUInt32 (), (string?) reader.ReadString ());
                }));
                _watches.Add (Watch ("ResumeDevice", static (message, _) => {
                    var reader = message.GetBodyReader ();
                    var device = (reader.ReadUInt32 (), reader.ReadUInt32 (), (string?) null);
                    // The descriptor that comes with it is the one we already hold, or one libinput will ask for again.
                    reader.ReadHandle<SafeFileHandle> ()?.Dispose ();
                    return device;
                }));

                Call (TakeControl ());
                _controlling = true;

                _watches.Add (Hear (ManagerPath, ManagerInterface, "PrepareForSleep", static (message, _) => message.GetBodyReader ().ReadBool (),
                    going => Sleeping?.Invoke (going)));
                // "loginctl lock-session" and the like.
                _watches.Add (Hear (_session, SessionInterface, "Lock", static (_, _) => true, _ => LockAsked?.Invoke ()));
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Dispose ();
                throw new IOException ($"logind would not give us the session ({ex.Message}). Start from a text console you are logged in on.", ex);
            }
        }

        public int Descriptor => _wake;

        public event Action<bool>? ActiveChanged;

        public event Action<bool>? Sleeping;

        public event Action? LockAsked;

        public void SetBrightness (string device, uint value)
        {
            try {
                var writer = _connection.GetMessageWriter ();
                writer.WriteMethodCallHeader (Service, _session, SessionInterface, "SetBrightness", "ssu");
                writer.WriteString ("backlight");
                writer.WriteString (device);
                writer.WriteUInt32 (value);
                var message = writer.CreateMessage ();
                writer.Dispose ();
                Call (message);
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"Could not set the brightness: {ex.Message}");
            }
        }

        public void HoldSleep ()
        {
            if (_sleepHold is not null)
                return;

            try {
                var writer = _connection.GetMessageWriter ();
                writer.WriteMethodCallHeader (Service, ManagerPath, ManagerInterface, "Inhibit", "ssss");
                writer.WriteString ("sleep");
                writer.WriteString ("Majorsilence");
                writer.WriteString ("To lock the screen first");
                writer.WriteString ("delay");
                var message = writer.CreateMessage ();
                writer.Dispose ();
                _sleepHold = Ask (message, static (reply, _) => reply.GetBodyReader ().ReadHandle<SafeFileHandle> ());
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"The machine will not wait for the screen to be locked before sleeping: {ex.Message}");
            }
        }

        public void AllowSleep ()
        {
            _sleepHold?.Dispose ();
            _sleepHold = null;
        }

        public int Open (string path)
        {
            var status = stackalloc byte[256];
            const int current_directory = -100, everything_basic = 0x7ff;
            if (Statx (current_directory, path, 0, everything_basic, status) != 0)
                return -1;

            // stx_rdev_major and stx_rdev_minor.
            var device = (Major: *(uint*) (status + 128), Minor: *(uint*) (status + 132));
            try {
                var handle = Ask (DeviceMethod ("TakeDevice", device.Major, device.Minor), static (message, _) => {
                    var reader = message.GetBodyReader ();
                    return reader.ReadHandle<SafeFileHandle> ();
                });
                if (handle is null || handle.IsInvalid)
                    return -1;

                // The number is ours from here, to close when the device is given back.
                var descriptor = (int) handle.DangerousGetHandle ();
                handle.SetHandleAsInvalid ();
                _devices[descriptor] = device;
                return descriptor;
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"{path}: {ex.Message}");
                return -1;
            }
        }

        public void Close (int descriptor)
        {
            _ = Native.Close (descriptor);
            if (!_devices.Remove (descriptor, out var device))
                return;

            try {
                Call (DeviceMethod ("ReleaseDevice", device.Major, device.Minor));
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"Giving back a device: {ex.Message}");
            }
        }

        public void SwitchTo (uint console)
        {
            try {
                var writer = _connection.GetMessageWriter ();
                writer.WriteMethodCallHeader (Service, "/org/freedesktop/login1/seat/seat0", SeatInterface, "SwitchTo", "u");
                writer.WriteUInt32 (console);
                var message = writer.CreateMessage ();
                writer.Dispose ();
                Call (message);
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"Could not switch to console {console.ToString (CultureInfo.InvariantCulture)}: {ex.Message}");
            }
        }

        /// <summary>Acts on what logind has said since the last time.</summary>
        public void Dispatch ()
        {
            ulong count;
            _ = Native.Read (_wake, (byte*) &count, sizeof (ulong));
            while (_heard.TryDequeue (out var heard))
                heard ();
            while (_signals.TryDequeue (out var signal)) {
                if (signal.Major == GraphicsMajor)
                    ActiveChanged?.Invoke (signal.Pause is null);

                // logind waits for this before it lets the other console have the device.
                if (signal.Pause == "pause") {
                    var writer = _connection.GetMessageWriter ();
                    writer.WriteMethodCallHeader (Service, _session, SessionInterface, "PauseDeviceComplete", "uu");
                    writer.WriteUInt32 (signal.Major);
                    writer.WriteUInt32 (signal.Minor);
                    var message = writer.CreateMessage ();
                    writer.Dispose ();
                    Call (message);
                }
            }
        }

        public void Dispose ()
        {
            foreach (var watch in _watches)
                watch.Dispose ();
            _watches.Clear ();
            AllowSleep ();
            // Given up in so many words, so that the console is back before we are gone. Leaving the bus would
            // do it too, a little later, and does if the process is killed.
            if (_controlling) {
                _controlling = false;
                try {
                    Call (SessionMethod ("ReleaseControl"));
                } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                    Console.Error.WriteLine ($"Giving up the session: {ex.Message}");
                }
            }

            _connection.Dispose ();
            _ = Native.Close (_wake);
        }

        private MessageBuffer FindSession (string? id)
        {
            var writer = _connection.GetMessageWriter ();
            if (string.IsNullOrEmpty (id)) {
                writer.WriteMethodCallHeader (Service, ManagerPath, ManagerInterface, "GetSessionByPID", "u");
                writer.WriteUInt32 ((uint) Environment.ProcessId);
            } else {
                writer.WriteMethodCallHeader (Service, ManagerPath, ManagerInterface, "GetSession", "s");
                writer.WriteString (id);
            }

            var message = writer.CreateMessage ();
            writer.Dispose ();
            return message;
        }

        private MessageBuffer TakeControl ()
        {
            var writer = _connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Service, _session, SessionInterface, "TakeControl", "b");
            // Not by force: if something else controls the session, it keeps it.
            writer.WriteBool (false);
            var message = writer.CreateMessage ();
            writer.Dispose ();
            return message;
        }

        private MessageBuffer SessionMethod (string name)
        {
            var writer = _connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Service, _session, SessionInterface, name);
            var message = writer.CreateMessage ();
            writer.Dispose ();
            return message;
        }

        private MessageBuffer DeviceMethod (string name, uint major, uint minor)
        {
            var writer = _connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Service, _session, SessionInterface, name, "uu");
            writer.WriteUInt32 (major);
            writer.WriteUInt32 (minor);
            var message = writer.CreateMessage ();
            writer.Dispose ();
            return message;
        }

        private IDisposable Watch (string signal, MessageValueReader<(uint, uint, string?)> read)
        {
            var watch = _connection.WatchSignalAsync (
                Service, _session, SessionInterface, signal, read,
                (Notification<(uint, uint, string?)> notification) => {
                    if (!notification.HasValue)
                        return;

                    _signals.Enqueue (notification.Value);
                    ulong one = 1;
                    _ = Write (_wake, &one, sizeof (ulong));
                },
                ObserverFlags.EmitAll, emitOnCapturedContext: false).AsTask ();
            Wait (watch);
            return watch.Result;
        }

        private IDisposable Hear<T> (string path, string @interface, string signal, MessageValueReader<T> read, Action<T> act)
        {
            var watch = _connection.WatchSignalAsync (
                Service, path, @interface, signal, read,
                (Notification<T> notification) => {
                    if (!notification.HasValue)
                        return;

                    var value = notification.Value;
                    _heard.Enqueue (() => act (value));
                    ulong one = 1;
                    _ = Write (_wake, &one, sizeof (ulong));
                },
                ObserverFlags.EmitAll, emitOnCapturedContext: false).AsTask ();
            Wait (watch);
            return watch.Result;
        }

        private void Call (MessageBuffer message) => Wait (_connection.CallMethodAsync (message));

        private T Ask<T> (MessageBuffer message, MessageValueReader<T> read)
        {
            var call = _connection.CallMethodAsync (message, read, null);
            Wait (call);
            return call.Result;
        }

        private static void Wait (Task task)
        {
            if (!((IAsyncResult) task).AsyncWaitHandle.WaitOne (Timeout))
                throw new TimeoutException ("The message bus did not answer.");
            task.GetAwaiter ().GetResult ();
        }

        [LibraryImport ("libc", EntryPoint = "eventfd", SetLastError = true)]
        private static partial int EventFd (uint initial, int flags);

        [LibraryImport ("libc", EntryPoint = "write", SetLastError = true)]
        private static partial nint Write (int descriptor, void* buffer, nint count);

        [LibraryImport ("libc", EntryPoint = "statx", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
        private static partial int Statx (int directory, string path, int flags, uint mask, byte* status);
    }
}
