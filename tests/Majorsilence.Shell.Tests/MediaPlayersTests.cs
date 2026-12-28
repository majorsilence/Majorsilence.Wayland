using System.Collections.Concurrent;
using System.Diagnostics;
using Tmds.DBus.Protocol;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class MediaPlayersTests
    {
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

        // A player, as far as the keys are concerned.
        private sealed class Player (string name, ConcurrentQueue<string> asked) : IPathMethodHandler
        {
            public volatile string Status = "Stopped";

            public string Path => "/org/mpris/MediaPlayer2";

            public bool HandlesChildPaths => false;

            public ValueTask HandleMethodAsync (MethodContext context)
            {
                if (context.Request.MemberAsString == "Get") {
                    // Not to be copied, or disposed as two.
                    var reply = context.CreateReplyWriter ("v");
                    reply.WriteVariantString (Status);
                    context.Reply (reply.CreateMessage ());
                    return default;
                }

                asked.Enqueue ($"{name} {context.Request.MemberAsString}");
                using var done = context.CreateReplyWriter (null);
                context.Reply (done.CreateMessage ());
                return default;
            }
        }

        [Fact]
        public async Task AKeyGoesToThePlayerThatIsPlayingOrLastWas ()
        {
            var cancel = TestContext.Current.CancellationToken;
            var configuration = System.IO.Path.GetTempFileName ();
            await File.WriteAllTextAsync (configuration, Configuration, cancel);
            using var bus = Process.Start (new ProcessStartInfo ("dbus-daemon", ["--config-file=" + configuration, "--nofork", "--print-address=1"]) {
                RedirectStandardOutput = true
            })!;
            try {
                var address = (await bus.StandardOutput.ReadLineAsync (cancel))!;
                using var players = MediaPlayers.TryStart (address)!;
                // With nothing to ask, a key does nothing.
                await players.Send (PlayerCommand.PlayPause).WaitAsync (cancel);

                var asked = new ConcurrentQueue<string> ();
                async Task<(DBusConnection, Player)> Join (string name)
                {
                    var connection = new DBusConnection (address);
                    await connection.ConnectAsync ();
                    var player = new Player (name, asked);
                    connection.AddMethodHandler (player);
                    await connection.RequestNameAsync ("org.mpris.MediaPlayer2." + name, RequestNameOptions.None);
                    return (connection, player);
                }

                var (first, film) = await Join ("film");
                var (second, song) = await Join ("song");
                using var one = first;
                using var two = second;

                Assert.False (await players.IsPlayingAsync ().WaitAsync (cancel));
                song.Status = "Playing";
                Assert.True (await players.IsPlayingAsync ().WaitAsync (cancel));
                await players.Send (PlayerCommand.PlayPause).WaitAsync (cancel);
                // Paused now, it is still the one meant, though another was never started.
                song.Status = "Paused";
                film.Status = "Paused";
                await players.Send (PlayerCommand.PlayPause).WaitAsync (cancel);
                film.Status = "Playing";
                await players.Send (PlayerCommand.Next).WaitAsync (cancel);

                Assert.Equal (["song PlayPause", "song PlayPause", "film Next"], asked);
            } finally {
                bus.Kill ();
                File.Delete (configuration);
            }
        }
    }
}
