using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Majorsilence.Wayland.Tests
{
    public class TransportTests
    {
        [Fact]
        public void Descriptor_arrives_and_refers_to_the_same_memory ()
        {
            var (near, far) = UnixSocket.CreatePair ();
            using var _ = near;
            using var __ = far;
            using var memory = new SharedMemory (4096);
            "shared"u8.CopyTo (memory.AsSpan ());

            near.Send ([1, 2, 3, 4], [memory.Descriptor]);
            var buffer = new byte[64];
            var descriptors = new Queue<int> ();
            var read = far.Receive (buffer, descriptors);

            Assert.Equal (4, read);
            var received = Assert.Single (descriptors);
            Assert.NotEqual (memory.Descriptor, received);

            using var handle = new SafeFileHandle (received, ownsHandle: true);
            var contents = new byte[6];
            RandomAccess.Read (handle, contents, 0);
            Assert.Equal ("shared"u8.ToArray (), contents);
        }

        // The peer sends one event a byte at a time, so the connection has to reassemble it across reads.
        [Fact]
        public async Task Message_split_across_reads_is_delivered_whole ()
        {
            var (near, far) = UnixSocket.CreatePair ();
            using var server = far;
            using var connection = new WaylandConnection (near);
            var values = new List<uint> ();
            var id = connection.CreateObject ((_, body) => values.Add (new WaylandMessageReader (body).UInt ()));
            var message = new WaylandMessageWriter ().Begin (id, 0).UInt (0x01020304).Complete ().ToArray ();

            var fake = Task.Run (() => {
                foreach (var b in message) {
                    server.Send ([b], []);
                    Thread.Sleep (2);
                }
            }, TestContext.Current.CancellationToken);

            while (values.Count == 0)
                Assert.True (connection.Dispatch (1000), "Timed out waiting for the event.");
            await fake;

            Assert.Equal (0x01020304u, Assert.Single (values));
        }

        [Fact]
        public void Display_error_is_reported ()
        {
            var (near, far) = UnixSocket.CreatePair ();
            using var server = far;
            using var connection = new WaylandConnection (near);
            var error = new WaylandMessageWriter ()
                .Begin (WaylandConnection.DisplayId, 0).UInt (4).UInt (2).String ("bad buffer").Complete ();
            server.Send (error, []);

            var thrown = Assert.Throws<WaylandProtocolException> (() => connection.Dispatch (1000));

            Assert.Contains ("bad buffer", thrown.Message);
        }

        [Fact]
        public void Ids_are_reused_only_after_delete_id ()
        {
            var (near, far) = UnixSocket.CreatePair ();
            using var server = far;
            using var connection = new WaylandConnection (near);

            var first = connection.CreateObject ();
            connection.RemoveHandler (first);
            var second = connection.CreateObject ();
            Assert.NotEqual (first, second);

            server.Send (new WaylandMessageWriter ().Begin (WaylandConnection.DisplayId, 1).UInt (first).Complete (), []);
            connection.Dispatch (1000);

            Assert.Equal (first, connection.CreateObject ());
        }

        [Fact]
        public void Closed_connection_is_reported ()
        {
            var (near, far) = UnixSocket.CreatePair ();
            using var connection = new WaylandConnection (near);
            far.Dispose ();

            Assert.Throws<IOException> (() => connection.Dispatch (1000));
        }
    }
}
