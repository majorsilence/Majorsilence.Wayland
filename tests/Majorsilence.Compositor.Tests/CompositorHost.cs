using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Majorsilence.Wayland;
using Majorsilence.Wayland.Windowing;
using SkiaSharp;

namespace Majorsilence.Compositor.Tests
{
    // The compositor on a thread of its own, listening on a real socket, and clients on the test's thread.
    internal sealed class CompositorHost : IDisposable
    {
        private readonly Thread _thread;
        private readonly ConcurrentQueue<Action> _work = new ();
        private readonly TaskCompletionSource<Compositor> _ready = new ();
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory ("wl-comp");
        private readonly List<IDisposable> _clients = new ();
        private volatile bool _stopping;

        /// <param name="desktop">If given, the compositor runs nested in a window over this connection.</param>
        public CompositorHost (int width = 400, int height = 300, double scale = 1, WaylandConnection? desktop = null, Func<IGpu?>? gpu = null, bool composeOnGpu = false)
        {
            _thread = new Thread (() => Run (width, height, scale, desktop, gpu, composeOnGpu)) { IsBackground = true, Name = "compositor" };
            _thread.Start ();
            Compositor = _ready.Task.GetAwaiter ().GetResult ();
        }

        public Compositor Compositor { get; }

        public ConcurrentQueue<Exception> Failures { get; } = new ();

        private string Socket => Path.Combine (_directory.FullName, "wayland-test");

        public T Invoke<T> (Func<T> function)
        {
            var done = new TaskCompletionSource<T> ();
            _work.Enqueue (() => {
                try {
                    done.SetResult (function ());
                } catch (Exception ex) {
                    done.SetException (ex);
                }
            });
            if (!done.Task.Wait (5000))
                throw new TimeoutException ("The compositor thread did not run the work.");
            return done.Task.GetAwaiter ().GetResult ();
        }

        public void Do (Action<Compositor> action) => Invoke (() => {
            action (Compositor);
            return 0;
        });

        public WaylandConnection Connect ()
        {
            var connection = Open ();
            _clients.Add (connection);
            return connection;
        }

        public WindowSystem ConnectWindows ()
        {
            var system = WindowSystem.Connect (Open ());
            _clients.Add (system);
            return system;
        }

        // libwayland takes a connected descriptor, so that no test has to change the environment.
        private WaylandConnection Open ()
        {
            using var socket = new Socket (AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            socket.Connect (new UnixDomainSocketEndPoint (Path.Combine (_directory.FullName, "wayland-test")));
            // A duplicate for libwayland to own: the socket still closes its own.
            return WaylandConnection.ConnectToDescriptor (Duplicate ((int) socket.SafeHandle.DangerousGetHandle ()));
        }

        [DllImport ("libc", EntryPoint = "dup")]
        private static extern int Duplicate (int descriptor);

        public SKColor Pixel (int x, int y) => Invoke (() => Compositor.Picture.GetPixel (x, y));

        public void Dispose ()
        {
            foreach (var client in _clients)
                client.Dispose ();
            _stopping = true;
            _thread.Join (3000);
            _directory.Delete (recursive: true);
        }

        private void Run (int width, int height, double scale, WaylandConnection? connection, Func<IGpu?>? gpu, bool composeOnGpu)
        {
            Compositor compositor;
            try {
                var card = gpu?.Invoke ();
                if (composeOnGpu && !((EglGpu) card!).TryStartDrawing ())
                    throw new InvalidOperationException ("Skia cannot draw on this GPU.");
                compositor = new Compositor (width, height, scale, card, composeOnGpu);
                compositor.Server.HandlerFailed += (_, ex) => Failures.Enqueue (ex);
                compositor.Server.AddSocket (Socket);
                _ready.SetResult (compositor);
            } catch (Exception ex) {
                _ready.SetException (ex);
                return;
            }

            var desktop = connection is null ? null : WindowSystem.Connect (connection);
            var window = desktop is null ? null : new NestedWindow (compositor, desktop);
            while (!_stopping) {
                while (_work.TryDequeue (out var action))
                    action ();
                if (desktop is null)
                    compositor.Dispatch (2);
                else
                    desktop.Loop.RunOnce (2);
            }

            window?.Dispose ();
            compositor.Dispose ();
            desktop?.Dispose ();
        }
    }
}
