using System.Diagnostics;
using System.Net.Sockets;
using Majorsilence.Compositor.XWayland;
using Xunit;

namespace Majorsilence.Compositor.Tests
{
    // With a script in place of Xwayland, that starts as it does and then goes.
    [System.Runtime.Versioning.SupportedOSPlatform ("linux")]
    public sealed class XServerTests : IDisposable
    {
        private readonly string? _path = Environment.GetEnvironmentVariable ("PATH");
        private readonly string _folder = Directory.CreateTempSubdirectory ("wl-x").FullName;
        private readonly CompositorHost _host = new (800, 600);
        private XServer? _server;

        public void Dispose ()
        {
            _host.Do (_ => _server?.Dispose ());
            _host.Dispose ();
            Environment.SetEnvironmentVariable ("PATH", _path);
            Directory.Delete (_folder, true);
        }

        private void StartWith (string script)
        {
            var program = Path.Combine (_folder, "Xwayland");
            File.WriteAllText (program, "#!/bin/bash\n" + script);
            File.SetUnixFileMode (program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Environment.SetEnvironmentVariable ("PATH", _folder + ":" + _path);
            _server = _host.Invoke (() => XServer.TryStart (_host.Compositor));
            Assert.NotNull (_server);
        }

        private Socket Connect ()
        {
            var socket = new Socket (AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try {
                socket.Connect (new UnixDomainSocketEndPoint ($"/tmp/.X11-unix/X{_server!.Number}"));
                return socket;
            } catch {
                socket.Dispose ();
                throw;
            }
        }

        private static void Until (Func<bool> condition)
        {
            var clock = Stopwatch.StartNew ();
            while (!condition ()) {
                Assert.True (clock.Elapsed < TimeSpan.FromSeconds (15), "Timed out.");
                Thread.Sleep (10);
            }
        }

        [Fact]
        public void TheEndOfTheLineWithTheDisplayNumberIsWaitedFor ()
        {
            // The last argument is where the number goes.
            StartWith ($"printf 2 >&${{@: -1}}\nsleep 0.2\nprintf '\\n' >&${{@: -1}} && touch '{_folder}/written'\n");
            using var program = Connect ();
            Until (() => File.Exists (Path.Combine (_folder, "written")));
        }

        [Fact]
        public void ProgramsAreRefusedOnceItIsClearThatItDoesNotStart ()
        {
            StartWith ($"echo >> '{_folder}/starts'\n");
            using var program = Connect ();
            Until (() => {
                try {
                    Connect ().Dispose ();
                    return false;
                } catch (SocketException) {
                    return true;
                }
            });
            Assert.Equal (5, File.ReadAllLines (Path.Combine (_folder, "starts")).Length);
        }
    }
}
