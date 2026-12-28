using System.Runtime.InteropServices;
using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// Text input: applications say where text is being typed (<c>text-input</c>), and an input method, such as
    /// one for Chinese or Japanese, composes it (<c>input-method</c> and <c>virtual-keyboard</c>). This stands
    /// between them. An input method sees every key, so it is only listened to where <see cref="Allow"/> has
    /// been called, and it hears nothing while the screen is locked.
    /// </summary>
    internal sealed partial class InputMethod
    {
        // The protocol bounds what a client says is around the cursor; this bounds what we keep of it.
        private const int MaxText = 4000;

        private readonly Compositor _compositor;
        private readonly List<Field> _fields = new ();
        private Surface? _focus;
        private Field? _active;
        private bool _allowed;

        // The input method's own objects.
        private ZwpInputMethodV2? _method;
        private ZwpInputMethodKeyboardGrabV2? _grab;
        private uint _sent;
        private Preedit? _preedit;
        private string? _commit;
        private (uint Before, uint After)? _delete;

        public InputMethod (Compositor compositor)
        {
            _compositor = compositor;
            compositor.Server.CreateGlobal<ZwpTextInputManagerV3> (1, Bind);
        }

        private readonly record struct Preedit (string Text, int Begin, int End);

        // What a text field has said of itself. It takes effect at the client's commit.
        private readonly record struct State (
            bool Enabled, string? Text, int Cursor, int Anchor, ZwpTextInputV3ChangeCause Cause,
            ZwpTextInputV3ContentHint Hint, ZwpTextInputV3ContentPurpose Purpose, SKRectI Rectangle);

        private sealed class Field (ZwpTextInputV3 resource)
        {
            public ZwpTextInputV3 Resource { get; } = resource;
            public State Pending, Current;
            public uint Commits;
        }

        /// <summary>The window of candidates, if the input method has one on screen.</summary>
        public InputPopup? Popup { get; private set; }

        /// <summary>True while keys go to the input method, which passes on those it does not want.</summary>
        public bool Grabbing => _grab is { IsDestroyed: false } && _active is not null;

        /// <summary>Lets an input method connect. Call before any client does.</summary>
        public void Allow ()
        {
            if (_allowed)
                return;

            _allowed = true;
            _compositor.Server.CreateGlobal<ZwpInputMethodManagerV2> (1, BindMethods);
            _compositor.Server.CreateGlobal<ZwpVirtualKeyboardManagerV1> (1, BindKeyboards);
        }

        /// <summary>The keyboard has moved, or the screen been locked or unlocked.</summary>
        public void FocusChanged (Surface? focus)
        {
            if (focus != _focus) {
                var old = _focus;
                _focus = focus;
                foreach (var field in _fields) {
                    if (old is { Resource.IsDestroyed: false } && field.Resource.Client == old.Resource.Client) {
                        field.Resource.Leave (old.Resource);
                        field.Pending = field.Current = default;
                    }

                    if (focus is not null && field.Resource.Client == focus.Resource.Client)
                        field.Resource.Enter (focus.Resource);
                }
            }

            Update (changed: false);
        }

        // ── Applications ────────────────────────────────────────────────────────

        private void Bind (ZwpTextInputManagerV3 manager)
        {
            manager.GetTextInput += (resource, _) => {
                var field = new Field (resource);
                _fields.Add (field);
                resource.Destroyed += () => {
                    _fields.Remove (field);
                    Update (changed: false);
                };
                // Enabling starts afresh.
                resource.Enable += () => field.Pending = new State { Enabled = true };
                resource.Disable += () => field.Pending = default;
                resource.SetSurroundingText += (text, cursor, anchor) => {
                    if (text.Length <= MaxText)
                        field.Pending = field.Pending with { Text = text, Cursor = cursor, Anchor = anchor };
                };
                resource.SetTextChangeCause += cause => field.Pending = field.Pending with { Cause = cause };
                resource.SetContentType += (hint, purpose) => field.Pending = field.Pending with { Hint = hint, Purpose = purpose };
                resource.SetCursorRectangle += (x, y, width, height) => field.Pending = field.Pending with { Rectangle = SKRectI.Create (x, y, width, height) };
                resource.Commit += () => {
                    field.Commits++;
                    field.Current = field.Pending;
                    Update (changed: true);
                };
                if (_focus is not null && resource.Client == _focus.Resource.Client)
                    resource.Enter (_focus.Resource);
            };
        }

        // Which field is being typed into, and telling the input method of it.
        private void Update (bool changed)
        {
            var target = _focus is null || _compositor.IsLocked ? null
                : _fields.Find (f => f.Current.Enabled && f.Resource.Client == _focus.Resource.Client);
            if (_method is not { IsDestroyed: false } method) {
                _active = target;
                return;
            }

            if (target != _active) {
                if (_active is not null) {
                    method.Deactivate ();
                    Done (method);
                }

                _active = target;
                (_preedit, _commit, _delete) = (null, null, null);
                if (target is not null) {
                    method.Activate ();
                    Describe (method, target.Current);
                }

                _compositor.ScheduleFrame ();
            } else if (target is not null && changed) {
                Describe (method, target.Current);
            }

            Popup?.Place ();
        }

        private void Describe (ZwpInputMethodV2 method, State state)
        {
            if (state.Text is { } text) {
                method.SurroundingText (text, (uint) Math.Max (0, state.Cursor), (uint) Math.Max (0, state.Anchor));
                method.TextChangeCause (state.Cause);
            }

            method.ContentType (state.Hint, state.Purpose);
            Done (method);
        }

        private void Done (ZwpInputMethodV2 method)
        {
            method.Done ();
            _sent++;
        }

        /// <summary>Where the text cursor is on the output, if an application has said.</summary>
        public SKRectI? CursorRectangle {
            get {
                if (_active is null || _focus is null)
                    return null;

                var origin = _compositor.OriginOf (_focus);
                var rectangle = _active.Current.Rectangle;
                rectangle.Offset (origin);
                return rectangle;
            }
        }

        // ── The input method ────────────────────────────────────────────────────

        private void BindMethods (ZwpInputMethodManagerV2 manager)
        {
            manager.GetInputMethod += (_, method) => {
                if (_method is { IsDestroyed: false }) {
                    method.Unavailable ();
                    return;
                }

                (_method, _sent, _active) = (method, 0, null);
                method.Destroyed += () => {
                    if (_method == method)
                        (_method, _active) = (null, null);
                    _compositor.ScheduleFrame ();
                };
                method.CommitString += text => _commit = text;
                method.SetPreeditString += (text, begin, end) => _preedit = new Preedit (text, begin, end);
                method.DeleteSurroundingText += (before, after) => _delete = (before, after);
                method.Commit += serial => Apply (method, serial);
                method.GrabKeyboard += Grab;
                method.GetInputPopupSurface += (resource, surface) => Show (method, resource, surface);
                Update (changed: false);
            };
        }

        // Passes on to the application what the input method has composed.
        private void Apply (ZwpInputMethodV2 method, uint serial)
        {
            var (preedit, commit, delete) = (_preedit, _commit, _delete);
            (_preedit, _commit, _delete) = (null, null, null);
            // Composed for a state that has since changed: not to be put somewhere else.
            if (method != _method || serial != _sent || _active is not { Resource.IsDestroyed: false } field)
                return;

            if (delete is var (before, after))
                field.Resource.DeleteSurroundingText (before, after);
            if (commit is not null)
                field.Resource.CommitString (commit);
            if (preedit is { } composing)
                field.Resource.PreeditString (composing.Text, composing.Begin, composing.End);
            field.Resource.Done (field.Commits);
            _compositor.Server.Flush ();
        }

        private void Grab (ZwpInputMethodKeyboardGrabV2 grab)
        {
            _grab = grab;
            grab.Destroyed += () => {
                if (_grab == grab)
                    _grab = null;
            };
            _compositor.Seat.Describe (grab);
        }

        /// <summary>The grab, while the input method is to hear of keys.</summary>
        public ZwpInputMethodKeyboardGrabV2? Keyboard => Grabbing ? _grab : null;

        /// <summary>The grab whether or not anything is being typed: it keeps up with modifiers and keymaps.</summary>
        public ZwpInputMethodKeyboardGrabV2? Listener => _grab is { IsDestroyed: false } ? _grab : null;

        private void Show (ZwpInputMethodV2 method, ZwpInputPopupSurfaceV2 resource, WlSurface wlSurface)
        {
            var surface = _compositor.Find (wlSurface)!;
            if (surface.Role is not null) {
                method.PostError ((uint) ZwpInputMethodV2Error.Role, "The surface already has a role.");
                return;
            }

            var popup = new InputPopup (_compositor, this, resource, surface);
            surface.Role = popup;
            Popup = popup;
            resource.Destroyed += () => {
                if (Popup == popup)
                    Popup = null;
                popup.Gone ();
            };
        }

        // Keys the input method did not want, or made up, typed as though they were real.
        private void BindKeyboards (ZwpVirtualKeyboardManagerV1 manager)
        {
            manager.CreateVirtualKeyboard += (seat, keyboard) => {
                byte[]? keymap = null;
                var held = new HashSet<uint> ();
                keyboard.Keymap += (format, descriptor, size) => {
                    keymap = format == (uint) WlKeyboardKeymapFormat.XkbV1 ? ReadKeymap (descriptor, size) : null;
                    _ = Close (descriptor);
                };
                keyboard.Key += (time, code, state) => {
                    if (keymap is null)
                        keyboard.PostError ((uint) ZwpVirtualKeyboardV1Error.NoKeymap, "No keymap has been set.");
                    else if (state != 0 ? held.Add (code) : held.Remove (code))
                        _compositor.Seat.TypeVirtual (keymap, time, code, state != 0);
                };
                keyboard.Modifiers += (depressed, latched, locked, group) => {
                    if (keymap is null)
                        keyboard.PostError ((uint) ZwpVirtualKeyboardV1Error.NoKeymap, "No keymap has been set.");
                    else
                        _compositor.Seat.VirtualModifiers (keymap, depressed, latched, locked, group);
                };
                // Nothing stays held by a keyboard that has gone.
                keyboard.Destroyed += () => {
                    foreach (var code in held)
                        _compositor.Seat.TypeVirtual (keymap!, 0, code, false);
                    held.Clear ();
                };
            };
        }

        private static unsafe byte[]? ReadKeymap (int descriptor, uint size)
        {
            // A keymap is some tens of kilobytes.
            if (size is 0 or > 1 << 20)
                return null;

            // Read rather than mapped: a file shorter than it claims would fault a mapping.
            var keymap = new byte[size];
            fixed (byte* target = keymap) {
                var done = 0L;
                while (done < size) {
                    var read = ReadAt (descriptor, target + done, (nint) (size - done), (nint) done);
                    if (read <= 0)
                        return null;
                    done += read;
                }
            }

            return keymap;
        }

        [LibraryImport ("libc", EntryPoint = "pread")]
        private static unsafe partial nint ReadAt (int descriptor, byte* buffer, nint count, nint offset);

        [LibraryImport ("libc", EntryPoint = "close")]
        private static partial int Close (int descriptor);
    }

    /// <summary>The input method's list of candidates, shown by the text cursor.</summary>
    internal sealed class InputPopup (Compositor compositor, InputMethod method, ZwpInputPopupSurfaceV2 resource, Surface surface) : ISurfaceRole, IShown
    {
        private SKRectI _told;

        public Surface Surface => surface;

        public bool IsMapped => surface.Content is not null && method.CursorRectangle is not null;

        public List<Popup> Children { get; } = new ();

        // Below the cursor; above it where there is no room below.
        public SKPointI Position {
            get {
                if (method.CursorRectangle is not { } cursor)
                    return default;

                var size = surface.Size;
                var screen = compositor.OutputAt (new SKPointI (cursor.Left, cursor.Top)).Bounds;
                var y = cursor.Bottom + size.Height <= screen.Bottom ? cursor.Bottom : cursor.Top - size.Height;
                return new SKPointI (Math.Clamp (cursor.Left, screen.Left, Math.Max (screen.Left, screen.Right - size.Width)), Math.Max (screen.Top, y));
            }
        }

        public SKPointI Origin => Position;

        public void Draw (SKCanvas canvas) => surface.Draw (canvas, Origin.X, Origin.Y);

        public void Committed (bool attached)
        {
            if (surface.Content is not null && !surface.IsOnOutput)
                surface.EnterOutput ();
            Place ();
        }

        /// <summary>Tells the input method where the text cursor is, as seen from the popup.</summary>
        public void Place ()
        {
            if (method.CursorRectangle is not { } cursor || resource.IsDestroyed)
                return;

            var position = Position;
            cursor.Offset (-position.X, -position.Y);
            if (cursor == _told)
                return;

            _told = cursor;
            resource.TextInputRectangle (cursor.Left, cursor.Top, cursor.Width, cursor.Height);
        }

        public void Gone ()
        {
            surface.LeaveOutput ();
            surface.Role = null;
            compositor.ScheduleFrame ();
        }
    }
}
