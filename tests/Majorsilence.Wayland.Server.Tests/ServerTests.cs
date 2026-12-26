using System.Runtime.InteropServices;
using Majorsilence.Wayland.Tests.Wire;
using Xunit;
using C = Majorsilence.Wayland.Protocols;
using S = Majorsilence.Wayland.Server.Protocols;

[assembly: CollectionBehavior (DisableTestParallelization = true)]

namespace Majorsilence.Wayland.Server.Tests
{
    public sealed class ServerTests : IDisposable
    {
        private readonly ServerHost _host = new ();

        public void Dispose () => _host.Dispose ();

        // A client's registry, with what it offers.
        private static (C.WlRegistry Registry, Dictionary<string, (uint Name, uint Version)> Globals) Registry (WaylandConnection connection)
        {
            var registry = connection.Display.GetRegistry ();
            var globals = new Dictionary<string, (uint, uint)> ();
            registry.Global += (name, iface, version) => globals[iface] = (name, version);
            connection.Roundtrip ();
            return (registry, globals);
        }

        private static T Bind<T> (WaylandConnection connection, uint version) where T : WaylandProxy, IWaylandProxy<T>
        {
            var (registry, globals) = Registry (connection);
            var (name, offered) = globals[T.InterfaceName];
            return registry.Bind<T> (name, Math.Min (offered, version));
        }

        [Fact]
        public void AGlobalIsOfferedAndBound ()
        {
            var bound = new List<S.WlCompositor> ();
            _host.Invoke (() => _host.Server.CreateGlobal<S.WlCompositor> (6, bound.Add));
            var (connection, _) = _host.Connect ();

            var (_, globals) = Registry (connection);
            Assert.Equal (6u, globals["wl_compositor"].Version);
            Assert.False (globals.ContainsKey ("wl_shm"));

            using var _ = connection;
            var compositor = Bind<C.WlCompositor> (connection, 4);
            connection.Roundtrip ();

            var resource = Assert.Single (_host.Invoke (() => bound.ToList ()));
            Assert.Equal (4u, resource.Version);
            Assert.Equal ("wl_compositor", resource.ProtocolName);
        }

        [Fact]
        public void RequestsReachTheHandlerWithTheirArguments ()
        {
            var log = new List<string> ();
            var surfaces = new List<S.WlSurface> ();
            _host.Invoke (() => _host.Server.CreateGlobal<S.WlCompositor> (6, compositor => compositor.CreateSurface += surface => {
                surfaces.Add (surface);
                surface.SetBufferScale += scale => log.Add ($"scale {scale}");
                surface.Damage += (x, y, w, h) => log.Add ($"damage {x},{y} {w}x{h}");
                surface.Commit += () => log.Add ("commit");
                surface.DestroyRequest += () => log.Add ("destroy");
                surface.Destroyed += () => log.Add ("gone");
            }));
            var (connection, _) = _host.Connect ();
            var compositor = Bind<C.WlCompositor> (connection, 6);

            var surface = compositor.CreateSurface ();
            surface.SetBufferScale (2);
            surface.Damage (1, -2, 30, 40);
            surface.Commit ();
            surface.Destroy ();
            connection.Roundtrip ();

            Assert.Equal (new[] { "scale 2", "damage 1,-2 30x40", "commit", "destroy", "gone" }, _host.Invoke (() => log.ToList ()));
        }

        [Fact]
        public void ARequestThatCreatesAnObjectGetsOneAndTheServerCanAnswerIt ()
        {
            _host.Invoke (() => _host.Server.CreateGlobal<S.WlCompositor> (6, compositor => compositor.CreateSurface += surface => {
                surface.Frame += callback => callback.Done (1234);
            }));
            var (connection, _) = _host.Connect ();
            var compositor = Bind<C.WlCompositor> (connection, 6);
            var surface = compositor.CreateSurface ();
            uint? done = null;

            var callback = surface.Frame ();
            callback.Done += time => done = time;
            connection.Roundtrip ();

            Assert.Equal (1234u, done);
        }

