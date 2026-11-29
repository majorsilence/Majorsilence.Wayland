using System.Drawing;
using Majorsilence.Wayland.Protocols;

namespace Majorsilence.Wayland.Windowing.Input
{
    /// <summary>What kind of text is wanted, which an input method may use to choose a layout or what to learn.</summary>
    public enum TextPurpose
    {
        /// <summary>A line of ordinary text.</summary>
        Normal,
        /// <summary>Text where Enter starts a new line.</summary>
        Multiline,
        /// <summary>A password: not to be shown, predicted or remembered.</summary>
        Password,
        /// <summary>An e-mail address.</summary>
        Email,
        /// <summary>A number.</summary>
        Number,
        /// <summary>A web address.</summary>
        Url,
        /// <summary>A telephone number.</summary>
        Phone,
        /// <summary>A numeric code that is a secret.</summary>
        Pin
    }

    /// <summary>
    /// Text still being composed, to be shown at the cursor but not yet part of the content.
    /// <paramref name="CursorBegin"/> and <paramref name="CursorEnd"/> are offsets into it in UTF-16 units,
    /// or -1 for no cursor.
    /// </summary>
    public readonly record struct Preedit (string Text, int CursorBegin, int CursorEnd);

    // One seat's zwp_text_input_v3: tells the input method where typing goes, and passes on what it composes.
    internal sealed class TextInput : IDisposable
    {
        private readonly WindowSystem _system;
        private readonly ZwpTextInputV3 _proxy;
        private Window? _focus;
        private bool _enabled;
        private Rectangle _cursor;

        // Collected until "done" says to apply it.
        private Preedit _preedit;
        private string? _commit;

        public TextInput (WindowSystem system, ZwpTextInputV3 proxy)
        {
            _system = system;
            _proxy = proxy;
            _preedit = NoPreedit;
            proxy.Enter += surface => {
                _focus = _system.FindWindow (surface);
                if (_focus is not null)
                    Start (_focus);
            };
            proxy.Leave += _ => {
                var window = _focus;
                _focus = null;
                if (_enabled) {
                    _enabled = false;
                    _proxy.Disable ();
                    _proxy.Commit ();
                }

                (_preedit, _commit) = (NoPreedit, null);
                window?.OnPreedit (NoPreedit);
            };
            proxy.PreeditString += (text, begin, end) => _preedit = ToPreedit (text, begin, end);
            proxy.CommitString += text => _commit = text;
            proxy.Done += _ => Apply ();
        }

        private static Preedit NoPreedit => new (string.Empty, -1, -1);

        // The window's wishes changed: begin afresh, which is also what a move to another field asks for.
        public void Start (Window window)
        {
            if (_focus != window)
                return;

            if (window.TextInputRequest is not { } request) {
                if (!_enabled)
                    return;

                _enabled = false;
                _proxy.Disable ();
            } else {
                _enabled = true;
                _proxy.Enable ();
                var (hint, purpose) = ContentType (request.Purpose);
                _proxy.SetContentType (hint, purpose);
                SendCursor (window, request.Cursor);
            }

            _proxy.Commit ();
        }

        public void Move (Window window)
        {
            if (_focus != window || !_enabled || window.TextInputRequest is not { } request || request.Cursor == _cursor)
                return;

            SendCursor (window, request.Cursor);
            _proxy.Commit ();
        }

        public void Forget (Window window)
        {
            if (_focus == window)
                (_focus, _enabled) = (null, false);
        }

        public void Dispose () => _proxy.Destroy ();

        private void SendCursor (Window window, Rectangle cursor)
        {
            _cursor = cursor;
            var insets = window.Insets;
            _proxy.SetCursorRectangle (cursor.X + insets.Left, cursor.Y + insets.Top, cursor.Width, cursor.Height);
        }

        private void Apply ()
        {
            var (preedit, commit, window) = (_preedit, _commit, _focus);
            // Each "done" replaces the whole pending state.
            (_preedit, _commit) = (NoPreedit, null);
            if (window is null || !_enabled)
                return;

            // The order the protocol asks for: the old preedit goes, the commit arrives, the new preedit shows.
            if (!string.IsNullOrEmpty (commit)) {
                window.OnPreedit (NoPreedit);
                window.OnTextCommitted (commit);
            }

            window.OnPreedit (preedit);
        }

        // The protocol counts in UTF-8 bytes.
        private static Preedit ToPreedit (string? text, int begin, int end)
        {
            if (string.IsNullOrEmpty (text))
                return NoPreedit;

            var bytes = System.Text.Encoding.UTF8.GetBytes (text);
            int Index (int offset) => offset < 0 ? -1 : System.Text.Encoding.UTF8.GetCharCount (bytes, 0, Math.Min (offset, bytes.Length));
            return new Preedit (text, Index (begin), Index (end));
        }

        private static (ZwpTextInputV3ContentHint, ZwpTextInputV3ContentPurpose) ContentType (TextPurpose purpose)
        {
            const ZwpTextInputV3ContentHint Secret = ZwpTextInputV3ContentHint.HiddenText | ZwpTextInputV3ContentHint.SensitiveData;
            return purpose switch {
                TextPurpose.Multiline => (ZwpTextInputV3ContentHint.Multiline, ZwpTextInputV3ContentPurpose.Normal),
                TextPurpose.Password => (Secret, ZwpTextInputV3ContentPurpose.Password),
                TextPurpose.Pin => (Secret, ZwpTextInputV3ContentPurpose.Pin),
                TextPurpose.Email => (ZwpTextInputV3ContentHint.None, ZwpTextInputV3ContentPurpose.Email),
                TextPurpose.Number => (ZwpTextInputV3ContentHint.None, ZwpTextInputV3ContentPurpose.Number),
                TextPurpose.Url => (ZwpTextInputV3ContentHint.None, ZwpTextInputV3ContentPurpose.Url),
                TextPurpose.Phone => (ZwpTextInputV3ContentHint.None, ZwpTextInputV3ContentPurpose.Phone),
                _ => (ZwpTextInputV3ContentHint.None, ZwpTextInputV3ContentPurpose.Normal)
            };
        }
    }
}
