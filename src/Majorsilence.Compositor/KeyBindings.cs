using Majorsilence.Shell;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    /// <summary>A key that stands for something the machine does.</summary>
    internal enum MediaKey { Mute, VolumeDown, VolumeUp, MicrophoneMute, BrightnessDown, BrightnessUp, PlayPause, Play, Pause, Stop, Next, Previous }

    /// <summary>
    /// The compositor's own shortcuts, made with one modifier held. Keys are taken by their place on the
    /// keyboard, whatever the layout prints on them. What matches here never reaches a client.
    /// </summary>
    internal sealed class KeyBindings (Compositor compositor)
    {
        // As XKB numbers them in the usual keymaps.
        public const uint Shift = 1, Control = 4, Alt = 8, Super = 64;

        private const uint Escape = 1, Key1 = 2, Key9 = 10, Print = 99;
        private const uint Up = 103, Left = 105, Right = 106, Down = 108;

        // The windows as they lay when cycling began, top first, and how far down it has got.
        private List<Toplevel>? _cycle;
        private int _step;
        // Those that were put away then, and are again when the cycle moves past them.
        private HashSet<Toplevel> _away = new ();

        /// <summary>The modifier the shortcuts are made with.</summary>
        public uint Modifier { get; set; } = Super;

        // What was held when the cycle began, for knowing when it has been let go.
        private uint _cycleHeld;

        /// <summary>The keys that can be chosen. "Super" in them stands for <see cref="Modifier"/>.</summary>
        public IReadOnlyDictionary<Shortcut, Chord> Keys { get; set; } = Shortcuts.Defaults ();

        /// <summary>Acts on the shortcuts that are the desktop's, such as opening the launcher.</summary>
        public Action<Shortcut>? Desktop { get; set; }

        /// <summary>Takes the next keys that could be a shortcut, or null for Escape, instead of acting on them.</summary>
        public Action<Chord?>? Capture { get; set; }

        /// <summary>Asked for with the modifier and Enter.</summary>
        public Action? OpenTerminal { get; set; }

        /// <summary>What the media keys do. Without it they go to the applications like any other key.</summary>
        public Action<MediaKey>? Media { get; set; }

        /// <summary>
        /// Takes a picture of the screen, or with true of the active window. Asked for with Print Screen,
        /// alone or with Alt. Without it the key goes to the applications.
        /// </summary>
        public Action<bool>? Screenshot { get; set; }

        /// <summary>A picture of part of the screen, asked for with Shift and Print Screen.</summary>
        public Action? AreaScreenshot { get; set; }

        /// <summary>Acts on a media key, which needs no modifier and works on a locked screen too.</summary>
        public bool PressMedia (uint key)
        {
            // As the kernel numbers them.
            MediaKey? media = key switch {
                113 => MediaKey.Mute,
                114 => MediaKey.VolumeDown,
                115 => MediaKey.VolumeUp,
                248 => MediaKey.MicrophoneMute,
                224 => MediaKey.BrightnessDown,
                225 => MediaKey.BrightnessUp,
                164 => MediaKey.PlayPause,
                200 => MediaKey.Play,
                201 => MediaKey.Pause,
                166 => MediaKey.Stop,
                163 => MediaKey.Next,
                165 => MediaKey.Previous,
                _ => null
            };
            if (media is not { } pressed || Media is null)
                return false;

            Media (pressed);
            return true;
        }

        /// <summary>Acts on a key press, if it is one of ours.</summary>
        public bool Press (uint key, uint modifiers)
        {
            var held = modifiers & (Shift | Control | Alt | Super);
            if (key == Print && AreaScreenshot is not null && held == Shift) {
                AreaScreenshot ();
                return true;
            }

            if (key == Print && Screenshot is not null && held is 0 or Alt) {
                Screenshot (held == Alt);
                return true;
            }

            foreach (var (does, chord) in Keys) {
                var wanted = (chord.Modifiers & Super) != 0 ? chord.Modifiers & ~Super | Modifier : chord.Modifiers;
                // Shift goes round the windows the other way.
                var back = does == Shortcut.NextWindow && held == (wanted | Shift) && held != wanted;
                if (key == chord.Key && (held == wanted || back))
                    return Do (does, wanted, back);
            }

            if (held != Modifier && held != (Modifier | Shift))
                return false;

            var shift = held != Modifier;
            var window = compositor.Active;
            switch (key) {
                case >= Key1 and <= Key9:
                    if (shift)
                        compositor.MoveToWorkspace ((int) (key - Key1));
                    else
                        compositor.SwitchWorkspace ((int) (key - Key1));
                    return true;
                case Left or Right or Up or Down when !shift:
                    if (window is { IsFullscreen: false })
                        Arrow (window, key);
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Gives a key being waited for to whoever is waiting. False if it is not such a key.</summary>
        public bool Offer (uint key, uint modifiers)
        {
            var held = modifiers & (Shift | Control | Alt | Super);
            if (Capture is not { } capture)
                return false;

            Chord? chord = null;
            if (key != Escape || held != 0) {
                // Kept as "Super", whichever key that is here.
                if (Modifier != Super && (held & Modifier) != 0)
                    held = held & ~Modifier | Super;
                chord = new Chord (held, key);
                if (!chord.Value.Usable)
                    return false;
            }

            Capture = null;
            capture (chord);
            return true;
        }

        private bool Do (Shortcut does, uint held, bool back)
        {
            var window = compositor.Active;
            switch (does) {
                case Shortcut.NextWindow:
                    _cycleHeld = held & ~Shift;
                    Cycle (back ? -1 : 1);
                    return true;
                case Shortcut.Terminal:
                    OpenTerminal?.Invoke ();
                    return true;
                case Shortcut.Close:
                    window?.Close ();
                    return true;
                case Shortcut.Minimize:
                    if (window is not null)
                        compositor.Minimize (window);
                    return true;
                case Shortcut.ZoomIn:
                    compositor.Magnify (1);
                    return true;
                case Shortcut.ZoomOut:
                    compositor.Magnify (-1);
                    return true;
                case Shortcut.Maximize:
                    window?.ToggleMaximized ();
                    return true;
                default:
                    Desktop?.Invoke (does);
                    return Desktop is not null;
            }
        }

        /// <summary>The modifiers now held; once the cycle's are let go, the window arrived at is the one wanted.</summary>
        public void Held (uint modifiers)
        {
            if ((modifiers & _cycleHeld) == 0)
                Release ();
        }

        public void Release () => _cycle = null;

        /// <summary>The same modifier with a mouse button: the left one moves a window, the right one resizes it.</summary>
        public bool Drag (uint button, uint modifiers, Toplevel window, double x, double y)
        {
            const uint left = 0x110, right = 0x111;
            if ((modifiers & (Shift | Control | Alt | Super)) != Modifier || button is not (left or right))
                return false;

            var edges = XdgToplevelResizeEdge.None;
            if (button == right) {
                // By the corner nearest the pointer.
                var geometry = window.Geometry;
                var horizontal = x < window.Position.X + geometry.Width / 2 ? XdgToplevelResizeEdge.Left : XdgToplevelResizeEdge.Right;
                var vertical = y < window.Position.Y + geometry.Height / 2 ? XdgToplevelResizeEdge.Top : XdgToplevelResizeEdge.Bottom;
                edges = (XdgToplevelResizeEdge) ((uint) horizontal | (uint) vertical);
            }

            compositor.Seat.StartDrag (window, edges);
            return true;
        }

        // Sideways to a half, keeping to the top or bottom if it has a quarter; up and down between a half,
        // its quarters and the whole screen.
        private void Arrow (Toplevel window, uint key)
        {
            var zone = window.Zone;
            var target = key switch {
                Left => zone is SnapZone.TopLeft or SnapZone.TopRight ? SnapZone.TopLeft
                    : zone is SnapZone.BottomLeft or SnapZone.BottomRight ? SnapZone.BottomLeft : SnapZone.Left,
                Right => zone is SnapZone.TopLeft or SnapZone.TopRight ? SnapZone.TopRight
                    : zone is SnapZone.BottomLeft or SnapZone.BottomRight ? SnapZone.BottomRight : SnapZone.Right,
                Up => zone switch {
                    SnapZone.Left => SnapZone.TopLeft,
                    SnapZone.Right => SnapZone.TopRight,
                    SnapZone.BottomLeft => SnapZone.Left,
                    SnapZone.BottomRight => SnapZone.Right,
                    SnapZone.None => SnapZone.Top,
                    _ => zone
                },
                _ => zone switch {
                    SnapZone.Left => SnapZone.BottomLeft,
                    SnapZone.Right => SnapZone.BottomRight,
                    SnapZone.TopLeft => SnapZone.Left,
                    SnapZone.TopRight => SnapZone.Right,
                    _ => SnapZone.None
                }
            };

            // Down from the whole screen, or from floating, is back to floating.
            if (target == SnapZone.None) {
                if (window.IsTiled)
                    window.Snap (SnapZone.None);
            } else if (target != zone) {
                compositor.Snap (window, target);
            }
        }

        private void Cycle (int direction)
        {
            // Raising a window reorders the list, so the order to walk is the one found at the start.
            if (_cycle is null || _cycle.Count != compositor.Toplevels.Count || !_cycle.All (compositor.Toplevels.Contains)) {
                _cycle = Enumerable.Reverse (compositor.Toplevels).ToList ();
                _away = _cycle.Where (w => w.Minimized).ToHashSet ();
                // With nothing active, the first step is to the top of them.
                _step = compositor.Active is null ? -1 : 0;
            }

            if (_cycle.Count == 0)
                return;

            var passed = compositor.Active;
            _step = (_step + direction + 2 * _cycle.Count) % _cycle.Count;
            var next = _cycle[_step];
            compositor.Activate (next);
            if (passed is not null && passed != next && _away.Contains (passed))
                compositor.Minimize (passed);
        }
    }
}
