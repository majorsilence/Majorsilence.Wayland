using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Majorsilence.Wayland.Server;

namespace Majorsilence.Compositor.XWayland
{
    /// <summary>
    /// The X server for programs that speak only X11: a display number is taken at once, and <c>Xwayland</c>
    /// started when the first of them connects. Made and disposed on the compositor's thread.
    /// </summary>
    internal sealed partial class XServer : IDisposable
    {
        private const string Program = "Xwayland", Folder = "/tmp/.X11-unix";

        private readonly Compositor _compositor;
        private readonly string _lock;
        private readonly string _path;
        private readonly Socket _listener;
        private WaylandDescriptorSource? _waiting;
        private WaylandDescriptorSource? _ready;
        private Process? _process;
        private int _wm = -1, _display = -1;
        private bool _disposed;

        private XServer (Compositor compositor, int number, string @lock, Socket listener)
        {
            _compositor = compositor;
            Number = number;
            _lock = @lock;
            _path = System.IO.Path.Combine (Folder, "X" + number.ToString (CultureInfo.InvariantCulture));
            _listener = listener;
            Watch ();
        }

        public int Number { get; }

        /// <summary>What programs are to have as DISPLAY.</summary>
        public string Display => ":" + Number.ToString (CultureInfo.InvariantCulture);

        /// <summary>The windows, once a program has connected and the server is up.</summary>
        public XWindowManager? Windows { get; private set; }

        /// <summary>Null where Xwayland is not installed, or no display number can be had.</summary>
        public static XServer? TryStart (Compositor compositor)
        {
            if (!(Environment.GetEnvironmentVariable ("PATH") ?? string.Empty).Split (':').Any (p => p.Length > 0 && File.Exists (System.IO.Path.Combine (p, Program))))
                return null;

            try {
                Directory.CreateDirectory (Folder);
                for (var number = 0; number < 32; number++) {
                    var name = number.ToString (CultureInfo.InvariantCulture);
                    var (path, @lock) = (System.IO.Path.Combine (Folder, "X" + name), $"/tmp/.X{name}-lock");
                    if (Stale (@lock)) {
                        File.Delete (path);
                        File.Delete (@lock);
                    }

                    // Another server's: its leavings are not ours to clear away.
                    if (File.Exists (path) || File.Exists (@lock))
                        continue;

                    using (var file = new FileStream (@lock, FileMode.CreateNew, FileAccess.Write))
                        file.Write (System.Text.Encoding.ASCII.GetBytes (string.Create (CultureInfo.InvariantCulture, $"{Environment.ProcessId,10}\n")));
                    var listener = new Socket (AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                    listener.Bind (new UnixDomainSocketEndPoint (path));
                    // Only for whoever's session this is.
                    // 0600
                    _ = ChangeMode (path, 0x180);
                    listener.Listen (32);
                    return new XServer (compositor, number, @lock, listener);
                }
            } catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException) {
                Console.Error.WriteLine ($"No X11 support: {ex.Message}");
            }

            return null;
        }

        // Left by one of us that died without tidying: ours to delete, and its process no more.
        private static bool Stale (string @lock)
        {
            try {
                return File.Exists (@lock) && int.TryParse (File.ReadAllText (@lock).Trim (), CultureInfo.InvariantCulture, out var id)
                    && !Directory.Exists ("/proc/" + id.ToString (CultureInfo.InvariantCulture))
                    // Writable only by its owner, so this is us.
                    && Access (@lock, 2) == 0;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                return false;
            }
        }

        // Left unaccepted: it is Xwayland that will answer.
        private void Watch ()
            => _waiting = _compositor.Server.WatchDescriptor ((int) _listener.Handle, WaylandDescriptorEvents.Readable, _ => Start ());

