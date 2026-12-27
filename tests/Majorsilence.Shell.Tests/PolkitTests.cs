using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using Tmds.DBus.Protocol;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class PolkitTests
    {
        private const string AgentPath = "/com/majorsilence/PolicyKit/AuthenticationAgent";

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

        private sealed class Authority : IPathMethodHandler
        {
            public TaskCompletionSource<(string Agent, string Kind, string Session)> Registered { get; } = new ();

            public string Path => "/org/freedesktop/PolicyKit1/Authority";

            public bool HandlesChildPaths => false;

            public ValueTask HandleMethodAsync (MethodContext context)
            {
                var reader = context.Request.GetBodyReader ();
                reader.AlignStruct ();
                var kind = reader.ReadString ();
                var about = reader.ReadDictionaryOfStringToVariantValue ();
                Registered.TrySetResult ((context.Request.SenderAsString!, kind, about["session-id"].GetString ()));
                using var reply = context.CreateReplyWriter (null);
                context.Reply (reply.CreateMessage ());
                return default;
            }
        }

        // Asks the agent as polkit would; null if it says the person proved who they were, else the error's name.
        private static async Task<string?> Begin (DBusConnection from, string agent, string cookie)
        {
            MessageBuffer Call ()
            {
                using var writer = from.GetMessageWriter ();
                writer.WriteMethodCallHeader (agent, AgentPath, "org.freedesktop.PolicyKit1.AuthenticationAgent",
                    "BeginAuthentication", "sssa{ss}sa(sa{sv})");
                writer.WriteString ("org.example.fix");
                writer.WriteString ("Authentication is required to fix it");
                writer.WriteString (string.Empty);
                var details = writer.WriteDictionaryStart ();
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("program");
                writer.WriteString ("/usr/bin/fix");
                writer.WriteDictionaryEnd (details);
                writer.WriteString (cookie);
                var identities = writer.WriteArrayStart (DBusType.Struct);
                writer.WriteStructureStart ();
                writer.WriteString ("unix-user");
                var about = writer.WriteDictionaryStart ();
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("uid");
                writer.WriteVariantUInt32 (0);
                writer.WriteDictionaryEnd (about);
                writer.WriteArrayEnd (identities);
                return writer.CreateMessage ();
            }

            try {
                await from.CallMethodAsync (Call ());
                return null;
            } catch (DBusErrorReplyException ex) {
                return ex.ErrorName;
            }
        }

        [Fact]
        public async Task PolkitsQuestionsArePutToThePersonAndTheAnswerSentBack ()
        {
            var cancel = TestContext.Current.CancellationToken;
            var configuration = Path.GetTempFileName ();
            await File.WriteAllTextAsync (configuration, Configuration, cancel);
            using var bus = Process.Start (new ProcessStartInfo ("dbus-daemon", ["--config-file=" + configuration, "--nofork", "--print-address=1"]) {
                RedirectStandardOutput = true
            })!;
            try {
                var address = (await bus.StandardOutput.ReadLineAsync (cancel))!;
                using var polkit = new DBusConnection (address);
                await polkit.ConnectAsync ();
                var authority = new Authority ();
                polkit.AddMethodHandler (authority);
                await polkit.RequestNameAsync ("org.freedesktop.PolicyKit1");

                var asked = new List<Authorization> ();
                // Away from the test's own thread, which the stand-in for polkit answers on.
                using var agent = await Task.Run (() => PolkitAgent.TryStart (address, "7", async (question, gaveUp) => {
                    asked.Add (question);
                    if (question.Cookie == "never")
                        await Task.Delay (Timeout.Infinite, gaveUp);
                    return question.Cookie == "good";
                }), cancel);
                Assert.NotNull (agent);
                var (name, kind, session) = await authority.Registered.Task.WaitAsync (cancel);
                Assert.Equal (("unix-session", "7"), (kind, session));

                Assert.Null (await Begin (polkit, name, "good"));
                Assert.Equal (new Authorization ("org.example.fix", "Authentication is required to fix it", "root", "good"), asked[0]);
                Assert.Equal ("org.freedesktop.PolicyKit1.Error.Cancelled", await Begin (polkit, name, "bad"));

                // One that polkit takes back while the person is still being asked.
                var waiting = Begin (polkit, name, "never");
                while (asked.Count < 3)
                    await Task.Delay (10, cancel);
                MessageBuffer Withdraw ()
                {
                    using var writer = polkit.GetMessageWriter ();
                    writer.WriteMethodCallHeader (name, AgentPath, "org.freedesktop.PolicyKit1.AuthenticationAgent", "CancelAuthentication", "s");
                    writer.WriteString ("never");
                    return writer.CreateMessage ();
                }
                await polkit.CallMethodAsync (Withdraw ());
                Assert.Equal ("org.freedesktop.PolicyKit1.Error.Cancelled", await waiting.WaitAsync (cancel));

                // Nobody else may have the person asked for a password.
                using var other = new DBusConnection (address);
                await other.ConnectAsync ();
                Assert.Equal ("org.freedesktop.PolicyKit1.Error.Failed", await Begin (other, name, "good"));
                Assert.Equal (3, asked.Count);
            } finally {
                bus.Kill ();
                await bus.WaitForExitAsync (CancellationToken.None);
                File.Delete (configuration);
            }
        }

        [Theory]
        [InlineData ("secret", true)]
        [InlineData ("guess", false)]
        public async Task TheHelperIsToldWhoAndWhatAndSaysWhetherItWasRight (string password, bool right)
        {
            var cancel = TestContext.Current.CancellationToken;
            var path = Path.Combine (Path.GetTempPath (), $"polkit-{Environment.ProcessId}-{password}");
            using var listener = new Socket (AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind (new UnixDomainSocketEndPoint (path));
            listener.Listen ();
            try {
                using var client = new Socket (AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                await client.ConnectAsync (new UnixDomainSocketEndPoint (path), cancel);
                using var server = new NetworkStream (await listener.AcceptAsync (cancel), ownsSocket: true);
                using var stream = new NetworkStream (client, ownsSocket: false);

                var helper = Task.Run (async () => {
                    using var reader = new StreamReader (server, leaveOpen: true);
                    var heard = new List<string?> { await reader.ReadLineAsync (cancel), await reader.ReadLineAsync (cancel) };
                    // Escaped as GLib escapes: a letter with an accent goes as the octal of its bytes.
                    await server.WriteAsync (Encoding.ASCII.GetBytes ("PAM_TEXT_INFO Touch the \\\"reader\\\"\\n\nPAM_PROMPT_ECHO_OFF Mot de passe\\302\\240: \n"), cancel);
                    heard.Add (await reader.ReadLineAsync (cancel));
                    await server.WriteAsync (Encoding.ASCII.GetBytes (heard[2] == "secret" ? "SUCCESS\n" : "FAILURE\n"), cancel);
                    return heard;
                }, cancel);

                var told = new List<string> ();
                var prompts = new List<(string, bool)> ();
                var proved = await PolkitHelper.AuthenticateAsync (stream, "root", "cookie-1", (prompt, echo) => {
                    prompts.Add ((prompt, echo));
                    return Task.FromResult<string?> (password);
                }, told.Add, cancel);

                Assert.Equal (right, proved);
                Assert.Equal (["root", "cookie-1", password], await helper);
                Assert.Equal (["Touch the \"reader\"\n"], told);
                Assert.Equal ([("Mot de passe\u00a0: ", false)], prompts);
            } finally {
                File.Delete (path);
            }
        }
    }
}
