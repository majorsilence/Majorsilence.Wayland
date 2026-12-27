using Tmds.DBus.Protocol;

namespace Majorsilence.Shell
{
    /// <summary>
    /// The drives that can be unplugged, by way of UDisks: each is mounted when it appears and has an icon on
    /// the panel, to open it or to eject it.
    /// </summary>
    internal sealed class DriveService : ITray, IDisposable
    {
        private const string Service = "org.freedesktop.UDisks2";
        private const string BlockName = Service + ".Block", FilesystemName = Service + ".Filesystem", DriveName = Service + ".Drive";
        private const int Open = 1, Eject = 2;

        private sealed record Volume (string Block, string Drive, string Label, string? Mounted);

        private readonly DBusConnection _connection;
        private readonly Action<string> _open;
        private readonly Action<string, string> _say;
        private readonly SemaphoreSlim _looking = new (1, 1);
        // Those already met: one that is unmounted on purpose is not mounted again behind the person's back.
        private readonly HashSet<string> _seen = new ();
        private volatile Volume[] _volumes = [];
        private volatile TrayItem[] _items = [];
        private SkiaSharp.SKBitmap? _picture;

        private DriveService (DBusConnection connection, Action<string> open, Action<string, string> say)
            => (_connection, _open, _say) = (connection, open, say);

        public IReadOnlyList<TrayItem> Items => _items;

        public event Action? Changed;

        /// <summary>
        /// Watches the drives. <paramref name="open"/> shows a folder to the person and <paramref name="say"/>
        /// tells them something, both from any thread. Null where there is no UDisks to ask.
        /// </summary>
        public static DriveService? TryStart (string? address, Action<string> open, Action<string, string> say)
        {
            if (string.IsNullOrEmpty (address))
                return null;

            var connection = new DBusConnection (address);
            try {
                var service = new DriveService (connection, open, say);
                Task.Run (async () => {
                    await connection.ConnectAsync ();
                    // Whatever it says has changed, the whole is looked at again: drives come and go seldom.
                    await connection.AddMatchAsync (new MatchRule { Type = MessageType.Signal, Sender = Service },
                        static (Message m, object? _) => 0,
                        heard => {
                            if (heard.HasValue)
                                _ = service.LookAsync ();
                        }, emitOnCapturedContext: false, ObserverFlags.None);
                    await service.LookAsync ();
                }).WaitAsync (TimeSpan.FromSeconds (5)).GetAwaiter ().GetResult ();
                return service;
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"No removable drives on the panel: {ex.Message}");
                connection.Dispose ();
                return null;
            }
        }

        public async Task<bool> ActivateAsync (TrayItem item, bool secondary)
        {
            if (Find (item) is { } volume && await MountAsync (volume) is { } folder)
                _open (folder);
            return true;
        }

        public void ContextMenu (TrayItem item)
        {
        }

        public Task<IReadOnlyList<TrayEntry>> MenuAsync (TrayItem item, int parent)
            => Task.FromResult<IReadOnlyList<TrayEntry>> (
                [new (Open, TaskList.Verbatim ($"Open {item.Title}")), new (Eject, "Eject")]);

        public void Choose (TrayItem item, int id)
        {
            if (id == Open)
                _ = ActivateAsync (item, false);
            else if (id == Eject && Find (item) is { } volume)
                _ = EjectAsync (volume);
        }

        public Task QuitAsync (TrayItem item, bool force) => Task.CompletedTask;

        public void Dispose ()
        {
            _connection.Dispose ();
            _picture?.Dispose ();
        }

        private Volume? Find (TrayItem item) => _volumes.FirstOrDefault (v => Key (v) == item.Key);

        private static string Key (Volume volume) => "drive:" + volume.Block;

        // Null, having said why, if it cannot be.
        private async Task<string?> MountAsync (Volume volume)
        {
            if (volume.Mounted is not null)
                return volume.Mounted;

            try {
                return await _connection.CallMethodAsync (Call (volume.Block, FilesystemName, "Mount"),
                    static (Message m, object? _) => m.GetBodyReader ().ReadString (), null);
            } catch (DBusExceptionBase ex) {
                _say ($"Could not open {volume.Label}", ex.Message);
                return null;
            }
        }

        private async Task EjectAsync (Volume volume)
        {
            try {
                // All of the drive's, or it is not safe to pull out.
                foreach (var other in _volumes.Where (v => v.Drive == volume.Drive && v.Mounted is not null))
                    await _connection.CallMethodAsync (Call (other.Block, FilesystemName, "Unmount"));
            } catch (DBusExceptionBase ex) {
                _say ($"{volume.Label} is still in use", ex.Message);
                return;
            }

            try {
                await _connection.CallMethodAsync (Call (volume.Drive, DriveName, "PowerOff"));
            } catch (DBusExceptionBase) {
                // A card reader has nothing to switch off; a disc is pushed out instead, where it can be.
                try {
                    await _connection.CallMethodAsync (Call (volume.Drive, DriveName, "Eject"));
                } catch (DBusExceptionBase) {
                }
            }

            _say ($"{volume.Label} can be unplugged", string.Empty);
        }

