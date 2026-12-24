using System.Collections.Concurrent;
using Majorsilence.Wayland.Tests.Wire;

namespace Majorsilence.Wayland.Server.Tests
{
    // A compositor on a thread of its own, as one really is, and clients on the test's thread talking to it
    // over socket pairs. Everything touching the server goes through Invoke.
    internal sealed class ServerHost : IDisposable
    {
        private readonly Thread _thread;
        private readonly ConcurrentQueue<Action> _work = new ();
        private readonly TaskCompletionSource<WaylandServer> _ready = new ();
        private volatile bool _stopping;
        private readonly List<WaylandConnection> _connections = new ();
        private readonly bool _watchFailures;

        public ServerHost (bool watchFailures = true)
        {
            _watchFailures = watchFailures;
            _thread = new Thread (Run) { IsBackground = true, Name = "compositor" };
            _thread.Start ();
            Server = _ready.Task.GetAwaiter ().GetResult ();
        }

        public WaylandServer Server { get; }

        // The failures handlers reported, for tests that expect them.
        public ConcurrentQueue<(WaylandClient? Client, Exception Exception)> Failures { get; } = new ();

        public void Invoke (Action action) => Invoke (() => {
            action ();
            return 0;
        });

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
            // A compositor thread that died would otherwise leave the test waiting for ever.
            if (!done.Task.Wait (5000))
                throw new TimeoutException ("The compositor thread did not run the work." + (Crash is null ? "" : " It crashed: " + Crash));
            return done.Task.GetAwaiter ().GetResult ();
        }

        // What ended the compositor thread, if anything did.
        public Exception? Crash { get; private set; }

        // A client connection and the compositor's end of it.
        public (WaylandConnection Connection, WaylandClient Client) Connect ()
        {
            var (near, far) = UnixSocket.CreatePair ();
            var client = Invoke (() => Server.CreateClient (far.Detach ()));
            var connection = WaylandConnection.ConnectToDescriptor (near.Detach ());
            _connections.Add (connection);
            return (connection, client);
        }

        // A socket the test writes whatever it likes to.
        public (UnixSocket Socket, WaylandClient Client) ConnectRaw ()
        {
            var (near, far) = UnixSocket.CreatePair ();
            return (near, Invoke (() => Server.CreateClient (far.Detach ())));
        }

        public void Dispose ()
        {
            foreach (var connection in _connections)
                connection.Dispose ();
            _stopping = true;
            _thread.Join (3000);
        }

        private void Run ()
        {
            WaylandServer server;
            try {
                server = WaylandServer.Create ();
                if (_watchFailures)
                    server.HandlerFailed += (client, ex) => Failures.Enqueue ((client, ex));
                _ready.SetResult (server);
            } catch (Exception ex) {
                _ready.SetException (ex);
                return;
            }

            try {
                while (!_stopping) {
                    while (_work.TryDequeue (out var action))
                        action ();
                    server.Dispatch (2);
                }
            } catch (Exception ex) {
                Crash = ex;
            }

            server.Dispose ();
        }
    }
}
