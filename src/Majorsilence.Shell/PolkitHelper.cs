using System.Net.Sockets;
using System.Text;

namespace Majorsilence.Shell
{
    /// <summary>
    /// The talk with polkit's helper, which checks the password as root and tells polkit itself how it went.
    /// </summary>
    internal static class PolkitHelper
    {
        /// <summary>Where the helper waits to be spoken to, since polkit 126.</summary>
        public const string SocketPath = "/run/polkit/agent-helper.socket";

        /// <summary>
        /// Proves to polkit that <paramref name="user"/> is here. <paramref name="ask"/> gets each thing it wants
        /// to know, with whether the answer may be shown, and returns null to give up; <paramref name="tell"/>
        /// gets what it has to say. True if the password was right.
        /// </summary>
        public static async Task<bool> AuthenticateAsync (Stream helper, string user, string cookie,
            Func<string, bool, Task<string?>> ask, Action<string> tell, CancellationToken cancel)
        {
            await Send (helper, user, cancel);
            await Send (helper, cookie, cancel);
            var line = new List<byte> ();
            var one = new byte[1];
            while (await helper.ReadAsync (one, cancel) > 0) {
                if (one[0] != (byte) '\n') {
                    // Nothing it says is this long.
                    if (line.Count > 4096)
                        return false;
                    line.Add (one[0]);
                    continue;
                }

                var said = Unescape (line);
                line.Clear ();
                var space = said.IndexOf (' ', StringComparison.Ordinal);
                var (word, rest) = space < 0 ? (said, string.Empty) : (said[..space], said[(space + 1)..]);
                switch (word) {
                    case "PAM_PROMPT_ECHO_OFF" or "PAM_PROMPT_ECHO_ON":
                        if (await ask (rest, word == "PAM_PROMPT_ECHO_ON") is not { } answer)
                            return false;
                        await Send (helper, answer, cancel);
                        break;
                    case "PAM_ERROR_MSG" or "PAM_TEXT_INFO":
                        tell (rest);
                        break;
                    default:
                        return word == "SUCCESS";
                }
            }

            return false;
        }

        /// <summary>Connects to the system's helper.</summary>
        public static async Task<Stream> ConnectAsync (CancellationToken cancel)
        {
            var socket = new Socket (AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try {
                await socket.ConnectAsync (new UnixDomainSocketEndPoint (SocketPath), cancel);
                return new NetworkStream (socket, ownsSocket: true);
            } catch {
                socket.Dispose ();
                throw;
            }
        }

        // What it is sent is as it is; a new line would be taken for the end of it.
        private static async Task Send (Stream helper, string text, CancellationToken cancel)
        {
            var bytes = Encoding.UTF8.GetBytes (text.ReplaceLineEndings (string.Empty) + "\n");
            try {
                await helper.WriteAsync (bytes, cancel);
                await helper.FlushAsync (cancel);
            } finally {
                Array.Clear (bytes);
            }
        }

        // What it says is escaped as GLib does: the usual letters, and three octal figures for other bytes.
        private static string Unescape (List<byte> line)
        {
            var plain = new List<byte> (line.Count);
            for (var i = 0; i < line.Count; i++) {
                if (line[i] != '\\' || i + 1 >= line.Count) {
                    plain.Add (line[i]);
                    continue;
                }

                var next = (char) line[++i];
                if (next is >= '0' and <= '7') {
                    var value = next - '0';
                    for (var digits = 1; digits < 3 && i + 1 < line.Count && line[i + 1] is >= (byte) '0' and <= (byte) '7'; digits++)
                        value = value * 8 + (line[++i] - '0');
                    plain.Add ((byte) value);
                } else {
                    plain.Add ((byte) (next switch {
                        'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', 'v' => '\v', _ => next
                    }));
                }
            }

            return Encoding.UTF8.GetString (plain.ToArray ());
        }
    }
}
