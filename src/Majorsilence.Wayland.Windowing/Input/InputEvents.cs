namespace Majorsilence.Wayland.Windowing.Input
{
    /// <summary>The modifier keys in effect.</summary>
    [Flags]
    public enum Modifiers
    {
        /// <summary>No modifier.</summary>
        None = 0,
        /// <summary>Shift.</summary>
        Shift = 1,
        /// <summary>Control.</summary>
        Control = 2,
        /// <summary>Alt.</summary>
        Alt = 4,
        /// <summary>The Super, Windows or Command key.</summary>
        Super = 8,
        /// <summary>Caps Lock is on.</summary>
        CapsLock = 16,
        /// <summary>Num Lock is on.</summary>
        NumLock = 32
    }

    /// <summary>A mouse button, numbered with the Linux input event codes.</summary>
    public enum PointerButtonCode : uint
    {
        /// <summary>Left.</summary>
        Left = 0x110,
        /// <summary>Right.</summary>
        Right = 0x111,
        /// <summary>Middle.</summary>
        Middle = 0x112,
        /// <summary>The first side button, usually "back".</summary>
        Back = 0x113,
        /// <summary>The second side button, usually "forward".</summary>
        Forward = 0x114
    }

    /// <summary>The set of buttons held down.</summary>
    [Flags]
    public enum PointerButtons
    {
        /// <summary>None.</summary>
        None = 0,
        /// <summary>Left.</summary>
        Left = 1,
        /// <summary>Right.</summary>
        Right = 2,
        /// <summary>Middle.</summary>
        Middle = 4,
        /// <summary>Back.</summary>
        Back = 8,
        /// <summary>Forward.</summary>
        Forward = 16
    }

    /// <summary>The pointer's position. Coordinates are logical and relative to the window's content.</summary>
    public readonly record struct PointerMove (double X, double Y, Modifiers Modifiers, PointerButtons Buttons);

    /// <summary>A button press or release.</summary>
    public readonly record struct PointerButtonInput (double X, double Y, PointerButtonCode Button, bool Pressed, Modifiers Modifiers, uint Serial);

    /// <summary>A scroll, in wheel notches; positive is down and right. Touchpads send fractions.</summary>
    public readonly record struct ScrollInput (double X, double Y, double DeltaX, double DeltaY, Modifiers Modifiers);

    /// <summary>
    /// A key event. <paramref name="KeySym"/> is the XKB keysym under the current layout,
    /// <paramref name="KeyCode"/> the layout-independent evdev code, and <paramref name="Text"/> what the
    /// press types, if anything.
    /// </summary>
    public readonly record struct KeyInput (uint KeySym, uint KeyCode, string? Text, Modifiers Modifiers, bool IsRepeat);

    /// <summary>What happened to a touch point.</summary>
    public enum TouchPhase
    {
        /// <summary>Touched down.</summary>
        Down,
        /// <summary>Moved.</summary>
        Move,
        /// <summary>Lifted.</summary>
        Up,
        /// <summary>Taken over by the compositor; forget the point.</summary>
        Cancel
    }

    /// <summary>A change to one touch point.</summary>
    public readonly record struct TouchInput (int Id, TouchPhase Phase, double X, double Y);
}
