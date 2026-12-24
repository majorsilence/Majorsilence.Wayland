using Majorsilence.Wayland.Tests.Wire;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace Majorsilence.Wayland.Tests
{
    public class TransportTests
    {
        [Fact]
        public void Shared_memory_is_the_same_memory_for_whoever_receives_the_descriptor ()
        {
            var (near, far) = UnixSocket.CreatePair ();
            using var _ = near;
            using var __ = far;
            using var memory = new SharedMemory (4096);
            "shared"u8.CopyTo (memory.AsSpan ());

            near.Send ([1, 2, 3, 4], [memory.Descriptor]);
            var descriptors = new Queue<int> ();
            far.Receive (new byte[64], descriptors);

            using var handle = new SafeFileHandle (Assert.Single (descriptors), ownsHandle: true);
            var contents = new byte[6];
            RandomAccess.Read (handle, contents, 0);
            Assert.Equal ("shared"u8.ToArray (), contents);
        }

        [Fact]
        public void Closed_connection_is_reported ()
        {
            using var fake = new FakeCompositor ();
            fake.Socket.Dispose ();

            Assert.Throws<IOException> (() => fake.Client.Dispatch (1000));
        }

        [Fact]
        public async Task A_request_to_a_compositor_that_has_gone_fails_instead_of_waiting_for_ever ()
        {
            using var fake = new FakeCompositor ();
            fake.Socket.Dispose ();

            // Flushing finds the broken pipe while a read is prepared; that must not leave libwayland waiting
            // for a reader that never finishes.
            var roundtrip = Task.Run (() => Assert.ThrowsAny<IOException> (() => fake.Client.Roundtrip (2000)));

            await roundtrip.WaitAsync (TimeSpan.FromSeconds (5), TestContext.Current.CancellationToken);
        }

        [Fact]
        public void Silence_is_a_timeout ()
        {
            using var fake = new FakeCompositor ();

            Assert.False (fake.Client.Dispatch (20));
            Assert.Throws<TimeoutException> (() => fake.Client.Roundtrip (50));
        }
    }
}
