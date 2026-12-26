namespace Majorsilence.Compositor.Hardware
{
    /// <summary>Who lets the compositor at the display and input devices.</summary>
    internal interface ISession : IDisposable
    {
        /// <summary>A descriptor for a device, or a negative number if it may not be had.</summary>
        int Open (string path);

        void Close (int descriptor);

        /// <summary>Readable when <see cref="Dispatch"/> has something to do; negative if it never has.</summary>
        int Descriptor { get; }

        void Dispatch ();

        /// <summary>Raised when the machine's monitor and input go to another console, or come back.</summary>
        event Action<bool>? ActiveChanged;

        /// <summary>Brings another virtual console to the front.</summary>
        void SwitchTo (uint console);

        /// <summary>Sets the backlight of that name, under <c>/sys/class/backlight</c>.</summary>
        void SetBrightness (string device, uint value);

        /// <summary>Raised when the machine is about to sleep (true), and when it has woken.</summary>
        event Action<bool>? Sleeping;

        /// <summary>Raised when something asks for the session to be locked.</summary>
        event Action? LockAsked;

        /// <summary>Asks to be waited for before the machine next sleeps.</summary>
        void HoldSleep ();

        /// <summary>Lets the machine sleep.</summary>
        void AllowSleep ();
    }

    /// <summary>
    /// Opens devices itself, which takes the rights to do so, and silences the console it was started on.
    /// Nothing gives the console back if the process is killed outright: this is for test machines.
    /// </summary>
    internal sealed unsafe class DirectSession : ISession
    {
        private const nuint GetKeyboardMode = 0x4B44, SetKeyboardMode = 0x4B45, SetDisplayMode = 0x4B3A;
        private const int KeyboardOff = 4, TextMode = 0, GraphicsMode = 1;

        private readonly int _console;
        private readonly int _keyboardMode;

        public DirectSession ()
        {
            _console = Native.Open ("/dev/tty", Native.ReadWrite | Native.CloseOnExec);
            int mode;
            // Only a virtual console has a keyboard mode; anything else is left alone.
            if (_console >= 0 && Native.TryControl (_console, GetKeyboardMode, &mode)) {
                _keyboardMode = mode;
                Native.TrySet (_console, SetKeyboardMode, KeyboardOff);
                Native.TrySet (_console, SetDisplayMode, GraphicsMode);
            } else {
                _keyboardMode = -1;
            }
        }

        public int Descriptor => -1;

        public void Dispatch () { }

        // Nothing takes this session's devices away: it cannot switch consoles.
        public event Action<bool>? ActiveChanged { add { } remove { } }

        public void SetBrightness (string device, uint value)
        {
            try {
                File.WriteAllText ($"/sys/class/backlight/{device}/brightness", value.ToString (System.Globalization.CultureInfo.InvariantCulture));
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Console.Error.WriteLine ($"Could not set the brightness: {ex.Message}");
            }
        }

        // Nobody tells a program without logind that the machine is going to sleep.
        public event Action<bool>? Sleeping { add { } remove { } }

        public event Action? LockAsked { add { } remove { } }

        public void HoldSleep ()
        {
        }

        public void AllowSleep ()
        {
        }

        public void SwitchTo (uint console) => Console.Error.WriteLine ("Switching consoles needs --hardware.");

        public int Open (string path) => Native.Open (path, Native.ReadWrite | Native.CloseOnExec | Native.NonBlocking);

        public void Close (int descriptor) => _ = Native.Close (descriptor);

        public void Dispose ()
        {
            if (_console < 0)
                return;

            if (_keyboardMode >= 0) {
                Native.TrySet (_console, SetKeyboardMode, _keyboardMode);
                Native.TrySet (_console, SetDisplayMode, TextMode);
            }

            _ = Native.Close (_console);
        }
    }
}
