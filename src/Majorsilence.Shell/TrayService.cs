using SkiaSharp;
using Tmds.DBus.Protocol;

namespace Majorsilence.Shell
{
    /// <summary>
    /// Tray icons on the session bus: <c>org.kde.StatusNotifierWatcher</c>, where programs register them, and
    /// their menus, which are read over <c>com.canonical.dbusmenu</c>. What it hears, it hears on the bus's threads.
    /// </summary>
    internal sealed class TrayService : ITray, IPathMethodHandler, IDisposable
    {
        public const string BusName = "org.kde.StatusNotifierWatcher";
        private const string Watcher = "org.kde.StatusNotifierWatcher", WatcherPath = "/StatusNotifierWatcher";
        private const string ItemInterface = "org.kde.StatusNotifierItem", MenuInterface = "com.canonical.dbusmenu";
        private const string Properties = "org.freedesktop.DBus.Properties";
        // Bounds on what a program can have us keep and draw.
        private const int MaxItems = 24, MaxEntries = 40, MaxLabel = 80, MaxSide = 512;
        private static readonly string[] NoNames = [];
        private static readonly string[] WatcherProperties = ["RegisteredStatusNotifierItems", "IsStatusNotifierHostRegistered", "ProtocolVersion"];
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds (5);

        private readonly DBusConnection _connection;
        private readonly object _gate = new ();
        private readonly List<Registered> _registered = new ();
        private IReadOnlyList<TrayItem> _items = [];

        private TrayService (DBusConnection connection) => _connection = connection;

        public event Action? Changed;

        public IReadOnlyList<TrayItem> Items {
            get {
                lock (_gate)
                    return _items;
            }
        }

        public string Path => WatcherPath;

        public bool HandlesChildPaths => false;

        /// <summary>
        /// Takes on the tray of the bus at <paramref name="address"/>. Null if something else has it already, or
        /// there is no bus to be had.
        /// </summary>
        public static TrayService? TryStart (string? address)
        {
            if (string.IsNullOrEmpty (address))
                return null;

            var connection = new DBusConnection (address);
            try {
                var service = new TrayService (connection);
                if (Task.Run (service.StartAsync).WaitAsync (Patience).GetAwaiter ().GetResult ())
                    return service;
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"No tray icons: {ex.Message}");
            }

            connection.Dispose ();
            return null;
        }

        public void Dispose () => _connection.Dispose ();

        private async Task<bool> StartAsync ()
        {
            await _connection.ConnectAsync ();
            _connection.AddMethodHandler (this);
            // A program going takes its icons with it.
            await _connection.AddMatchAsync (
                new MatchRule { Type = MessageType.Signal, Sender = "org.freedesktop.DBus", Interface = "org.freedesktop.DBus", Member = "NameOwnerChanged" },
                static (Message m, object? _) => {
                    var reader = m.GetBodyReader ();
                    return (Name: reader.ReadString (), Old: reader.ReadString (), New: reader.ReadString ());
                },
                heard => {
                    if (heard.HasValue && heard.Value.New.Length == 0)
                        Gone (heard.Value.Name);
                }, emitOnCapturedContext: false, ObserverFlags.None);
            // NewIcon, NewStatus and the rest all mean: ask again.
            await _connection.AddMatchAsync (
                new MatchRule { Type = MessageType.Signal, Interface = ItemInterface },
                static (Message m, object? _) => (Sender: m.SenderAsString ?? string.Empty, Path: m.PathAsString ?? string.Empty),
                heard => {
                    if (!heard.HasValue)
                        return;
                    Registered? item;
                    lock (_gate)
                        item = _registered.FirstOrDefault (r => r.Owner == heard.Value.Sender && r.Path == heard.Value.Path);
                    if (item is not null)
                        _ = RefreshAsync (item);
                }, emitOnCapturedContext: false, ObserverFlags.None);
            return await _connection.TryRequestNameAsync (BusName, RequestNameOptions.None);
        }

