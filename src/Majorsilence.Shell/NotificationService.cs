using Tmds.DBus.Protocol;

namespace Majorsilence.Shell
{
    /// <summary>Something a program wants the person to hear of.</summary>
    /// <param name="Id">By which its sender can replace or withdraw it.</param>
    /// <param name="Actions">What can be done about it: a key for the sender and a label to show.</param>
    /// <param name="Expires">How long it is shown; null until it is dismissed.</param>
    internal sealed record Notification (
        uint Id, string App, string Summary, string Body, IReadOnlyList<(string Key, string Label)> Actions,
        bool Critical, TimeSpan? Expires);

    /// <summary>Why a notification is gone, as the sender is told.</summary>
    internal enum NotificationClosed : uint { Expired = 1, Dismissed = 2, Withdrawn = 3 }

    /// <summary>
    /// <c>org.freedesktop.Notifications</c> on the session bus. What it hears is raised on a thread of the
    /// bus's; what to show of it is for the listener.
    /// </summary>
    internal sealed class NotificationService : IPathMethodHandler, IDisposable
    {
        public const string BusName = "org.freedesktop.Notifications";
        private const string Interface = "org.freedesktop.Notifications";
        // Bounds on what a sender can have us keep and draw.
        private const int MaxTitle = 200, MaxBody = 500, MaxActions = 3;
        private static readonly TimeSpan Usual = TimeSpan.FromSeconds (6), Longest = TimeSpan.FromMinutes (1);

        private static readonly string[] Capabilities = ["body", "actions"];

        private readonly DBusConnection _connection;
        private uint _last;

        private NotificationService (DBusConnection connection) => _connection = connection;

        public event Action<Notification>? Posted;

        public event Action<uint>? Withdrawn;

        public string Path => "/org/freedesktop/Notifications";

        public bool HandlesChildPaths => false;

        /// <summary>
        /// Takes on the notifications of the bus at <paramref name="address"/>. Null if something else has
        /// them already, or there is no bus to be had.
        /// </summary>
        public static NotificationService? TryStart (string? address)
        {
            if (string.IsNullOrEmpty (address))
                return null;

            var connection = new DBusConnection (address);
            try {
                var service = new NotificationService (connection);
                return Task.Run (async () => {
                    await connection.ConnectAsync ();
                    connection.AddMethodHandler (service);
                    return await connection.TryRequestNameAsync (BusName, RequestNameOptions.None);
                }).WaitAsync (TimeSpan.FromSeconds (5)).GetAwaiter ().GetResult () ? service : Give (connection);
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"No notifications: {ex.Message}");
                return Give (connection);
            }

            static NotificationService? Give (DBusConnection connection)
            {
                connection.Dispose ();
                return null;
            }
        }

        /// <summary>Tells the sender that one of its notifications is gone.</summary>
        public void Closed (uint id, NotificationClosed reason)
        {
            using var writer = _connection.GetMessageWriter ();
            writer.WriteSignalHeader (null, Path, Interface, "NotificationClosed", "uu");
            writer.WriteUInt32 (id);
            writer.WriteUInt32 ((uint) reason);
            _connection.TrySendMessage (writer.CreateMessage ());
        }

        /// <summary>Tells the sender that the person chose one of its actions.</summary>
        public void Invoked (uint id, string action)
        {
            using var writer = _connection.GetMessageWriter ();
            writer.WriteSignalHeader (null, Path, Interface, "ActionInvoked", "us");
            writer.WriteUInt32 (id);
            writer.WriteString (action);
            _connection.TrySendMessage (writer.CreateMessage ());
        }

        public ValueTask HandleMethodAsync (MethodContext context)
        {
            switch (context.Request.MemberAsString) {
                case "Notify" when context.Request.SignatureAsString == "susssasa{sv}i": {
                    var notification = Read (context.Request.GetBodyReader ());
                    Posted?.Invoke (notification);
                    using var reply = context.CreateReplyWriter ("u");
                    reply.WriteUInt32 (notification.Id);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "CloseNotification" when context.Request.SignatureAsString == "u": {
                    var reader = context.Request.GetBodyReader ();
                    Withdrawn?.Invoke (reader.ReadUInt32 ());
                    using var reply = context.CreateReplyWriter (null);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetCapabilities": {
                    using var reply = context.CreateReplyWriter ("as");
                    reply.WriteArray (Capabilities);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetServerInformation": {
                    using var reply = context.CreateReplyWriter ("ssss");
                    reply.WriteString ("Majorsilence");
                    reply.WriteString ("Majorsilence");
                    reply.WriteString ("1.0");
                    reply.WriteString ("1.2");
                    context.Reply (reply.CreateMessage ());
                    break;
                }
            }

            // Anything else is answered by the connection as unknown.
            return default;
        }

        public void Dispose () => _connection.Dispose ();

        private Notification Read (Reader reader)
        {
            var app = reader.ReadString ();
            var replaces = reader.ReadUInt32 ();
            reader.ReadString ();   // An icon, which is not shown.
            var summary = reader.ReadString ();
            var body = reader.ReadString ();
            var actions = reader.ReadArrayOfString ();
            var hints = reader.ReadDictionaryOfStringToVariantValue ();
            var timeout = reader.ReadInt32 ();

            var critical = hints.TryGetValue ("urgency", out var urgency) && urgency.Type == VariantValueType.Byte && urgency.GetByte () == 2;
            var id = replaces != 0 ? replaces : Interlocked.Increment (ref _last);
            var offered = new List<(string, string)> ();
            for (var i = 0; i + 1 < actions.Length && offered.Count < MaxActions; i += 2)
                offered.Add ((actions[i], Plain (actions[i + 1], MaxTitle)));

            // 0 is never, and -1 leaves it to us. What matters most stays until it has been seen.
            TimeSpan? expires = timeout == 0 || (critical && timeout < 0) ? null
                : timeout < 0 ? Usual : TimeSpan.FromMilliseconds (Math.Min (timeout, Longest.TotalMilliseconds));
            return new Notification (id, Plain (app, MaxTitle), Plain (summary, MaxTitle), Plain (body, MaxBody), offered, critical, expires);
        }

        // Some senders mark up their text whether or not they are asked to.
        internal static string Plain (string text, int longest)
        {
            var plain = System.Net.WebUtility.HtmlDecode (System.Text.RegularExpressions.Regex.Replace (text, "</?[a-zA-Z][^<>]*>", string.Empty)).Trim ();
            return plain.Length <= longest ? plain : string.Concat (plain.AsSpan (0, longest), "…");
        }
    }
}
