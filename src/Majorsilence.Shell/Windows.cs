namespace Majorsilence.Shell
{
    /// <summary>An open window, as the panel lists it.</summary>
    internal sealed record OpenWindow (int Id, string Title, bool Active, bool Urgent = false, bool Minimized = false, string AppId = "");

    /// <summary>What the panel shows of the compositor's windows.</summary>
    /// <param name="Urgent">A bit for every workspace with a window asking to be looked at.</param>
    /// <param name="Workspace">The workspace on screen, from 0.</param>
    /// <param name="Occupied">A bit for every workspace with a window on it.</param>
    /// <param name="Windows">Those of the workspace on screen, in the order they opened.</param>
    internal sealed record WindowList (int Workspace, int Occupied, IReadOnlyList<OpenWindow> Windows, int Urgent = 0);

    /// <summary>
    /// The compositor's windows, for a panel in the same program. Everything here may be used from any thread.
    /// </summary>
    internal interface IWindowList
    {
        /// <summary>As it is now.</summary>
        WindowList Current { get; }

        /// <summary>Raised, on the compositor's thread, when <see cref="Current"/> is another one.</summary>
        event Action? Changed;

        /// <summary>Raises a window and gives it the keyboard; nothing if it has gone.</summary>
        void Activate (int id);

        /// <summary>Puts a window away, or brings it back.</summary>
        void Minimize (int id);

        /// <summary>
        /// Asks a window to close, or with <paramref name="force"/> ends the program it belongs to, with
        /// whatever it had not saved.
        /// </summary>
        void Close (int id, bool force);

        /// <summary>Shows another workspace, from 0.</summary>
        void SwitchWorkspace (int workspace);

        /// <summary>Ends the session, once the windows have closed.</summary>
        void LogOut ();

        /// <summary>Raised, on the compositor's thread, for a shortcut that is the desktop's to act on.</summary>
        event Action<Shortcut>? Asked;

        /// <summary>
        /// Raised, on any thread, when a key has changed a level: with how full it now is, where the one who
        /// changed it knows.
        /// </summary>
        event Action<LevelKind, int?>? Adjusted;

        /// <summary>What of the screen, pointer and keyboard can be changed, as the session was started.</summary>
        Preferences Machine { get; }

        /// <summary>Puts <paramref name="chosen"/> in force, and the rest back to how the session was started.</summary>
        void Configure (Preferences chosen);

        /// <summary>Says whether and how windows are laid out to fill the screen by themselves.</summary>
        void Tile (Tiling how) { }

        /// <summary>Draws again in the colours now in <see cref="Palette.Current"/>.</summary>
        void Restyle ();

        /// <summary>True where the screen's colours can be made warmer.</summary>
        bool CanWarm { get; }

        /// <summary>Warms the screen's colours to a temperature in kelvin, or with 0 leaves them.</summary>
        void Warm (int kelvin);

        /// <summary>Presses a key, by the kernel's number for it, with these modifiers held.</summary>
        void Type (uint code, uint modifiers);

        /// <summary>Tells <paramref name="heard"/>, on the compositor's thread, what the keys type.</summary>
        void ReadKeys (IReadOnlyList<uint> codes, Action<IReadOnlyDictionary<uint, (string Plain, string Shifted)>> heard);

        /// <summary>Sets what keys do what.</summary>
        void Bind (IReadOnlyDictionary<Shortcut, Chord> keys);

        /// <summary>
        /// Gives the next keys pressed that could be a shortcut to <paramref name="heard"/>, on the
        /// compositor's thread, or null if Escape is. A null <paramref name="heard"/> stops asking.
        /// </summary>
        void CaptureShortcut (Action<Chord?>? heard);

        /// <summary>Puts a picture behind everything; empty for what the session was started with.</summary>
        void SetWallpaper (string path) { }

        /// <summary>The monitors and their modes; null where they are not ours to set.</summary>
        ScreenState? Screen => null;

        /// <summary>Raised, on any thread, when <see cref="Screen"/> changes.</summary>
        event Action? ScreenChanged { add { } remove { } }

        /// <summary>Changes a monitor's mode for a short while, after which it goes back unless kept.</summary>
        void TryMode (string monitor, DisplayMode mode) { }

        void KeepMode () { }
    }
}
