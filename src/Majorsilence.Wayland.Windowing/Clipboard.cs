using System.Text;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing.Input;

namespace Majorsilence.Wayland.Windowing
{
    /// <summary>Files on the clipboard.</summary>
    /// <param name="Paths">Where they are.</param>
    /// <param name="Move">They were cut: pasting them moves them.</param>
    public sealed record CopiedFiles (IReadOnlyList<string> Paths, bool Move);

    /// <summary>
    /// The system clipboard, as text or files. Use it from the window system's thread.
    /// </summary>
    /// <remarks>
    /// Wayland lets an application at the clipboard only while it has the keyboard: text set before then is
    /// offered when the keyboard arrives, and another application's text can be read only once it has. What
    /// this application copied lasts as long as it runs, unless the desktop keeps a copy. Without a
    /// compositor clipboard (<c>wl_data_device_manager</c>), copy and paste work within the application.
    /// </remarks>
    public sealed class Clipboard : IDisposable
    {
        // Preferred first. The X names are what XWayland clients offer.
        private static readonly string[] text_types = ["text/plain;charset=utf-8", "UTF8_STRING", "text/plain", "TEXT", "STRING"];

        private const string UriList = "text/uri-list";
        // Which say whether files are to be copied or moved: GNOME's and most others', and KDE's.
        private const string GnomeFiles = "x-special/gnome-copied-files", KdeCut = "application/x-kde-cutselection";

        private readonly WindowSystem _system;
        private WlDataSource? _source;
        // What was copied here, while it is still what the clipboard should hold.
        private string? _text;
        private CopiedFiles? _files;
        // The same, as each type it is offered as.
        private Dictionary<string, byte[]>? _data;
        // Copied but not yet offered to the compositor.
        private bool _pending;

        internal Clipboard (WindowSystem system) => _system = system;

        /// <summary>How long to wait for another application that has stopped sending.</summary>
        public int TimeoutMilliseconds { get; set; } = 3000;

        /// <summary>The clipboard's text, or an empty string if it has none.</summary>
        public string GetText ()
        {
            // Our own data must not go round through the compositor: this thread would be asked to send it.
            if (_source is not null || _pending || _system.DataDeviceManager is null)
                return _text ?? string.Empty;

            if (Seat ()?.DataDevice?.Selection is not { } offer)
                return string.Empty;

            var type = TextType (offer.MimeTypes);
            if (type is null)
                return string.Empty;

            var data = DataTransfer.Receive (_system.Connection, fd => offer.Proxy.Receive (type, fd), TimeoutMilliseconds);
            return data is null ? string.Empty : Encoding.UTF8.GetString (data);
        }

        // The best of the offered types to read text from.
        internal static string? TextType (IReadOnlyList<string> offered) => Array.Find (text_types, offered.Contains);

        /// <summary>The files and folders on the clipboard, or null if it has none.</summary>
        public CopiedFiles? GetFiles ()
        {
            if (_source is not null || _pending || _system.DataDeviceManager is null)
                return _files;

            if (Seat ()?.DataDevice?.Selection is not { } offer)
                return null;

            string? Read (string type) => offer.MimeTypes.Contains (type)
                && DataTransfer.Receive (_system.Connection, fd => offer.Proxy.Receive (type, fd), TimeoutMilliseconds) is { } data
                ? Encoding.UTF8.GetString (data) : null;

            var said = Read (GnomeFiles);
            var paths = Paths (said ?? Read (UriList) ?? string.Empty);
            if (paths.Count == 0)
                return null;

            return new CopiedFiles (paths, said is null ? Read (KdeCut)?.StartsWith ('1') == true : said.StartsWith ("cut", StringComparison.Ordinal));
        }

        /// <summary>Puts files and folders on the clipboard, for this or another application to paste.</summary>
        public void SetFiles (CopiedFiles files)
        {
            ArgumentNullException.ThrowIfNull (files);
            var uris = files.Paths.Select (p => "file://" + string.Join ('/', p.Split ('/').Select (Uri.EscapeDataString))).ToArray ();
            var data = AsText (string.Join ('\n', files.Paths));
            data[UriList] = Encoding.UTF8.GetBytes (string.Concat (uris.Select (u => u + "\r\n")));
            data[GnomeFiles] = Encoding.UTF8.GetBytes ((files.Move ? "cut" : "copy") + string.Concat (uris.Select (u => "\n" + u)));
            data[KdeCut] = [(byte) (files.Move ? '1' : '0')];
            Set (string.Join ('\n', files.Paths), files, data);
        }

        // One URI a line. Other lines, such as comments, are not URIs.
        internal static List<string> Paths (string uris)
            => uris.Split ('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select (line => Uri.TryCreate (line, UriKind.Absolute, out var uri) && line.StartsWith ("file:", StringComparison.Ordinal) ? uri.LocalPath : null)
                .OfType<string> ().ToList ();

        private static Dictionary<string, byte[]> AsText (string text)
        {
            var data = Encoding.UTF8.GetBytes (text);
            return text_types.ToDictionary (t => t, _ => data);
        }

        /// <summary>Puts text on the clipboard.</summary>
        public void SetText (string text)
        {
            ArgumentNullException.ThrowIfNull (text);
            Set (text, null, AsText (text));
        }

        private void Set (string text, CopiedFiles? files, Dictionary<string, byte[]> data)
        {
            (_text, _files, _data) = (text, files, data);
            _pending = true;
            Claim (Seat ());
        }

        /// <summary>Empties the clipboard.</summary>
        public void Clear ()
        {
            (_text, _files, _data) = (null, null, null);
            _pending = false;
            var source = _source;
            _source = null;
            if (Seat () is { DataDevice: { } device, LastSerial: not 0 } seat) {
                device.Proxy.SetSelection (null, seat.LastSerial);
                _system.Connection.Flush ();
            }

            source?.Destroy ();
        }

        /// <inheritdoc/>
        public void Dispose ()
        {
            _source?.Destroy ();
            _source = null;
        }

        internal void OnKeyboardFocus (Seat seat)
        {
            if (_pending)
                Claim (seat);
        }

        // The seat the user is at, or failing that any the compositor has given a serial to.
        private Seat? Seat ()
            => _system.InputSeat ?? _system.Seats.FirstOrDefault (s => s.LastSerial != 0) ?? _system.Seats.FirstOrDefault ();

        private void Claim (Seat? seat)
        {
            if (_system.DataDeviceManager is not { } manager || _data is not { } data || seat is not { DataDevice: { } device, LastSerial: not 0 })
                return;

            var source = manager.CreateDataSource ();
            foreach (var type in data.Keys)
                source.Offer (type);

            source.Send += (type, fd) => DataTransfer.Send (fd, data.GetValueOrDefault (type) ?? []);
            source.Cancelled += () => {
                // Something else is on the clipboard now.
                if (_source == source) {
                    _source = null;
                    (_text, _files, _data) = (null, null, null);
                }

                source.Destroy ();
            };

            device.Proxy.SetSelection (source, seat.LastSerial);
            _source?.Destroy ();
            _source = source;
            _pending = false;
            _system.Connection.Flush ();
        }
    }
}
