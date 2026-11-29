using System.Text;

namespace Majorsilence.Wayland.Windowing
{
    /// <summary>What a drag may do with the data.</summary>
    [Flags]
    public enum DragActions
    {
        /// <summary>Nothing: the data is not wanted here.</summary>
        None = 0,
        /// <summary>Copy it.</summary>
        Copy = 1,
        /// <summary>Move it: the source may delete its original.</summary>
        Move = 2
    }

    /// <summary>
    /// One drag from another application while it is over a window. The same instance comes with each movement
    /// and with the drop. Read it only from the handlers it is passed to.
    /// </summary>
    public sealed class Drag
    {
        private readonly WindowSystem _system;
        private readonly DataOffer _offer;

        internal Drag (WindowSystem system, DataOffer offer)
        {
            _system = system;
            _offer = offer;
        }

        /// <summary>The position, in logical units from the content's top left.</summary>
        public double X { get; internal set; }

        /// <summary>The position, in logical units from the content's top left.</summary>
        public double Y { get; internal set; }

        /// <summary>The types the data can be had as.</summary>
        public IReadOnlyList<string> MimeTypes => _offer.MimeTypes;

        /// <summary>What the source allows.</summary>
        public DragActions SourceActions => _offer.SourceActions;

        /// <summary>
        /// Set by the handler: what would be done with the data if it were dropped here, or, on the drop, what
        /// is being done. <see cref="DragActions.None"/>, the starting value, refuses it.
        /// </summary>
        public DragActions Accept { get; set; }

        /// <summary>The data as <paramref name="mimeType"/>, or null if it cannot be had.</summary>
        public byte[]? Read (string mimeType)
        {
            if (_offer.Proxy.IsDestroyed || !MimeTypes.Contains (mimeType))
                return null;

            return DataTransfer.Receive (_system.Connection, fd => _offer.Proxy.Receive (mimeType, fd), _system.Clipboard.TimeoutMilliseconds);
        }

        /// <summary>The data as text, or null if it is not text.</summary>
        public string? ReadText ()
            => Clipboard.TextType (MimeTypes) is { } type && Read (type) is { } data ? Encoding.UTF8.GetString (data) : null;

        /// <summary>The local files being dragged; empty if there are none.</summary>
        public IReadOnlyList<string> ReadFiles ()
        {
            if (Read ("text/uri-list") is not { } data)
                return [];

            // One URI a line. Comment lines, which start with #, are not URIs.
            return Encoding.UTF8.GetString (data)
                .Split ('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                .Select (line => Uri.TryCreate (line, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : null)
                .OfType<string> ()
                .ToList ();
        }
    }
}
