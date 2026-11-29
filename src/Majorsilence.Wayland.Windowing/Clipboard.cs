using System.Text;
using Majorsilence.Wayland.Protocols;
using Majorsilence.Wayland.Windowing.Input;

namespace Majorsilence.Wayland.Windowing
{
    /// <summary>
    /// The system clipboard, as text. Use it from the window system's thread.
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

        private readonly WindowSystem _system;
        private WlDataSource? _source;
        // What was copied here, while it is still what the clipboard should hold.
        private string? _text;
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

        /// <summary>Puts text on the clipboard.</summary>
        public void SetText (string text)
        {
            ArgumentNullException.ThrowIfNull (text);
            _text = text;
            _pending = true;
            Claim (Seat ());
        }

        /// <summary>Empties the clipboard.</summary>
        public void Clear ()
        {
            _text = null;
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
            if (_system.DataDeviceManager is not { } manager || _text is null || seat is not { DataDevice: { } device, LastSerial: not 0 })
                return;

            var data = Encoding.UTF8.GetBytes (_text);
            var source = manager.CreateDataSource ();
            foreach (var type in text_types)
                source.Offer (type);

            source.Send += (type, fd) => DataTransfer.Send (fd, data);
            source.Cancelled += () => {
                // Something else is on the clipboard now.
                if (_source == source) {
                    _source = null;
                    _text = null;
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