        [Fact]
        public void ADescriptorArrivesUsable ()
        {
            string? text = null;
            uint? size = null;
            _host.Invoke (() => _host.Server.CreateGlobal<S.WlShm> (1, shm => shm.CreatePool += (pool, fd, poolSize) => {
                // The client's memory file: read what it wrote.
                var buffer = new byte[5];
                unsafe {
                    fixed (byte* pointer = buffer)
                        _ = LibC.Read (fd, pointer, 5);
                }

                text = System.Text.Encoding.ASCII.GetString (buffer);
                size = (uint) poolSize;
                _ = LibC.Close (fd);
            }));
            var (connection, _) = _host.Connect ();
            var shm = Bind<C.WlShm> (connection, 1);

            using (var memory = new SharedMemory (4096)) {
                unsafe {
                    var hello = "hello"u8;
                    hello.CopyTo (new Span<byte> ((void*) memory.Address, 5));
                }

                // The pool's descriptor is read from its start, wherever the client's own mapping is.
                shm.CreatePool (memory.Descriptor, 4096).Destroy ();
                connection.Roundtrip ();
            }

            Assert.Equal ("hello", _host.Invoke (() => text));
            Assert.Equal (4096u, _host.Invoke (() => size));
        }

        [Fact]
        public void EventsNewerThanTheClientsVersionAreNotSent ()
        {
            S.WlSurface? surface = null;
            _host.Invoke (() => _host.Server.CreateGlobal<S.WlCompositor> (6, compositor => compositor.CreateSurface += s => surface = s));
            var (connection, _) = _host.Connect ();
            var compositor = Bind<C.WlCompositor> (connection, 4);
            var seen = new List<int> ();
            var proxy = compositor.CreateSurface ();
            proxy.PreferredBufferScale += seen.Add;
            connection.Roundtrip ();

            _host.Invoke (() => surface!.PreferredBufferScale (2));   // since version 6
            connection.Roundtrip ();
            Assert.Empty (seen);

            // The same on a client that bound the newer version.
            var (modern, _) = _host.Connect ();
            var newer = Bind<C.WlCompositor> (modern, 6).CreateSurface ();
            newer.PreferredBufferScale += seen.Add;
            modern.Roundtrip ();
            _host.Invoke (() => surface!.PreferredBufferScale (3));
            modern.Roundtrip ();
            Assert.Equal (new[] { 3 }, seen);
        }

        [Fact]
        public void AnObjectTheServerMakesIsUsableByTheClient ()
        {
            S.WlDataDevice? device = null;
            _host.Invoke (() => {
                _host.Server.CreateGlobal<S.WlSeat> (9, _ => { });
                _host.Server.CreateGlobal<S.WlDataDeviceManager> (3, manager => manager.GetDataDevice += (created, _) => device = created);
            });
            var (connection, _) = _host.Connect ();
            var (registry, globals) = Registry (connection);
            var seat = registry.Bind<C.WlSeat> (globals["wl_seat"].Name, 9);
            var manager = registry.Bind<C.WlDataDeviceManager> (globals["wl_data_device_manager"].Name, 3);
            var clientDevice = manager.GetDataDevice (seat);
            var offered = new List<string> ();
            clientDevice.DataOffer += offer => offer.Offer += offered.Add;
            connection.Roundtrip ();

            _host.Invoke (() => {
                var offer = _host.Server.CreateResource<S.WlDataOffer> (device!.Client, device.Version);
                device.DataOffer (offer);
                offer.Offer ("text/plain");
                offer.Offer ("image/png");
            });
            connection.Roundtrip ();

            Assert.Equal (new[] { "text/plain", "image/png" }, offered);
        }

        [Fact]
        public void AProtocolErrorReachesTheClient ()
        {
            S.WlSurface? surface = null;
            _host.Invoke (() => _host.Server.CreateGlobal<S.WlCompositor> (6, compositor => compositor.CreateSurface += s => surface = s));
            var (connection, client) = _host.Connect ();
            Bind<C.WlCompositor> (connection, 6).CreateSurface ();
            connection.Roundtrip ();

            _host.Invoke (() => surface!.PostError ((uint) S.WlSurfaceError.InvalidScale, "scale must be positive"));

            Assert.Throws<WaylandProtocolException> (() => connection.Roundtrip ());
            Assert.True (_host.Invoke (() => client.IsDisconnected) || SpinUntil (() => _host.Invoke (() => client.IsDisconnected)));
        }

        private static bool SpinUntil (Func<bool> condition)
        {
            var deadline = Environment.TickCount64 + 3000;
            while (!condition ()) {
                if (Environment.TickCount64 > deadline)
                    return false;
                Thread.Sleep (5);
            }

            return true;
        }

