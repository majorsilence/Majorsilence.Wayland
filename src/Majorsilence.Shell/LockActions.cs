using System.Diagnostics;
using Tmds.DBus.Protocol;

namespace Majorsilence.Shell
{
    /// <summary>
    /// What can be done at a locked screen without the password; what is null is not offered. Each answers with
    /// why it could not be done, or null when it was.
    /// </summary>
    internal sealed record LockActions (Func<Task<string?>>? SwitchUser = null, Func<Task<string?>>? ShutDown = null)
    {
        private const string Displays = "org.freedesktop.DisplayManager", Seat = "org.freedesktop.DisplayManager.Seat";
        private const string Logind = "org.freedesktop.login1", LogindPath = "/org/freedesktop/login1";
        private const string LogindManager = "org.freedesktop.login1.Manager";
        private const string LogindSession = "org.freedesktop.login1.Session", Properties = "org.freedesktop.DBus.Properties";
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds (5);
        // SDDM gives the login screen five seconds before it closes it and five to go, and answers nobody meanwhile.
        private static readonly TimeSpan Leaving = TimeSpan.FromSeconds (15);

        /// <summary>Asks the login screen's program and logind what they would do.</summary>
        /// <param name="address">The system bus.</param>
        /// <param name="seat">The login screen's name for this seat, from XDG_SEAT_PATH.</param>
        /// <param name="session">logind's name for this session, from XDG_SESSION_ID.</param>
        public static async Task<LockActions> FindAsync (string? address, string? seat, string? session = null)
        {
            if (string.IsNullOrEmpty (address))
                return new LockActions ();

            var path = string.IsNullOrEmpty (seat) ? "/org/freedesktop/DisplayManager/Seat0" : seat;
            var canSwitch = await Asked (address, c => c.CallMethodAsync (CanSwitch (c, path),
                static (Message m, object? _) => m.GetBodyReader ().ReadVariantValue ().GetBool (), null));
            // "challenge" is offered too: whether others are logged in may change while the screen is locked.
            var canShutDown = await Asked (address, c => c.CallMethodAsync (CanPowerOff (c),
                static (Message m, object? _) => m.GetBodyReader ().ReadString () is not ("na" or "no"), null));
            return new LockActions (
                canSwitch ? async () => {
                    await OldGreeterGone (address, session);
                    return await Do (address, c => ToGreeter (c, path), "The login screen could not be shown", Leaving);
                } : null,
                canShutDown ? () => Do (address, PowerOff, "Could not shut down", Patience) : null);
        }

        // The login screen this session was started from stays a few seconds longer. Asked for one in that time, SDDM
        // goes to that, and it closes, leaving nothing on the screen. One newer than this session is there to be used.
        private static async Task OldGreeterGone (string address, string? session)
        {
            if (string.IsNullOrEmpty (session))
                return;

            try {
                using var connection = new DBusConnection (address);
                await connection.ConnectAsync ().AsTask ().WaitAsync (Patience);
                var asked = Stopwatch.GetTimestamp ();
                while (Stopwatch.GetElapsedTime (asked) < Leaving && await OldGreeter (connection, session).WaitAsync (Patience))
                    await Task.Delay (250);
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException or InvalidOperationException) {
                // It is asked for all the same.
                Console.Error.WriteLine ($"Could not look for the last login screen: {ex.Message}");
            }
        }

        private static async Task<bool> OldGreeter (DBusConnection connection, string session)
        {
            var sessions = await connection.CallMethodAsync (ListSessions (connection), static (Message m, object? _) => {
                var found = new List<(string Id, string Path)> ();
                var body = m.GetBodyReader ();
                var end = body.ReadArrayStart (DBusType.Struct);
                while (body.HasNext (end)) {
                    body.AlignStruct ();
                    var id = body.ReadString ();
                    _ = (body.ReadUInt32 (), body.ReadString (), body.ReadString ());
                    found.Add ((id, body.ReadObjectPathAsString ()));
                }

                return found;
            }, null);
            var ours = sessions.Find (s => s.Id == session).Path;
            if (ours is null || await Look (connection, ours) is not { } mine)
                return false;

            foreach (var (id, path) in sessions)
                if (id != session && await Look (connection, path) is { Class: "greeter" } greeter
                    && greeter.Seat == mine.Seat && greeter.Since < mine.Since)
                    return true;
            return false;
        }

        // Null if it has gone since it was listed.
        private static async Task<(string Class, string Seat, ulong Since)?> Look (DBusConnection connection, string path)
        {
            try {
                return await connection.CallMethodAsync (AllOf (connection, path), static (Message m, object? _) => {
                    var values = m.GetBodyReader ().ReadDictionaryOfStringToVariantValue ();
                    return (values["Class"].GetString (), values["Seat"].GetItem (0).GetString (), values["Timestamp"].GetUInt64 ());
                }, null);
            } catch (DBusErrorReplyException) {
                return null;
            }
        }

        private static async Task<bool> Asked (string address, Func<DBusConnection, Task<bool>> ask)
        {
            try {
                using var connection = new DBusConnection (address);
                await connection.ConnectAsync ().AsTask ().WaitAsync (Patience);
                return await ask (connection).WaitAsync (Patience);
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException or InvalidOperationException) {
                // Usual where there is no login screen, or one that cannot do this.
                return false;
            }
        }

        private static async Task<string?> Do (string address, Func<DBusConnection, MessageBuffer> call, string failure, TimeSpan patience)
        {
            try {
                using var connection = new DBusConnection (address);
                await connection.ConnectAsync ().AsTask ().WaitAsync (Patience);
                await connection.CallMethodAsync (call (connection)).WaitAsync (patience);
                return null;
            } catch (DBusErrorReplyException ex) when (ex.ErrorName == "org.freedesktop.DBus.Error.InteractiveAuthorizationRequired") {
                Console.Error.WriteLine ($"{failure}: {ex.Message}");
                // What logind says when others are logged in, or a program is holding it off.
                return $"{failure}: others may be logged in";
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"{failure}: {ex.Message}");
                return failure;
            }
        }

        private static MessageBuffer CanSwitch (DBusConnection connection, string seat)
        {
            using var writer = connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Displays, seat, Properties, "Get", "ss");
            writer.WriteString (Seat);
            writer.WriteString ("CanSwitch");
            return writer.CreateMessage ();
        }

        private static MessageBuffer ListSessions (DBusConnection connection)
        {
            using var writer = connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Logind, LogindPath, LogindManager, "ListSessions");
            return writer.CreateMessage ();
        }

        private static MessageBuffer AllOf (DBusConnection connection, string session)
        {
            using var writer = connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Logind, session, Properties, "GetAll", "s");
            writer.WriteString (LogindSession);
            return writer.CreateMessage ();
        }

        private static MessageBuffer ToGreeter (DBusConnection connection, string seat)
        {
            using var writer = connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Displays, seat, Seat, "SwitchToGreeter");
            return writer.CreateMessage ();
        }

        private static MessageBuffer CanPowerOff (DBusConnection connection)
        {
            using var writer = connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Logind, LogindPath, LogindManager, "CanPowerOff");
            return writer.CreateMessage ();
        }

        private static MessageBuffer PowerOff (DBusConnection connection)
        {
            using var writer = connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Logind, LogindPath, LogindManager, "PowerOff", "b");
            // Without asking for a password: the box for it would be behind the lock.
            writer.WriteBool (false);
            return writer.CreateMessage ();
        }
    }
}
