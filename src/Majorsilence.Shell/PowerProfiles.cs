using Tmds.DBus.Protocol;

namespace Majorsilence.Shell
{
    /// <summary>The ways the machine can balance speed against battery.</summary>
    internal interface IPowerProfiles
    {
        /// <summary>By the daemon's names: "power-saver", "balanced", "performance".</summary>
        IReadOnlyList<string> Available { get; }

        string Active { get; }

        void Use (string profile);

        /// <summary>Raised, on any thread, when <see cref="Active"/> changes.</summary>
        event Action? Changed;
    }

    /// <summary>power-profiles-daemon on the system bus.</summary>
    internal sealed class PowerProfiles : IPowerProfiles, IDisposable
    {
        private const string Service = "net.hadess.PowerProfiles", ObjectPath = "/net/hadess/PowerProfiles";
        private const string Properties = "org.freedesktop.DBus.Properties";

        private readonly DBusConnection _connection;

        private PowerProfiles (DBusConnection connection) => _connection = connection;

        public IReadOnlyList<string> Available { get; private set; } = [];

        public string Active { get; private set; } = string.Empty;

        public event Action? Changed;

        /// <summary>Null where there is no daemon to ask.</summary>
        public static PowerProfiles? TryStart (string? address)
        {
            if (string.IsNullOrEmpty (address))
                return null;

            var connection = new DBusConnection (address);
            try {
                var profiles = new PowerProfiles (connection);
                Task.Run (async () => {
                    await connection.ConnectAsync ();
                    await connection.AddMatchAsync (
                        new MatchRule { Type = MessageType.Signal, Sender = Service, Path = ObjectPath, Member = "PropertiesChanged" },
                        static (Message m, object? _) => 0,
                        heard => {
                            if (heard.HasValue)
                                _ = profiles.LookAsync ();
                        }, emitOnCapturedContext: false, ObserverFlags.None);
                    await profiles.LookAsync ();
                }).WaitAsync (TimeSpan.FromSeconds (5)).GetAwaiter ().GetResult ();
                if (profiles.Available.Count > 0)
                    return profiles;
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"No power modes: {ex.Message}");
            }

            connection.Dispose ();
            return null;
        }

        public void Use (string profile)
        {
            // Said now, and put right by the daemon's word if it will not have it.
            Active = profile;
            _ = SetAsync (profile);
        }

        public void Dispose () => _connection.Dispose ();

        private async Task SetAsync (string profile)
        {
            MessageBuffer Set ()
            {
                using var writer = _connection.GetMessageWriter ();
                writer.WriteMethodCallHeader (Service, ObjectPath, Properties, "Set", "ssv");
                writer.WriteString (Service);
                writer.WriteString ("ActiveProfile");
                writer.WriteVariantString (profile);
                return writer.CreateMessage ();
            }

            try {
                await _connection.CallMethodAsync (Set ());
            } catch (DBusExceptionBase ex) {
                Console.Error.WriteLine ($"The power mode could not be changed: {ex.Message}");
                await LookAsync ();
            }
        }

        private async Task LookAsync ()
        {
            MessageBuffer All ()
            {
                using var writer = _connection.GetMessageWriter ();
                writer.WriteMethodCallHeader (Service, ObjectPath, Properties, "GetAll", "s");
                writer.WriteString (Service);
                return writer.CreateMessage ();
            }

            try {
                var (available, active) = await _connection.CallMethodAsync (All (), static (Message m, object? _) => {
                    var values = m.GetBodyReader ().ReadDictionaryOfStringToVariantValue ();
                    var names = new List<string> ();
                    if (values.TryGetValue ("Profiles", out var profiles))
                        for (var i = 0; i < profiles.Count; i++)
                            if (profiles.GetItem (i).GetDictionary<string, VariantValue> ().TryGetValue ("Profile", out var name))
                                names.Add (name.GetString ());
                    return (names.ToArray (), values.TryGetValue ("ActiveProfile", out var chosen) ? chosen.GetString () : string.Empty);
                }, null);
                (Available, Active) = (available, active);
                Changed?.Invoke ();
            } catch (DBusExceptionBase ex) {
                Console.Error.WriteLine ($"The power modes could not be read: {ex.Message}");
            }
        }
    }
}