        [Fact]
        public void ADisconnectingClientLosesItsResourcesAndTheServerHearsOfBoth ()
        {
            var log = new List<string> ();
            _host.Invoke (() => _host.Server.CreateGlobal<S.WlCompositor> (6, compositor => compositor.CreateSurface += surface => {
                surface.Destroyed += () => log.Add ("surface gone");
            }));
            var (connection, client) = _host.Connect ();
            _host.Invoke (() => client.Disconnected += () => log.Add ("client gone"));
            Bind<C.WlCompositor> (connection, 6).CreateSurface ();
            connection.Roundtrip ();

            connection.Dispose ();

            Assert.True (SpinUntil (() => _host.Invoke (() => log.Count == 2)));
            // The client is announced first, while what it owned still exists.
            Assert.Equal (new[] { "client gone", "surface gone" }, _host.Invoke (() => log.ToList ()));
            Assert.Empty (_host.Invoke (() => _host.Server.Clients.ToList ()));
        }

        [Fact]
        public void FlushingWhileGoneClientsAreTornDownIsHarmless ()
        {
            var surfaces = new List<S.WlSurface> ();
            var gone = 0;
            _host.Invoke (() => _host.Server.CreateGlobal<S.WlCompositor> (6, compositor => compositor.CreateSurface += made => {
                surfaces.Add (made);
                // What hears of a client going may well flush, while libwayland is partway through flushing.
                made.Destroyed += () => {
                    gone++;
                    _host.Server.Flush ();
                };
            }));
            var clients = Enumerable.Range (0, 3).Select (_ => _host.Connect ()).ToList ();
            foreach (var (connection, _) in clients) {
                Bind<C.WlCompositor> (connection, 6).CreateSurface ();
                connection.Roundtrip ();
            }

            _host.Invoke (() => {
                foreach (var (connection, _) in clients)
                    connection.Dispose ();
                // Sending to a client that has gone is what disconnects it.
                foreach (var surface in surfaces)
                    surface.PreferredBufferScale (2);
                _host.Server.Flush ();
            });

            Assert.True (SpinUntil (() => _host.Invoke (() => clients.All (c => c.Client.IsDisconnected))));
            Assert.Equal (3, _host.Invoke (() => gone));
        }

        [DllImport ("libc", EntryPoint = "shutdown")]
        private static extern int Shutdown (int socket, int how);

        [Fact]
        public void AHandlerMayFlushToAClientThatHasGone ()
        {
            var handled = 0;
            var reading = 0;
            _host.Invoke (() => _host.Server.CreateGlobal<S.WlCompositor> (6, compositor => compositor.CreateSurface += surface => {
                surface.Commit += () => {
                    surface.PreferredBufferScale (2);
                    _host.Server.Flush ();
                    // Still here: a client is not taken apart while its request is being handled.
                    Assert.False (surface.IsDestroyed);
                    handled++;
                };
            }));
            var (connection, client) = _host.Connect ();
            var made = Bind<C.WlCompositor> (connection, 6).CreateSurface ();
            connection.Roundtrip ();

            _host.Invoke (() => {
                // It stops listening without hanging up, so that its request is still read.
                reading = Shutdown (connection.FileDescriptor, 0);
                made.Commit ();
                connection.Flush ();
            });

            Assert.True (SpinUntil (() => _host.Invoke (() => handled == 1)));
            Assert.True (SpinUntil (() => _host.Invoke (() => client.IsDisconnected)));
            Assert.Equal (0, reading);
            Assert.Empty (_host.Failures);
        }

        [Fact]
        public void AFailingHandlerDisconnectsOnlyItsClient ()
        {
            _host.Invoke (() => _host.Server.CreateGlobal<S.WlCompositor> (6, compositor => compositor.CreateSurface += surface => {
                surface.Commit += () => throw new InvalidOperationException ("a bug");
            }));
            var (bad, badClient) = _host.Connect ();
            var (good, _) = _host.Connect ();
            var surface = Bind<C.WlCompositor> (bad, 6).CreateSurface ();
            Bind<C.WlCompositor> (good, 6).CreateSurface ();
            good.Roundtrip ();

            surface.Commit ();
            bad.Flush ();

            Assert.True (SpinUntil (() => _host.Invoke (() => badClient.IsDisconnected)));
            Assert.ThrowsAny<IOException> (() => bad.Roundtrip ());
            Assert.Equal ("a bug", _host.Failures.Single ().Exception.Message);
            good.Roundtrip ();   // still being served
        }

