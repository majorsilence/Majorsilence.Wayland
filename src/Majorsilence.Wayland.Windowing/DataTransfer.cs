namespace Majorsilence.Wayland.Windowing
{
    // Moving data between clients: one writes into a pipe whose descriptor travels through the compositor.
    internal static unsafe class DataTransfer
    {
        private const int Limit = 64 * 1024 * 1024;
        // A pipe reported writable has room for at least this much, so such a write does not block.
        private const int Chunk = 4096;

        // Asks for data with request and collects it. Null if the other side stalls or sends too much.
        public static byte[]? Receive (WaylandConnection connection, Action<int> request, int idleTimeoutMilliseconds)
        {
            var pipe = stackalloc int[2];
            if (LibC.Pipe (pipe, LibC.O_CLOEXEC) != 0)
                throw LibC.Error ("pipe2");

            try {
                try {
                    request (pipe[1]);   // libwayland keeps its own duplicate
                    connection.Flush ();
                } finally {
                    _ = LibC.Close (pipe[1]);
                }

                var data = new MemoryStream ();
                var buffer = new byte[16 * 1024];
                fixed (byte* pointer = buffer) {
                    while (data.Length <= Limit) {
                        if (!LibC.Wait (pipe[0], LibC.POLLIN, idleTimeoutMilliseconds))
                            return null;

                        var read = LibC.Read (pipe[0], pointer, (nuint) buffer.Length);
                        if (read == 0)
                            return data.ToArray ();
                        if (read < 0)
                            return null;

                        data.Write (buffer, 0, (int) read);
                    }
                }

                return null;
            } finally {
                _ = LibC.Close (pipe[0]);
            }
        }

        // Writes in the background, as the reader may be slow, or be waiting on this very thread. Closes the
        // descriptor. The runtime ignores SIGPIPE, so a reader that gives up shows as a failed write.
        public static Task Send (int descriptor, byte[] data, int idleTimeoutMilliseconds = 30_000)
            => Task.Run (() => {
                try {
                    fixed (byte* pointer = data) {
                        var sent = 0;
                        while (sent < data.Length && LibC.Wait (descriptor, LibC.POLLOUT, idleTimeoutMilliseconds)) {
                            var written = LibC.Write (descriptor, pointer + sent, (nuint) Math.Min (Chunk, data.Length - sent));
                            if (written <= 0)
                                break;
                            sent += (int) written;
                        }
                    }
                } catch (IOException) {
                    // The reader gets what it got.
                } finally {
                    _ = LibC.Close (descriptor);
                }
            });
    }
}
