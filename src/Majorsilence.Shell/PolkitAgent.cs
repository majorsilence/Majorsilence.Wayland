using System.Globalization;
using Tmds.DBus.Protocol;

namespace Majorsilence.Shell
{
    /// <summary>What polkit wants proved before it lets something be done.</summary>
    /// <param name="Message">What is to be done, in words for the person.</param>
    /// <param name="User">Whose password will do.</param>
    internal sealed record Authorization (string Action, string Message, string User, string Cookie);

    /// <summary>
    /// The session's <c>org.freedesktop.PolicyKit1.AuthenticationAgent</c>: without one, anything that needs an
    /// administrator's password is just refused.
    /// </summary>
    internal sealed class PolkitAgent : IPathMethodHandler, IDisposable
    {
        private const string Authority = "org.freedesktop.PolicyKit1";
        private const string AuthorityPath = "/org/freedesktop/PolicyKit1/Authority";
        private const string Interface = "org.freedesktop.PolicyKit1.AuthenticationAgent";
        private const string Cancelled = "org.freedesktop.PolicyKit1.Error.Cancelled";
        private const string Failed = "org.freedesktop.PolicyKit1.Error.Failed";

        private readonly DBusConnection _connection;
        private readonly Func<Authorization, CancellationToken, Task<bool>> _prove;
        private readonly Dictionary<string, CancellationTokenSource> _asking = new ();
        // One question on the screen at a time.
        private readonly SemaphoreSlim _turn = new (1, 1);
        private string _polkit = string.Empty;

        private PolkitAgent (DBusConnection connection, Func<Authorization, CancellationToken, Task<bool>> prove)
            => (_connection, _prove) = (connection, prove);

        public string Path => "/com/majorsilence/PolicyKit/AuthenticationAgent";

        public bool HandlesChildPaths => false;

        /// <summary>
        /// Takes on the questions of the login session <paramref name="session"/>. <paramref name="prove"/> asks
        /// the person, on any thread, and is true once polkit has been satisfied. Null if there is no polkit, or
        /// the session already has someone asking.
        /// </summary>
        public static PolkitAgent? TryStart (string? address, string? session,
            Func<Authorization, CancellationToken, Task<bool>> prove)
        {
            if (string.IsNullOrEmpty (address) || string.IsNullOrEmpty (session))
                return null;

            var connection = new DBusConnection (address);
            try {
                var agent = new PolkitAgent (connection, prove);
                Task.Run (async () => {
                    await connection.ConnectAsync ();
                    connection.AddMethodHandler (agent);
                    // Only polkit may have the person asked for a password.
                    agent._polkit = await connection.CallMethodAsync (OwnerOfAuthority (connection),
                        static (Message m, object? _) => m.GetBodyReader ().ReadString (), null);
                    await connection.CallMethodAsync (Register (connection, session, agent.Path));
                }).WaitAsync (TimeSpan.FromSeconds (5)).GetAwaiter ().GetResult ();
                return agent;
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"No password prompts for administration: {ex.Message}");
                connection.Dispose ();
                return null;
            }
        }

