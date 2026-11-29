using System.Buffers.Binary;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Tests.Wire;
using Xunit;

namespace Majorsilence.Wayland.Tests
{
    // The far end of a socket pair: reads the requests a client made and writes events back.
    internal sealed class FakeCompositor : IDisposable
    {
        private readonly List<byte> _received = new ();

        public FakeCompositor ()
        {
            var (near, far) = UnixSocket.CreatePair ();
            Socket = far;
            Client = WaylandConnection.ConnectToDescriptor (near.Detach ());
        }

        public UnixSocket Socket { get; }

        public WaylandConnection Client { get; }

        public Queue<int> Descriptors { get; } = new ();

        // Binds the test global the way a client would, and forgets the requests that took.
        public MswtManager BindManager (uint version = 3)
        {
            var manager = Client.Display.GetRegistry ().Bind<MswtManager> (1, version);
            Requests ();
            return manager;
        }

        public MswtWidget CreateWidget (uint version = 3)
        {
            var widget = BindManager (version).CreateWidget (null);
            Requests ();
            return widget;
        }

        // Every message the client has sent since the last call.
        public List<byte[]> Requests ()
        {
            Client.Flush ();
            var buffer = new byte[4096];
            while (Socket.WaitForData (0)) {
                var read = Socket.Receive (buffer, Descriptors);
                if (read == 0)
                    break;
                _received.AddRange (buffer.AsSpan (0, read));
            }

            var messages = new List<byte[]> ();
            var bytes = _received.ToArray ();
            var offset = 0;
            while (offset < bytes.Length) {
                var size = (int) (BinaryPrimitives.ReadUInt32LittleEndian (bytes.AsSpan (offset + 4)) >> 16);
                messages.Add (bytes.AsSpan (offset, size).ToArray ());
                offset += size;
            }

            _received.Clear ();
            return messages;
        }

        public void Send (uint id, ushort opcode, Action<WaylandMessageWriter>? arguments = null)
        {
            var writer = new WaylandMessageWriter ().Begin (id, opcode);
            arguments?.Invoke (writer);
            var message = writer.Complete ();
            Socket.Send (message, writer.Descriptors);
        }

        public void Dispatch () => Assert.True (Client.Dispatch (1000), "No event arrived.");

        public void Dispose ()
        {
            while (Descriptors.TryDequeue (out var fd))
                Native.Close (fd);
            Client.Dispose ();
            Socket.Dispose ();
        }
    }
}