        private MessageBuffer Call (string path, string interfaceName, string member)
        {
            using var writer = _connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Service, path, interfaceName, member, "a{sv}");
            writer.WriteDictionaryEnd (writer.WriteDictionaryStart ());
            return writer.CreateMessage ();
        }

        private async Task LookAsync ()
        {
            await _looking.WaitAsync ();
            try {
                MessageBuffer All ()
                {
                    using var writer = _connection.GetMessageWriter ();
                    writer.WriteMethodCallHeader (Service, "/org/freedesktop/UDisks2", "org.freedesktop.DBus.ObjectManager", "GetManagedObjects");
                    return writer.CreateMessage ();
                }

                var found = await _connection.CallMethodAsync (All (), static (Message m, object? _) => Read (m), null);
                _seen.IntersectWith (found.Select (v => v.Block));
                for (var i = 0; i < found.Length; i++) {
                    if (!_seen.Add (found[i].Block))
                        continue;

                    if (await MountAsync (found[i]) is { } folder)
                        found[i] = found[i] with { Mounted = folder };
                }

                if (found.SequenceEqual (_volumes))
                    return;

                _volumes = found;
                _picture ??= IconTheme.Find ("drive-removable-media", string.Empty) is { } path ? IconPictures.Load (path) : null;
                var items = found.Select (v => new TrayItem (Key (v), v.Label, _picture, MenuIsAll: false, Menu: "drive", Quits: false)).ToArray ();
                if (!items.SequenceEqual (_items)) {
                    _items = items;
                    Changed?.Invoke ();
                }
            } catch (Exception ex) when (ex is DBusExceptionBase) {
                Console.Error.WriteLine ($"The drives could not be read: {ex.Message}");
            } finally {
                _looking.Release ();
            }
        }

        // The file systems on drives that come out, and that UDisks does not say to leave alone.
        private static Volume[] Read (Message message)
        {
            var objects = new Dictionary<string, Dictionary<string, Dictionary<string, VariantValue>>> ();
            var reader = message.GetBodyReader ();
            var all = reader.ReadDictionaryStart ();
            while (reader.HasNext (all)) {
                reader.AlignStruct ();
                var path = reader.ReadObjectPathAsString ();
                var interfaces = objects[path] = new ();
                var list = reader.ReadDictionaryStart ();
                while (reader.HasNext (list)) {
                    reader.AlignStruct ();
                    var name = reader.ReadString ();
                    interfaces[name] = reader.ReadDictionaryOfStringToVariantValue ();
                }
            }

            var volumes = new List<Volume> ();
            foreach (var (path, interfaces) in objects.OrderBy (o => o.Key, StringComparer.Ordinal)) {
                if (!interfaces.TryGetValue (BlockName, out var block) || !interfaces.TryGetValue (FilesystemName, out var filesystem)
                    || Flag (block, "HintIgnore") || Flag (block, "HintSystem")
                    || !block.TryGetValue ("Drive", out var at) || at.Type != VariantValueType.ObjectPath
                    || !objects.TryGetValue (at.GetObjectPathAsString (), out var holder) || !holder.TryGetValue (DriveName, out var drive)
                    || !(Flag (drive, "Removable") || Flag (drive, "MediaRemovable") || Text (drive, "ConnectionBus") is "usb" or "sdio"))
                    continue;

                var label = Text (block, "IdLabel") is { Length: > 0 } given ? given
                    : $"{Text (drive, "Vendor")} {Text (drive, "Model")}".Trim () is { Length: > 0 } model ? model : "Drive";
                string? mounted = null;
                if (filesystem.TryGetValue ("MountPoints", out var points) && points.Type == VariantValueType.Array && points.Count > 0)
                    // Bytes, with a nothing to end them.
                    mounted = System.Text.Encoding.UTF8.GetString (points.GetItem (0).GetArray<byte> ()).TrimEnd ('\0');
                volumes.Add (new Volume (path, at.GetObjectPathAsString (), NotificationService.Plain (label, 60), mounted));
            }

            return volumes.ToArray ();
        }

        private static bool Flag (Dictionary<string, VariantValue> values, string name)
            => values.TryGetValue (name, out var v) && v.Type == VariantValueType.Bool && v.GetBool ();

        private static string Text (Dictionary<string, VariantValue> values, string name)
            => values.TryGetValue (name, out var v) && v.Type == VariantValueType.String ? v.GetString () : string.Empty;
    }
}
