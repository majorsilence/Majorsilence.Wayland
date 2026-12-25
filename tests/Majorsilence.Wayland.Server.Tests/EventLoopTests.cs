using Majorsilence.Wayland.Tests.Wire;
using Xunit;
using C = Majorsilence.Wayland.Protocols;

namespace Majorsilence.Wayland.Server.Tests
{
    public sealed class EventLoopTests : IDisposable
    {
        private readonly ServerHost _host = new ();

        public void Dispose () => _host.Dispose ();

        private bool Eventually (Func<bool> condition) => SpinWait.SpinUntil (() => _host.Invoke (condition), 2000);

        private static unsafe (int Read, int Write) Pipe ()
        {
            var ends = stackalloc int[2];
            Assert.Equal (0, LibC.Pipe (ends, LibC.O_CLOEXEC));
            return (ends[0], ends[1]);
        }

        private static unsafe void WriteByte (int fd)
        {
            byte value = 1;
            Assert.Equal (1, LibC.Write (fd, &value, 1));
        }

        private static unsafe void ReadByte (int fd)
        {
            byte value;
            _ = LibC.Read (fd, &value, 1);
        }

        [Fact]
        public void EachSerialIsNew ()
        {
            var (first, second, last) = _host.Invoke (() => (_host.Server.NextSerial (), _host.Server.NextSerial (), _host.Server.Serial));

            Assert.Equal (first + 1, second);
            Assert.Equal (second, last);
        }

        [Fact]
        public void AStartedTimerFiresOnceAndCanBeStartedAgain ()
        {
            var fired = 0;
            var timer = _host.Invoke (() => _host.Server.CreateTimer (() => fired++));

            _host.Invoke (() => timer.Start (TimeSpan.Zero));
            Assert.True (Eventually (() => fired == 1));
            Thread.Sleep (30);
            Assert.Equal (1, _host.Invoke (() => fired));

            _host.Invoke (() => timer.Start (TimeSpan.FromMilliseconds (5)));
            Assert.True (Eventually (() => fired == 2));
        }

        [Fact]
        public void AStoppedTimerDoesNotFire ()
        {
            var fired = 0;
            _host.Invoke (() => {
                var timer = _host.Server.CreateTimer (() => fired++);
                timer.Start (TimeSpan.FromMilliseconds (20));
                timer.Stop ();
            });

            Thread.Sleep (80);
            Assert.Equal (0, _host.Invoke (() => fired));
        }

        [Fact]
        public void AWatchedDescriptorIsReportedUntilItsSourceIsDisposed ()
        {
            var (read, write) = Pipe ();
            var calls = 0;
            var source = _host.Invoke (() => _host.Server.WatchDescriptor (read, WaylandDescriptorEvents.Readable, events => {
                Assert.Equal (WaylandDescriptorEvents.Readable, events);
                ReadByte (read);
                calls++;
            }));

            WriteByte (write);
            Assert.True (Eventually (() => calls == 1));

            _host.Invoke (source.Dispose);
            WriteByte (write);
            Thread.Sleep (30);
            Assert.Equal (1, _host.Invoke (() => calls));
            Assert.Empty (_host.Failures);
            _ = LibC.Close (read);
            _ = LibC.Close (write);
        }

        [Fact]
        public void ACallbackThatThrowsIsRemovedAndReported ()
        {
            var (read, write) = Pipe ();
            // Left readable, so it would be called for ever if it stayed.
            WriteByte (write);
            var source = _host.Invoke (() => _host.Server.WatchDescriptor (
                read, WaylandDescriptorEvents.Readable, _ => throw new InvalidOperationException ("broken")));

            Assert.True (Eventually (() => source.IsDisposed));
            Thread.Sleep (30);
            var failure = Assert.Single (_host.Failures);
            Assert.Null (failure.Client);
            Assert.Equal ("broken", failure.Exception.Message);
            _ = LibC.Close (read);
            _ = LibC.Close (write);
        }

        [Fact]
        public void DisposingTheServerDisconnectsItsClients ()
        {
            var (connection, client) = _host.Connect ();
            var heard = false;
            _host.Invoke (() => {
                client.Disconnected += () => heard = true;
                _host.Server.CreateTimer (() => { });
                _host.Server.Dispose ();
            });

            Assert.True (heard);
            Assert.True (client.IsDisconnected);
            Assert.ThrowsAny<IOException> (() => connection.Roundtrip (2000));
        }

        [Fact]
        public async Task WhatWasQueuedIsSentBeforeWaiting ()
        {
            using var server = WaylandServer.Create ();
            var (near, far) = UnixSocket.CreatePair ();
            server.CreateClient (far.Detach ());
            using var connection = WaylandConnection.ConnectToDescriptor (near.Detach ());
            var globals = new List<string> ();
            var registry = connection.Display.GetRegistry ();
            registry.Global += (_, iface, _) => globals.Add (iface);
            connection.Flush ();
            server.Dispatch (100);

            // Queues an announcement for the registry, with nothing from the client to wake the dispatch below.
            server.InitializeSharedMemory ();
            var received = Task.Run (() => connection.Dispatch (1000), TestContext.Current.CancellationToken);
            server.Dispatch (3000);
            await received;

            Assert.Contains ("wl_shm", globals);
        }
    }
}