        private unsafe void Start ()
        {
            _waiting?.Dispose ();
            _waiting = null;

            // Each pair: our end, closed in whatever we start, and the one Xwayland inherits.
            int* wayland = stackalloc int[2], wm = stackalloc int[2], display = stackalloc int[2];
            if (SocketPair (1, 1, 0, wayland) != 0 || SocketPair (1, 1, 0, wm) != 0 || SocketPair (1, 1, 0, display) != 0) {
                Console.Error.WriteLine ("Could not start Xwayland: no sockets.");
                return;
            }

            CloseOnExec (wayland[0], true);
            CloseOnExec (wm[0], true);
            CloseOnExec (display[0], true);
            var listening = (int) _listener.Handle;
            CloseOnExec (listening, false);

            var start = new ProcessStartInfo (Program) {
                ArgumentList = {
                    Display, "-rootless", "-listenfd", Text (listening), "-wm", Text (wm[1]), "-displayfd", Text (display[1])
                }
            };
            start.Environment["WAYLAND_SOCKET"] = Text (wayland[1]);
            try {
                _compositor.XWaylandClient = _compositor.Server.CreateClient (wayland[0]);
                _process = Process.Start (start);
            } catch (Exception ex) when (ex is Win32Exception or IOException) {
                Console.Error.WriteLine ($"Could not start Xwayland: {ex.Message}");
            }

            CloseOnExec (listening, true);
            _ = Close (wayland[1]);
            _ = Close (wm[1]);
            _ = Close (display[1]);
            (_wm, _display) = (wm[0], display[0]);
            if (_process is null) {
                Stopped ();
                return;
            }

            // Written when it is ready for us; connecting before then would wait on it while it waits on us.
            _ready = _compositor.Server.WatchDescriptor (_display, WaylandDescriptorEvents.Readable, events => Ready ());

            static string Text (int number) => number.ToString (CultureInfo.InvariantCulture);
        }

        private unsafe void Ready ()
        {
            var buffer = stackalloc byte[64];
            var read = Read (_display, buffer, 64);
            // The number and the end of its line are written apart, and it gives up if nobody is there for the second.
            if (read > 0 && !new ReadOnlySpan<byte> (buffer, (int) read).Contains ((byte) '\n'))
                return;

            _ready?.Dispose ();
            _ready = null;
            _ = Close (_display);
            _display = -1;
            if (read <= 0) {
                Console.Error.WriteLine ("Xwayland stopped before it was ready.");
                Stopped ();
                return;
            }

            try {
                var wm = _wm;
                _wm = -1;
                var windows = new XWindowManager (_compositor, new Xcb (wm), Stopped);
                // It may have gone while it was being asked.
                if (_process is null) {
                    windows.Dispose ();
                    return;
                }

                Windows = windows;
                _stops = 0;
            } catch (IOException ex) {
                Console.Error.WriteLine ($"X11 windows cannot be shown: {ex.Message}");
                Stopped ();
            }
        }

        // Gone, by its own doing or ours. The next program to connect starts another.
        private void Stopped ()
        {
            Windows?.Dispose ();
            Windows = null;
            if (_wm >= 0)
                _ = Close (_wm);
            if (_display >= 0)
                _ = Close (_display);
            (_wm, _display) = (-1, -1);
            var process = _process;
            _process = null;
            if (process is not null) {
                try {
                    if (!process.HasExited)
                        process.Kill ();
                } catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) {
                }

                process.Dispose ();
            }

            // One that never got going would only be started again for the same waiting connection.
            if (_disposed)
                return;

            if (process is not null && ++_stops < 5) {
                Watch ();
                return;
            }

            // Or programs would connect and wait for ever for an answer. Refused, they say so or use Wayland.
            Console.Error.WriteLine ("Xwayland does not start, so X11 programs cannot be shown.");
            _listener.Dispose ();
        }

        // In a row, without one that started.
        private int _stops;

        public void Dispose ()
        {
            if (_disposed)
                return;

            _disposed = true;
            _waiting?.Dispose ();
            _ready?.Dispose ();
            Stopped ();
            _listener.Dispose ();
            try {
                File.Delete (_path);
                File.Delete (_lock);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            }
        }

        private static void CloseOnExec (int fd, bool close) => _ = Control (fd, 2, close ? 1 : 0);

        [LibraryImport ("libc", EntryPoint = "access", StringMarshalling = StringMarshalling.Utf8)]
        private static partial int Access (string path, int mode);

        [LibraryImport ("libc", EntryPoint = "chmod", StringMarshalling = StringMarshalling.Utf8)]
        private static partial int ChangeMode (string path, uint mode);

        [LibraryImport ("libc", EntryPoint = "socketpair")]
        private static unsafe partial int SocketPair (int domain, int type, int protocol, int* descriptors);

        [LibraryImport ("libc", EntryPoint = "fcntl")]
        private static partial int Control (int fd, int command, int argument);

        [LibraryImport ("libc", EntryPoint = "read")]
        private static unsafe partial nint Read (int fd, byte* into, nint count);

        [LibraryImport ("libc", EntryPoint = "close")]
        private static partial int Close (int fd);
    }
}
