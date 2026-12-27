using Tmds.DBus.Protocol;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// <c>org.freedesktop.a11y.KeyboardMonitor</c> on the session bus, by which the screen reader Orca hears the
    /// keyboard: under Wayland no program can for itself. As GNOME does, it is offered only to whoever holds the
    /// name Orca takes.
    /// </summary>
    internal sealed class KeyMonitorService : IPathMethodHandler, IDisposable
    {
        public const string BusName = "org.freedesktop.a11y.Manager";
        public const string Interface = "org.freedesktop.a11y.KeyboardMonitor";
        public const string PointerInterface = "org.freedesktop.a11y.PointerLocator";
        public const string Reader = "org.gnome.Orca.KeyboardMonitor";

        private readonly DBusConnection _connection;
        private readonly KeyMonitor _keys;
        private volatile string? _reader;

        private KeyMonitorService (DBusConnection connection, KeyMonitor keys) => (_connection, _keys) = (connection, keys);

        public string Path => "/org/freedesktop/a11y/Manager";

        public bool HandlesChildPaths => false;

        /// <summary>Null where there is no session bus, or something else offers it already.</summary>
        public static KeyMonitorService? TryStart (string? address, KeyMonitor keys)
        {
            if (string.IsNullOrEmpty (address))
                return null;

            var connection = new DBusConnection (address);
            try {
                var service = new KeyMonitorService (connection, keys);
                var ours = Task.Run (async () => {
                    await connection.ConnectAsync ();
                    await service.FollowAsync ();
                    connection.AddMethodHandler (service);
                    return await connection.TryRequestNameAsync (BusName, RequestNameOptions.None);
                }).WaitAsync (TimeSpan.FromSeconds (5)).GetAwaiter ().GetResult ();
                if (ours) {
                    keys.Reported += service.Send;
                    keys.PointerMoved += service.SendMoved;
                    return service;
                }
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"Screen readers cannot hear the keyboard: {ex.Message}");
            }

            connection.Dispose ();
            return null;
        }

        public ValueTask HandleMethodAsync (MethodContext context)
        {
            var request = context.Request;
            var (member, signature) = (request.MemberAsString, request.SignatureAsString ?? string.Empty);
            if (request.InterfaceAsString == PointerInterface && member == "QueryPointer" && signature.Length == 0) {
                Locate (context);
                return default;
            }

            if (request.InterfaceAsString != Interface || (member == "SetKeyGrabs" ? signature != "aua(uu)" : signature.Length > 0)
                || member is not ("WatchKeyboard" or "UnwatchKeyboard" or "GrabKeyboard" or "UngrabKeyboard" or "SetKeyGrabs"))
                return default;

            var sender = request.SenderAsString!;
            if (sender != _reader) {
                context.ReplyError ("org.freedesktop.DBus.Error.AccessDenied", "Only the screen reader may hear the keyboard.");
                return default;
            }

            switch (member) {
                case "WatchKeyboard" or "UnwatchKeyboard":
                    _keys.Watch (sender, member == "WatchKeyboard");
                    break;
                case "GrabKeyboard" or "UngrabKeyboard":
                    _keys.Grab (sender, member == "GrabKeyboard");
                    break;
                default: {
                    var reader = request.GetBodyReader ();
                    var modifiers = reader.ReadArrayOfUInt32 ();
                    var keystrokes = new List<(uint, uint)> ();
                    var end = reader.ReadArrayStart (DBusType.Struct);
                    while (reader.HasNext (end)) {
                        reader.AlignStruct ();
                        keystrokes.Add ((reader.ReadUInt32 (), reader.ReadUInt32 ()));
                    }

                    _keys.Take (sender, modifiers, keystrokes);
                    break;
                }
            }

            using var reply = context.CreateReplyWriter (null);
            context.Reply (reply.CreateMessage ());
            return default;
        }

        public void Dispose ()
        {
            _keys.Reported -= Send;
            _keys.PointerMoved -= SendMoved;
            _connection.Dispose ();
        }

        // The window under the pointer, by its process, and where in it the pointer is.
        private void Locate (MethodContext context)
        {
            if (context.Request.SenderAsString != _reader) {
                context.ReplyError ("org.freedesktop.DBus.Error.AccessDenied", "Only the screen reader may follow the pointer.");
                return;
            }

            var (process, x, y) = _keys.Locate ();
            using var writer = context.CreateReplyWriter ("a{sv}dd");
            var about = writer.WriteDictionaryStart ();
            if (process > 0) {
                writer.WriteDictionaryEntryStart ();
                writer.WriteString ("pid");
                writer.WriteVariantInt32 (process);
            }

            writer.WriteDictionaryEnd (about);
            writer.WriteDouble (x);
            writer.WriteDouble (y);
            context.Reply (writer.CreateMessage ());
        }

        private void SendMoved ()
        {
            if (_reader is not { } reader)
                return;

            using var writer = _connection.GetMessageWriter ();
            writer.WriteSignalHeader (reader, Path, PointerInterface, "PointerPositionChanged");
            _connection.TrySendMessage (writer.CreateMessage ());
        }

        // Who holds the reader's name, and who has left the bus.
        private async Task FollowAsync ()
        {
            await _connection.WatchSignalAsync ("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "NameOwnerChanged",
                (Message message, object? _) => {
                    var reader = message.GetBodyReader ();
                    return (reader.ReadString (), reader.ReadString (), reader.ReadString ());
                },
                (Notification<(string Name, string Old, string New)> heard) => {
                    if (!heard.HasValue)
                        return;

                    var (name, old, now) = heard.Value;
                    if (name == Reader)
                        _reader = now.Length > 0 ? now : null;
                    // Gone from the bus: what it had asked for goes with it.
                    if (now.Length == 0 && name == old)
                        _keys.Remove (name);
                },
                ObserverFlags.EmitAll, emitOnCapturedContext: false);

            try {
                _reader = await _connection.CallMethodAsync (Ask (), (Message message, object? _) => message.GetBodyReader ().ReadString ());
            } catch (DBusErrorReplyException) {
                // Nobody has it yet.
            }

            MessageBuffer Ask ()
            {
                using var writer = _connection.GetMessageWriter ();
                writer.WriteMethodCallHeader ("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetNameOwner", "s");
                writer.WriteString (Reader);
                return writer.CreateMessage ();
            }
        }

        private void Send (string client, KeyReport key)
        {
            using var writer = _connection.GetMessageWriter ();
            writer.WriteSignalHeader (client, Path, Interface, "KeyEvent", "buuuq");
            writer.WriteBool (key.Released);
            writer.WriteUInt32 (key.State);
            writer.WriteUInt32 (key.Keysym);
            writer.WriteUInt32 (key.Unichar);
            writer.WriteUInt16 (key.Keycode);
            _connection.TrySendMessage (writer.CreateMessage ());
        }
    }
}