        public ValueTask HandleMethodAsync (MethodContext context)
        {
            var request = context.Request;
            if (request.InterfaceAsString != Interface)
                return default;

            if (request.SenderAsString != _polkit) {
                context.ReplyError (Failed, "Only polkit may ask.");
                return default;
            }

            switch (request.MemberAsString) {
                case "BeginAuthentication" when request.SignatureAsString == "sssa{ss}sa(sa{sv})": {
                    var asked = Read (request.GetBodyReader ());
                    if (asked is null) {
                        context.ReplyError (Failed, "There is nobody here whose password would do.");
                        break;
                    }

                    var cancel = new CancellationTokenSource ();
                    lock (_asking)
                        _asking[asked.Cookie] = cancel;
                    // Answered when the person has: other calls, a cancellation among them, come first.
                    context.DisposesAsynchronously = true;
                    _ = Ask (context, asked, cancel);
                    break;
                }
                case "CancelAuthentication" when request.SignatureAsString == "s": {
                    var cookie = request.GetBodyReader ().ReadString ();
                    lock (_asking)
                        _asking.GetValueOrDefault (cookie)?.Cancel ();
                    using var reply = context.CreateReplyWriter (null);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
            }

            return default;
        }

        public void Dispose ()
        {
            lock (_asking)
                foreach (var cancel in _asking.Values)
                    cancel.Cancel ();
            _connection.Dispose ();
        }

        private async Task Ask (MethodContext context, Authorization asked, CancellationTokenSource cancel)
        {
            var proved = false;
            var turn = false;
            try {
                await _turn.WaitAsync (cancel.Token);
                turn = true;
                proved = await _prove (asked, cancel.Token);
            } catch (OperationCanceledException) {
            } catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException) {
                Console.Error.WriteLine ($"Could not check the password: {ex.Message}");
            } finally {
                if (turn)
                    _turn.Release ();
                lock (_asking)
                    _asking.Remove (asked.Cookie);
                cancel.Dispose ();
            }

            using (context) {
                if (!proved) {
                    context.ReplyError (Cancelled, "Nobody proved who they were.");
                    return;
                }

                using var reply = context.CreateReplyWriter (null);
                context.Reply (reply.CreateMessage ());
            }
        }

        private static Authorization? Read (Reader reader)
        {
            var action = reader.ReadString ();
            var message = reader.ReadString ();
            reader.ReadString ();   // An icon.
            var details = reader.ReadArrayStart (DBusType.Struct);
            while (reader.HasNext (details)) {
                reader.AlignStruct ();
                reader.ReadString ();
                reader.ReadString ();
            }

            var cookie = reader.ReadString ();
            var users = new List<uint> ();
            var identities = reader.ReadArrayStart (DBusType.Struct);
            while (reader.HasNext (identities)) {
                reader.AlignStruct ();
                var kind = reader.ReadString ();
                var about = reader.ReadDictionaryOfStringToVariantValue ();
                if (kind == "unix-user" && about.TryGetValue ("uid", out var uid) && uid.Type == VariantValueType.UInt32)
                    users.Add (uid.GetUInt32 ());
            }

            // The person at the screen if theirs will do, otherwise the first whose would.
            var names = Accounts ();
            var chosen = users.Select (u => names.GetValueOrDefault (u)).OfType<string> ().ToArray ();
            var user = chosen.Contains (Environment.UserName) ? Environment.UserName : chosen.FirstOrDefault ();
            return user is null ? null : new Authorization (action, NotificationService.Plain (message, 300), user, cookie);
        }

        private static Dictionary<uint, string> Accounts ()
        {
            var names = new Dictionary<uint, string> ();
            try {
                foreach (var line in File.ReadLines ("/etc/passwd"))
                    if (line.Split (':') is [var name, _, var number, ..]
                        && uint.TryParse (number, NumberStyles.None, CultureInfo.InvariantCulture, out var uid))
                        names.TryAdd (uid, name);
            } catch (IOException) {
            }

            return names;
        }

        private static MessageBuffer OwnerOfAuthority (DBusConnection connection)
        {
            // Asked for by name first, or a polkit not yet running would have no owner to tell of.
            using var writer = connection.GetMessageWriter ();
            writer.WriteMethodCallHeader ("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetNameOwner", "s");
            writer.WriteString (Authority);
            return writer.CreateMessage ();
        }

        private static MessageBuffer Register (DBusConnection connection, string session, string path)
        {
            using var writer = connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Authority, AuthorityPath, Authority + ".Authority", "RegisterAuthenticationAgent", "(sa{sv})ss");
            writer.WriteStructureStart ();
            writer.WriteString ("unix-session");
            var about = writer.WriteDictionaryStart ();
            writer.WriteDictionaryEntryStart ();
            writer.WriteString ("session-id");
            writer.WriteVariantString (session);
            writer.WriteDictionaryEnd (about);
            writer.WriteString (CultureInfo.CurrentUICulture.Name is { Length: > 0 } name ? name.Replace ('-', '_') + ".UTF-8" : "C.UTF-8");
            writer.WriteString (path);
            return writer.CreateMessage ();
        }
    }
}
