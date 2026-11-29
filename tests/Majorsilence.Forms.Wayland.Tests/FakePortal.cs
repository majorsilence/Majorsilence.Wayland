using System.Diagnostics;
using Tmds.DBus.Protocol;

namespace Majorsilence.Forms.Wayland.Tests
{
    internal sealed record PortalCall (string Method, string Parent, string Title, Dictionary<string, VariantValue> Options);

    // A private message bus with, on request, a scripted file chooser portal. The bus can activate no
    // services, so a test can never open a dialog on the real desktop.
    internal sealed class FakePortal : IPathMethodHandler, IDisposable
    {
        private const string Configuration = """
            <busconfig>
              <type>session</type>
              <listen>unix:tmpdir=/tmp</listen>
              <auth>EXTERNAL</auth>
              <policy context="default">
                <allow send_destination="*" eavesdrop="true"/>
                <allow eavesdrop="true"/>
                <allow own="*"/>
              </policy>
            </busconfig>
            """;

        private readonly Process _bus;
        private readonly string _configuration;
        private DBusConnection? _connection;

        public FakePortal (bool serve = true)
        {
            _configuration = System.IO.Path.GetTempFileName ();
            System.IO.File.WriteAllText (_configuration, Configuration);
            _bus = Process.Start (new ProcessStartInfo ("dbus-daemon", ["--config-file=" + _configuration, "--nofork", "--print-address=1"]) {
                RedirectStandardOutput = true
            })!;
            Address = _bus.StandardOutput.ReadLine () ?? throw new InvalidOperationException ("dbus-daemon did not start.");

            if (serve)
                Serve ().GetAwaiter ().GetResult ();
        }

        public string Address { get; }

        public List<PortalCall> Calls { get; } = new ();

        // How the next request is answered: the response code and the URIs chosen. Null leaves it open.
        public (uint Code, string[] Uris)? Answer { get; set; } = (0, []);

        // Answer on a path of the portal's own choosing, as old ones do.
        public bool OwnHandles { get; set; }

        public string Path => "/org/freedesktop/portal/desktop";

        public bool HandlesChildPaths => false;

        public ValueTask HandleMethodAsync (MethodContext context)
        {
            var reader = context.Request.GetBodyReader ();
            var call = new PortalCall (context.Request.MemberAsString!, reader.ReadString (), reader.ReadString (),
                reader.ReadDictionaryOfStringToVariantValue ());
            lock (Calls)
                Calls.Add (call);

            var sender = context.Request.SenderAsString!;
            var token = OwnHandles ? "chosen_by_the_portal" : call.Options["handle_token"].GetString ();
            var handle = $"{Path}/request/{sender.TrimStart (':').Replace ('.', '_')}/{token}";
            using (var reply = context.CreateReplyWriter ("o")) {
                reply.WriteObjectPath (handle);
                context.Reply (reply.CreateMessage ());
            }

            if (Answer is { } answer) {
                // A real portal answers after the user is done; give a new subscription time to be made.
                var delay = OwnHandles ? 200 : 0;
                _ = Task.Delay (delay).ContinueWith (_ => Respond (sender, handle, answer.Code, answer.Uris), TaskScheduler.Default);
            }

            return default;
        }

        public void Dispose ()
        {
            _connection?.Dispose ();
            _bus.Kill ();
            _bus.WaitForExit ();
            _bus.Dispose ();
            System.IO.File.Delete (_configuration);
        }

        private async Task Serve ()
        {
            _connection = new DBusConnection (Address);
            await _connection.ConnectAsync ();
            _connection.AddMethodHandler (this);
            await _connection.RequestNameAsync ("org.freedesktop.portal.Desktop", default (RequestNameOptions));
        }

        private void Respond (string destination, string path, uint code, string[] uris)
        {
            using var writer = _connection!.GetMessageWriter ();
            writer.WriteSignalHeader (destination, path, "org.freedesktop.portal.Request", "Response", "ua{sv}");
            writer.WriteUInt32 (code);
            var results = writer.WriteDictionaryStart ();
            writer.WriteDictionaryEntryStart ();
            writer.WriteString ("uris");
            writer.WriteSignature ("as");
            writer.WriteArray (uris);
            writer.WriteDictionaryEnd (results);
            _connection.TrySendMessage (writer.CreateMessage ());
        }
    }
}