        public ValueTask HandleMethodAsync (MethodContext context)
        {
            var request = context.Request;
            if (context.IsDBusIntrospectRequest) {
                context.ReplyIntrospectXml ([Introspection]);
                return default;
            }

            switch (request.InterfaceAsString, request.MemberAsString) {
                case (Watcher, "RegisterStatusNotifierItem") when request.SignatureAsString == "s": {
                    var given = request.GetBodyReader ().ReadString ();
                    var sender = request.SenderAsString!;
                    using (var reply = context.CreateReplyWriter (null))
                        context.Reply (reply.CreateMessage ());
                    // Either the item's name on the bus, or just where it is on the sender's.
                    var (name, path) = given.StartsWith ('/') ? (sender, given) : (given, "/StatusNotifierItem");
                    _ = RegisterAsync (name, sender, path);
                    break;
                }
                case (Watcher, "RegisterStatusNotifierHost"): {
                    using var reply = context.CreateReplyWriter (null);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case (Properties, "Get") when request.SignatureAsString == "ss": {
                    var reader = request.GetBodyReader ();
                    reader.ReadString ();
                    if (Property (reader.ReadString ()) is { } value) {
                        using var reply = context.CreateReplyWriter ("v");
                        reply.WriteVariant (value);
                        context.Reply (reply.CreateMessage ());
                    }

                    break;
                }
                case (Properties, "GetAll"): {
                    using var reply = context.CreateReplyWriter ("a{sv}");
                    reply.WriteDictionary (WatcherProperties
                        .Select (n => KeyValuePair.Create (n, Property (n)!.Value)).ToArray ());
                    context.Reply (reply.CreateMessage ());
                    break;
                }
            }

            return default;
        }

        private VariantValue? Property (string name)
        {
            switch (name) {
                case "RegisteredStatusNotifierItems":
                    lock (_gate)
                        return VariantValue.Array (_registered.Select (r => r.Name + r.Path).ToArray ());
                case "IsStatusNotifierHostRegistered":
                    return VariantValue.Bool (true);
                case "ProtocolVersion":
                    return VariantValue.Int32 (0);
                default:
                    return null;
            }
        }

        private static readonly ReadOnlyMemory<byte> Introspection = """
            <interface name="org.kde.StatusNotifierWatcher">
              <method name="RegisterStatusNotifierItem"><arg type="s" direction="in"/></method>
              <method name="RegisterStatusNotifierHost"><arg type="s" direction="in"/></method>
              <property name="RegisteredStatusNotifierItems" type="as" access="read"/>
              <property name="IsStatusNotifierHostRegistered" type="b" access="read"/>
              <property name="ProtocolVersion" type="i" access="read"/>
              <signal name="StatusNotifierItemRegistered"><arg type="s"/></signal>
              <signal name="StatusNotifierItemUnregistered"><arg type="s"/></signal>
              <signal name="StatusNotifierHostRegistered"/>
            </interface>
            """u8.ToArray ();

        private async Task RegisterAsync (string name, string sender, string path)
        {
            try {
                var owner = sender;
                if (name != sender) {
                    owner = await _connection.CallMethodAsync (
                        Call ("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetNameOwner", name), static (Message m, object? _) => m.GetBodyReader ().ReadString (), null);
                }

                var item = new Registered (name, owner, path);
                lock (_gate) {
                    if (_registered.Count >= MaxItems || _registered.Any (r => r.Name == name && r.Path == path))
                        return;
                    _registered.Add (item);
                }

                Announce ("StatusNotifierItemRegistered", name + path);
                await RefreshAsync (item);
            } catch (DBusExceptionBase ex) {
                Console.Error.WriteLine ($"A tray icon could not be shown: {ex.Message}");
            }
        }

        private void Announce (string signal, string item)
        {
            using var writer = _connection.GetMessageWriter ();
            writer.WriteSignalHeader (null, WatcherPath, Watcher, signal, "s");
            writer.WriteString (item);
            _connection.TrySendMessage (writer.CreateMessage ());
        }

        private void Gone (string name)
        {
            Registered[] gone;
            lock (_gate) {
                gone = _registered.Where (r => r.Name == name || r.Owner == name).ToArray ();
                foreach (var item in gone)
                    _registered.Remove (item);
            }

            foreach (var item in gone)
                Announce ("StatusNotifierItemUnregistered", item.Name + item.Path);
            if (gone.Length > 0)
                Publish ();
        }

        private async Task RefreshAsync (Registered item)
        {
            try {
                var values = await _connection.CallMethodAsync (Call (item.Name, item.Path, Properties, "GetAll", ItemInterface),
                    static (Message m, object? _) => m.GetBodyReader ().ReadDictionaryOfStringToVariantValue (), null);
                item.Shown = Read (item, values);
            } catch (Exception ex) when (ex is DBusExceptionBase or InvalidOperationException or ArgumentException) {
                Console.Error.WriteLine ($"A tray icon could not be read: {ex.Message}");
                return;
            }

            Publish ();
        }

        // Null while it asks not to be seen.
        private static TrayItem? Read (Registered item, Dictionary<string, VariantValue> values)
        {
            string Text (string name) => values.TryGetValue (name, out var v) && v.Type == VariantValueType.String ? v.GetString () : string.Empty;

            var status = Text ("Status");
            if (status == "Passive")
                return null;

            var calling = status == "NeedsAttention";
            var icon = (calling ? Picture (values, Text ("AttentionIconName"), "AttentionIconPixmap", Text ("IconThemePath")) : null)
                ?? Picture (values, Text ("IconName"), "IconPixmap", Text ("IconThemePath"));
            var title = Text ("Title") is { Length: > 0 } given ? given : Text ("Id");
            var menu = values.TryGetValue ("Menu", out var at) && at.Type == VariantValueType.ObjectPath ? at.GetObjectPathAsString () : null;
            var only = values.TryGetValue ("ItemIsMenu", out var flag) && flag.Type == VariantValueType.Bool && flag.GetBool ();
            return new TrayItem (item.Name + item.Path, NotificationService.Plain (title, MaxLabel), icon,
                only, menu is null or "/NO_DBUSMENU" or "/" ? null : menu);
        }

        // By name where the themes have it, else the pixels sent: the size nearest above what is wanted.
        private static SKBitmap? Picture (Dictionary<string, VariantValue> values, string name, string pixmaps, string folder)
        {
            if (name.Length > 0 && IconTheme.Find (name, folder) is { } path && IconPictures.Load (path) is { } loaded)
                return loaded;

            if (!values.TryGetValue (pixmaps, out var all) || all.Type != VariantValueType.Array)
                return null;

            (int Width, int Height, byte[] Pixels)? best = null;
            for (var i = 0; i < all.Count; i++) {
                var one = all.GetItem (i);
                var (width, height) = (one.GetItem (0).GetInt32 (), one.GetItem (1).GetInt32 ());
                if (width is <= 0 or > MaxSide || height is <= 0 or > MaxSide)
                    continue;

                var pixels = one.GetItem (2).GetArray<byte> ();
                if (pixels.Length < width * height * 4)
                    continue;

                if (best is not { } so || (so.Width < IconTheme.Wanted ? width > so.Width : width >= IconTheme.Wanted && width < so.Width))
                    best = (width, height, pixels);
            }

            if (best is not { } chosen)
                return null;

            // Sent as ARGB, most significant byte first, and not multiplied by the alpha.
            var picture = new SKBitmap (new SKImageInfo (chosen.Width, chosen.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            for (var y = 0; y < chosen.Height; y++) {
                for (var x = 0; x < chosen.Width; x++) {
                    var at = (y * chosen.Width + x) * 4;
                    picture.SetPixel (x, y, new SKColor (chosen.Pixels[at + 1], chosen.Pixels[at + 2], chosen.Pixels[at + 3], chosen.Pixels[at]));
                }
            }

            return picture;
        }

        private void Publish ()
        {
            lock (_gate)
                _items = _registered.Where (r => r.Shown is not null).Select (r => r.Shown!).ToArray ();
            Changed?.Invoke ();
        }

        private Registered? Find (TrayItem item)
        {
            lock (_gate)
                return _registered.FirstOrDefault (r => r.Name + r.Path == item.Key);
        }

        private MessageBuffer Pointing (Registered to, string method)
        {
            using var writer = _connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (to.Name, to.Path, ItemInterface, method, "ii");
            // Where on the screen is nothing a Wayland client could make use of.
            writer.WriteInt32 (0);
            writer.WriteInt32 (0);
            return writer.CreateMessage ();
        }

        public async Task<bool> ActivateAsync (TrayItem item, bool secondary)
        {
            if (Find (item) is not { } to)
                return true;

            try {
                await _connection.CallMethodAsync (Pointing (to, secondary ? "SecondaryActivate" : "Activate")).WaitAsync (Patience);
                return true;
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                // Some only have a menu, and say so by not knowing the method.
                return false;
            }
        }

        public async Task QuitAsync (TrayItem item, bool force)
        {
            if (Find (item) is not { } from)
                return;

            try {
                var process = await _connection.CallMethodAsync (
                    Call ("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetConnectionUnixProcessID", from.Name),
                    static (Message m, object? _) => m.GetBodyReader ().ReadUInt32 (), null).WaitAsync (Patience);
                Processes.End ((int) process, force);
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"Could not quit {item.Title}: {ex.Message}");
            }
        }

        public void ContextMenu (TrayItem item)
        {
            if (Find (item) is { } to)
                _ = _connection.CallMethodAsync (Pointing (to, "ContextMenu")).ContinueWith (t => _ = t.Exception, TaskScheduler.Default);
        }

        public async Task<IReadOnlyList<TrayEntry>> MenuAsync (TrayItem item, int parent)
        {
            if (Find (item) is not { } from || item.Menu is not { } menu)
                return [];

            try {
                // Its chance to fill the menu in. Not all of them answer to it.
                try {
                    await _connection.CallMethodAsync (AboutToShow (from.Name, menu, parent)).WaitAsync (Patience);
                } catch (DBusExceptionBase) {
                }

                return await _connection.CallMethodAsync (GetLayout (from.Name, menu, parent), static (Message m, object? _) => (IReadOnlyList<TrayEntry>) Layout (m), null)
                    .WaitAsync (Patience);
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException or InvalidOperationException) {
                Console.Error.WriteLine ($"The menu of {item.Title} could not be read: {ex.Message}");
                return [];
            }
        }

        private MessageBuffer Call (string to, string path, string @interface, string method, string argument)
        {
            using var writer = _connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (to, path, @interface, method, "s");
            writer.WriteString (argument);
            return writer.CreateMessage ();
        }

        private MessageBuffer AboutToShow (string to, string menu, int parent)
        {
            using var writer = _connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (to, menu, MenuInterface, "AboutToShow", "i");
            writer.WriteInt32 (parent);
            return writer.CreateMessage ();
        }

        // The node's lines, one level of them.
        private MessageBuffer GetLayout (string to, string menu, int parent)
        {
            using var writer = _connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (to, menu, MenuInterface, "GetLayout", "iias");
            writer.WriteInt32 (parent);
            writer.WriteInt32 (1);
            writer.WriteArray (NoNames);
            return writer.CreateMessage ();
        }

        // u(ia{sv}av): the revision, and the node asked for with its children, each a variant of the same shape.
        private static List<TrayEntry> Layout (Message message)
        {
            var reader = message.GetBodyReader ();
            reader.ReadUInt32 ();
            reader.AlignStruct ();
            reader.ReadInt32 ();
            reader.ReadDictionaryOfStringToVariantValue ();
            var entries = new List<TrayEntry> ();
            foreach (var child in reader.ReadArrayOfVariantValue ()) {
                if (entries.Count >= MaxEntries)
                    break;

                var values = child.GetItem (1).GetDictionary<string, VariantValue> ();
                bool Is (string name, bool otherwise) => values.TryGetValue (name, out var v) && v.Type == VariantValueType.Bool ? v.GetBool () : otherwise;
                string Text (string name) => values.TryGetValue (name, out var v) && v.Type == VariantValueType.String ? v.GetString () : string.Empty;

                if (!Is ("visible", true))
                    continue;

                entries.Add (new TrayEntry (child.GetItem (0).GetInt32 (), Label (Text ("label")), Is ("enabled", true),
                    Separator: Text ("type") == "separator",
                    Checked: values.TryGetValue ("toggle-state", out var state) && state.Type == VariantValueType.Int32 && state.GetInt32 () == 1,
                    Submenu: Text ("children-display") == "submenu"));
            }

            return entries;
        }

        // An underscore marks the key that chooses the line; two are one underscore.
        internal static string Label (string marked)
        {
            var plain = marked.Replace ("__", "\u0001", StringComparison.Ordinal).Replace ("_", "", StringComparison.Ordinal).Replace ('\u0001', '_');
            return plain.Length <= MaxLabel ? plain : string.Concat (plain.AsSpan (0, MaxLabel), "…");
        }

        public void Choose (TrayItem item, int id)
        {
            if (Find (item) is not { } to || item.Menu is not { } menu)
                return;

            using var writer = _connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (to.Name, menu, MenuInterface, "Event", "isvu");
            writer.WriteInt32 (id);
            writer.WriteString ("clicked");
            writer.WriteVariantInt32 (0);
            writer.WriteUInt32 (0);
            _connection.TrySendMessage (writer.CreateMessage ());
        }

        private sealed class Registered (string name, string owner, string path)
        {
            public string Name { get; } = name;
            public string Owner { get; } = owner;
            public string Path { get; } = path;
            public TrayItem? Shown { get; set; }
        }
    }
}
