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
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds (5);

        /// <summary>Asks the login screen's program and logind what they would do.</summary>
        /// <param name="address">The system bus.</param>
        /// <param name="seat">The login screen's name for this seat, from XDG_SEAT_PATH.</param>
        public static async Task<LockActions> FindAsync (string? address, string? seat)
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
                canSwitch ? () => Do (address, c => ToGreeter (c, path), "The login screen could not be shown") : null,
                canShutDown ? () => Do (address, PowerOff, "Could not shut down") : null);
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

        private static async Task<string?> Do (string address, Func<DBusConnection, MessageBuffer> call, string failure)
        {
            try {
                using var connection = new DBusConnection (address);
                await connection.ConnectAsync ().AsTask ().WaitAsync (Patience);
                await connection.CallMethodAsync (call (connection)).WaitAsync (Patience);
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
            writer.WriteMethodCallHeader (Displays, seat, "org.freedesktop.DBus.Properties", "Get", "ss");
            writer.WriteString (Seat);
            writer.WriteString ("CanSwitch");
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