        [Fact]
        public void AFailureNobodyWatchesForIsNotLost ()
        {
            using var unwatched = new ServerHost (watchFailures: false);
            unwatched.Invoke (() => unwatched.Server.CreateGlobal<S.WlCompositor> (6, compositor => compositor.CreateSurface += surface => {
                surface.Commit += () => throw new InvalidOperationException ("unwatched bug");
            }));
            var (connection, _) = unwatched.Connect ();
            Bind<C.WlCompositor> (connection, 6).CreateSurface ().Commit ();
            connection.Flush ();

            Assert.True (SpinUntil (() => unwatched.Crash is not null));
            Assert.Equal ("unwatched bug", unwatched.Crash!.Message);
        }

        [Fact]
        public void AnInterfaceIsNeverOfferedAtANewerVersionThanTheBindingsKnow ()
        {
            _host.Invoke (() => _host.Server.CreateGlobal<S.WlCompositor> (99, _ => { }));
            var (connection, _) = _host.Connect ();

            Assert.Equal (S.WlCompositor.InterfaceVersion, Registry (connection).Globals["wl_compositor"].Version);
        }

        [Fact]
        public void GarbageFromAClientEndsItWithoutHarmingOthers ()
        {
            _host.Invoke (() => _host.Server.CreateGlobal<S.WlCompositor> (6, _ => { }));
            var (good, _) = _host.Connect ();
            Bind<C.WlCompositor> (good, 6);
            var (socket, client) = _host.ConnectRaw ();

            // An object that does not exist, a message that claims to be bigger than it is, and noise.
            var random = new Random (7);
            var junk = new byte[2000];
            random.NextBytes (junk);
            // All in one write: the compositor may hang up as soon as it has seen the first of it.
            byte[] bad = [99, 0, 0, 0, 0, 0, 8, 0, 255, 255, 255, 255, 12, 0, 4, 0, .. junk];
            socket.Send (bad, ReadOnlySpan<int>.Empty);

            Assert.True (SpinUntil (() => _host.Invoke (() => client.IsDisconnected)));
            good.Roundtrip ();
            Bind<C.WlCompositor> (good, 6);
            Assert.Empty (_host.Failures);
        }

        [Fact]
        public void ARequestOnTheWrongKindOfObjectIsAnErrorNotACrash ()
        {
            _host.Invoke (() => {
                _host.Server.CreateGlobal<S.WlCompositor> (6, compositor => compositor.CreateSurface += _ => { });
                _host.Server.CreateGlobal<S.WlSeat> (9, _ => { });
            });
            var (connection, client) = _host.Connect ();
            var (registry, globals) = Registry (connection);
            var compositor = registry.Bind<C.WlCompositor> (globals["wl_compositor"].Name, 6);
            var seat = registry.Bind<C.WlSeat> (globals["wl_seat"].Name, 9);
            connection.Roundtrip ();

            // Naming a seat where a surface belongs: wl_compositor.create_region has no object argument, so
            // use wl_seat.get_pointer's reply path indirectly via a bogus bind of a missing global instead.
            Assert.Throws<WaylandProtocolException> (() => {
                registry.Bind<C.WlShm> (globals["wl_seat"].Name, 1);   // the name of a seat, as a shm
                connection.Roundtrip ();
            });
            Assert.True (SpinUntil (() => _host.Invoke (() => client.IsDisconnected)));
            GC.KeepAlive (compositor);
            GC.KeepAlive (seat);
        }

        [Fact]
        public void AGlobalCanBeWithdrawn ()
        {
            var global = _host.Invoke (() => _host.Server.CreateGlobal<S.WlCompositor> (6, _ => { }));
            var (connection, _) = _host.Connect ();
            var registry = connection.Display.GetRegistry ();
            var removed = new List<uint> ();
            registry.GlobalRemove += removed.Add;
            connection.Roundtrip ();

            _host.Invoke (global.Remove);
            connection.Roundtrip ();

            Assert.Single (removed);
        }
    }
}
