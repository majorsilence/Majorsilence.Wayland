using Majorsilence.Shell;
using Majorsilence.Wayland.Server;

namespace Majorsilence.Compositor
{
    /// <summary>A monitor whose size and rate can be changed.</summary>
    internal interface IScreenModes
    {
        string Name { get; }

        IReadOnlyList<DisplayMode> Modes { get; }

        DisplayMode Mode { get; }

        /// <summary>This and any others, from left to right.</summary>
        IReadOnlyList<string> Screens => [Name];

        /// <summary>False if the monitor has no such mode.</summary>
        bool Use (DisplayMode mode);
    }

    // Another resolution is tried before it is kept: one the monitor cannot show leaves nothing to click on, so it
    // is undone unless somebody says they can see it.
    internal sealed partial class Compositor
    {
        private IScreenModes? _screenModes;
        private DisplayMode? _beforeTrial;
        private WaylandTimer? _trial;

        /// <summary>How long a mode is tried for.</summary>
        public TimeSpan TrialTime { get; set; } = TimeSpan.FromSeconds (15);

        /// <summary>The monitor, where its mode is ours to set.</summary>
        public IScreenModes? ScreenModes {
            get => _screenModes;
            set {
                _screenModes = value;
                ScreenChanged?.Invoke ();
            }
        }

        public ScreenState? ScreenState
            => _screenModes is { } screen ? new ScreenState (screen.Name, screen.Modes, screen.Mode, _beforeTrial is not null, screen.Screens) : null;

        /// <summary>Raised when <see cref="ScreenState"/> changes.</summary>
        public event Action? ScreenChanged;

        /// <summary>The monitor has been changed from outside: plugged, unplugged or set up.</summary>
        public void ScreenWasChanged () => ScreenChanged?.Invoke ();

        public void TryMode (DisplayMode mode)
        {
            if (_screenModes is not { } screen || IsLocked)
                return;

            var before = _beforeTrial ?? screen.Mode;
            if (mode == screen.Mode || !screen.Use (mode))
                return;

            _beforeTrial = before;
            _trial ??= Server.CreateTimer (GiveUpMode);
            _trial.Start (TrialTime);
            ScreenChanged?.Invoke ();
        }

        public void KeepMode ()
        {
            _trial?.Stop ();
            _beforeTrial = null;
            ScreenChanged?.Invoke ();
        }

        /// <summary>Undoes a mode that is being tried, if one is.</summary>
        public void GiveUpMode ()
        {
            _trial?.Stop ();
            if (_beforeTrial is not { } before)
                return;

            _beforeTrial = null;
            _screenModes?.Use (before);
            ScreenChanged?.Invoke ();
        }
    }
}
