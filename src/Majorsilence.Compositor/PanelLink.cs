using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Majorsilence.Shell;
using Majorsilence.Wayland.Server;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// What the panel, on its own thread, knows of the windows and can ask of them. Make and dispose it on the
    /// compositor's thread.
    /// </summary>
    internal sealed partial class PanelLink : IWindowList, IDisposable
    {
        private readonly Compositor _compositor;
        private readonly ConcurrentQueue<Action> _asked = new ();
        private readonly Lock _closing = new ();
        private readonly WaylandDescriptorSource _source;
        private readonly int _wake;
        private volatile WindowList _current = new (0, 0, []);
        private bool _closed;

        public PanelLink (Compositor compositor)
        {
            _compositor = compositor;
            // EFD_CLOEXEC | EFD_NONBLOCK
            _wake = EventDescriptor (0, 0x80000 | 0x800);
            if (_wake < 0)
                throw new IOException ($"eventfd failed: error {Marshal.GetLastPInvokeError ()}");
            _source = compositor.Server.WatchDescriptor (_wake, WaylandDescriptorEvents.Readable, _ => Answer ());
            compositor.Presented += Look;
            compositor.Bindings.Desktop = does => Asked?.Invoke (does);
            compositor.Adjusted += Tell;
            compositor.ScreenChanged += LookAtScreen;
            _screen = compositor.ScreenState;
            Look ();
        }

        public WindowList Current => _current;

        public event Action? Changed;

        public event Action<Shortcut>? Asked;

        public event Action<LevelKind, int?>? Adjusted;

        private void Tell (LevelKind kind, int? percent) => Adjusted?.Invoke (kind, percent);

        // Set before the desktop's thread is started, and not after.
        public Preferences Machine => _compositor.Machine;

        public void Configure (Preferences chosen) => Ask (() => _compositor.Configure?.Invoke (chosen.Over (_compositor.Machine)));

        public void Tile (Tiling how) => Ask (() => _compositor.Tiling = how);

        public void Restyle () => Ask (_compositor.ScheduleFrame);

        private volatile ScreenState? _screen;

        public ScreenState? Screen => _screen;

        public event Action? ScreenChanged;

        public void TryMode (string monitor, DisplayMode mode) => Ask (() => _compositor.TryMode (monitor, mode));

        public void KeepMode () => Ask (_compositor.KeepMode);

        private void LookAtScreen ()
        {
            _screen = _compositor.ScreenState;
            ScreenChanged?.Invoke ();
        }

        public void SetWallpaper (string path) => Ask (() => _compositor.ChooseWallpaper?.Invoke (path));

        public bool CanWarm => _compositor.CanWarm;

        public void Warm (int kelvin) => Ask (() => _compositor.Warm (kelvin));

        public void Type (uint code, uint modifiers) => Ask (() => {
            // The lock screen is typed at with the keyboard.
            if (!_compositor.IsLocked)
                _compositor.Seat.Type (code, modifiers);
        });

        public void ReadKeys (IReadOnlyList<uint> codes, Action<IReadOnlyDictionary<uint, (string Plain, string Shifted)>> heard)
            => Ask (() => heard (codes.ToDictionary (c => c, _compositor.Seat.Characters)));

        public void Bind (IReadOnlyDictionary<Shortcut, Chord> keys)
        {
            var copy = keys.ToDictionary ();
            Ask (() => _compositor.Bindings.Keys = copy);
        }

        public void CaptureShortcut (Action<Chord?>? heard) => Ask (() => _compositor.Bindings.Capture = heard);

        public void Activate (int id) => Ask (() => {
            if (_compositor.IsLocked || _compositor.Toplevels.Find (w => w.Id == id) is not { } window)
                return;

            _compositor.DismissGrab ();
            _compositor.CloseAssist ();
            // A second click on the button of the window in use puts it away.
            if (_compositor.Active == window)
                _compositor.Minimize (window);
            else
                _compositor.Activate (window);
        });

        public void Minimize (int id) => Ask (() => {
            if (_compositor.IsLocked || _compositor.Toplevels.Find (w => w.Id == id) is not { } window)
                return;

            _compositor.DismissGrab ();
            if (window.Minimized)
                _compositor.Activate (window);
            else
                _compositor.Minimize (window);
        });

        public void Close (int id, bool force) => Ask (() => {
            if (_compositor.IsLocked || _compositor.Toplevels.Find (w => w.Id == id) is not { } window)
                return;

            _compositor.DismissGrab ();
            // A window of this program's cannot be ended without ending the desktop with it.
            if (force && window.ProcessId > 1 && window.ProcessId != Environment.ProcessId) {
                Processes.End (window.ProcessId, force: true);
                window.Disconnect ();
            } else {
                window.Close ();
            }
        });

        public void SwitchWorkspace (int workspace) => Ask (() => {
            if (!_compositor.IsLocked)
                _compositor.SwitchWorkspace (workspace);
        });

        public void LogOut () => Ask (_compositor.LogOut);

        public void Dispose ()
        {
            lock (_closing) {
                if (_closed)
                    return;

                _closed = true;
                _compositor.Presented -= Look;
                _compositor.Bindings.Desktop = null;
                _compositor.Adjusted -= Tell;
                _compositor.ScreenChanged -= LookAtScreen;
                _source.Dispose ();
                _ = Close (_wake);
            }
        }

        private void Ask (Action action)
        {
            lock (_closing) {
                if (_closed)
                    return;

                _asked.Enqueue (action);
                ulong one = 1;
                _ = Write (_wake, in one, sizeof (ulong));
            }
        }

        private void Answer ()
        {
            _ = Read (_wake, out _, sizeof (ulong));
            while (_asked.TryDequeue (out var action))
                action ();
        }

        // Every change to the windows is followed by a frame. Most frames change nothing, and cost nothing here.
        private void Look ()
        {
            var (occupied, urgent) = (0, 0);
            for (var i = 0; i < Compositor.WorkspaceCount; i++) {
                var there = _compositor.WindowsOn (i);
                occupied |= there.Count > 0 ? 1 << i : 0;
                for (var j = 0; j < there.Count; j++)
                    urgent |= there[j].Urgent ? 1 << i : 0;
            }

            var windows = _compositor.Toplevels;
            var last = _current;
            if (last.Workspace == _compositor.Workspace && last.Occupied == occupied && last.Urgent == urgent && Same (windows, last.Windows))
                return;

            _current = new WindowList (_compositor.Workspace, occupied, Listed (windows), urgent);
            Changed?.Invoke ();
        }

        // Apart from Look, which would otherwise allocate for this on every frame.
        private static OpenWindow[] Listed (List<Toplevel> windows)
            => windows.Select (w => new OpenWindow (w.Id, Name (w), w == windows[^1] && !w.Minimized, w.Urgent, w.Minimized, w.AppId)).OrderBy (w => w.Id).ToArray ();

        private static bool Same (List<Toplevel> windows, IReadOnlyList<OpenWindow> listed)
        {
            if (windows.Count != listed.Count)
                return false;

            for (var i = 0; i < windows.Count; i++) {
                var (window, found) = (windows[i], false);
                for (var j = 0; j < listed.Count && !found; j++)
                    found = listed[j].Id == window.Id && listed[j].Title == Name (window) && listed[j].Active == (i == windows.Count - 1 && !window.Minimized) && listed[j].Urgent == window.Urgent
                        && listed[j].Minimized == window.Minimized && listed[j].AppId == window.AppId;
                if (!found)
                    return false;
            }

            return true;
        }

        private static string Name (Toplevel window)
            => window.Title.Length > 0 ? window.Title : window.AppId.Length > 0 ? window.AppId : "Window";

        [LibraryImport ("libc", EntryPoint = "eventfd", SetLastError = true)]
        private static partial int EventDescriptor (uint initial, int flags);

        [LibraryImport ("libc", EntryPoint = "write")]
        private static partial nint Write (int fd, in ulong value, nint count);

        [LibraryImport ("libc", EntryPoint = "read")]
        private static partial nint Read (int fd, out ulong value, nint count);

        [LibraryImport ("libc", EntryPoint = "close")]
        private static partial int Close (int fd);
    }
}
