using Tmds.DBus.Protocol;

namespace Majorsilence.Shell
{
    /// <summary>What can be asked of a program that is playing something.</summary>
    internal enum PlayerCommand { PlayPause, Play, Pause, Stop, Next, Previous }

    /// <summary>
    /// The programs that play music and video, as MPRIS has them on the session bus. A key goes to the one
    /// that is playing; with none playing, to the one that last was.
    /// </summary>
    internal sealed class MediaPlayers : IDisposable
    {
        private const string Prefix = "org.mpris.MediaPlayer2.", ObjectPath = "/org/mpris/MediaPlayer2";
        private const string Player = "org.mpris.MediaPlayer2.Player", Properties = "org.freedesktop.DBus.Properties";

        private readonly DBusConnection _connection;
        private readonly Task _connected;
        // One key at a time, in the order they were pressed.
        private Task _last = Task.CompletedTask;
        private string? _chosen;

        private MediaPlayers (DBusConnection connection)
        {
            _connection = connection;
            _connected = connection.ConnectAsync ().AsTask ();
        }

        /// <summary>Null where there is no bus to find players on.</summary>
        public static MediaPlayers? TryStart (string? address)
            => string.IsNullOrEmpty (address) ? null : new MediaPlayers (new DBusConnection (address));

        /// <summary>Asks a player, without waiting for it: a busy one must not hold up the keyboard.</summary>
        /// <returns>Completes when it has been asked, or there was none to ask.</returns>
        public Task Send (PlayerCommand command)
        {
            var before = _last;
            return _last = Task.Run (async () => {
                await before;
                try {
                    await _connected;
                    if (await ChooseAsync () is { } player)
                        await _connection.CallMethodAsync (Call (player, command));
                } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                    Console.Error.WriteLine ($"The player did not answer: {ex.Message}");
                }
            });
        }

        /// <summary>Whether any player says it is playing; false if the bus cannot be asked.</summary>
        public Task<bool> IsPlayingAsync ()
            => Task.Run (async () => {
                try {
                    await _connected;
                    return await ChooseAsync () is { } player && await StatusAsync (player) == "Playing";
                } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                    return false;
                }
            });

        public void Dispose () => _connection.Dispose ();

        private async Task<string?> ChooseAsync ()
        {
            var names = (await _connection.ListServicesAsync ()).Where (n => n.StartsWith (Prefix, StringComparison.Ordinal))
                .Order (StringComparer.Ordinal).ToArray ();
            var statuses = await Task.WhenAll (names.Select (StatusAsync));

            string? First (string status) => names.Where ((_, i) => statuses[i] == status).FirstOrDefault ();
            var kept = _chosen is not null && names.Contains (_chosen) ? _chosen : null;
            return _chosen = First ("Playing") ?? kept ?? First ("Paused") ?? names.FirstOrDefault ();
        }

        // Empty for one that will not say.
        private async Task<string> StatusAsync (string player)
        {
            MessageBuffer Get ()
            {
                using var writer = _connection.GetMessageWriter ();
                writer.WriteMethodCallHeader (player, ObjectPath, Properties, "Get", "ss");
                writer.WriteString (Player);
                writer.WriteString ("PlaybackStatus");
                return writer.CreateMessage ();
            }

            try {
                return await _connection.CallMethodAsync (Get (), static (Message m, object? _) => m.GetBodyReader ().ReadVariantValue ().GetString (), null)
                    .WaitAsync (TimeSpan.FromSeconds (1));
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                return string.Empty;
            }
        }

        private MessageBuffer Call (string player, PlayerCommand command)
        {
            using var writer = _connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (player, ObjectPath, Player, command.ToString ());
            return writer.CreateMessage ();
        }
    }
}
