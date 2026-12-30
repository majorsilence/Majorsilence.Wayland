using Majorsilence.Shell;
using Majorsilence.Wayland.Server;

namespace Majorsilence.Compositor
{
    /// <summary>Monitors whose size and rate can be changed.</summary>
    internal interface IScreenModes
    {
        /// <summary>From left to right.</summary>
        IReadOnlyList<MonitorState> Monitors { get; }

        /// <summary>False if there is no such monitor, or it has no such mode.</summary>
        bool Use (string monitor, DisplayMode mode);
    }

    // Another resolution is tried before it is kept: one the monitor cannot show leaves nothing to click on, so it
    // is undone unless somebody says they can see it.
    internal sealed partial class Compositor
    {
        private IScreenModes? _screenModes;
        private (string Monitor, DisplayMode Mode)? _beforeTrial;
        private WaylandTimer? _trial;

        /// <summary>How long a mode is tried for.</summary>
        public TimeSpan TrialTime { get; set; } = TimeSpan.FromSeconds (15);

        /// <summary>The monitors, where their modes are ours to set.</summary>
        public IScreenModes? ScreenModes {
            get => _screenModes;
            set {
                _screenModes = value;
                ScreenChanged?.Invoke ();
            }
        }

        public ScreenState? ScreenState
            => _screenModes is { } screen ? new ScreenState (screen.Monitors, _beforeTrial?.Monitor) : null;

        /// <summary>Raised when <see cref="ScreenState"/> changes.</summary>
        public event Action? ScreenChanged;

        /// <summary>The monitors have been changed from outside: plugged, unplugged or set up.</summary>
        public void ScreenWasChanged () => ScreenChanged?.Invoke ();

        public void TryMode (string monitor, DisplayMode mode)
        {
            if (_screenModes is not { } screens || IsLocked)
                return;

            // One at a time.
            if (_beforeTrial is { } trial && trial.Monitor != monitor)
                GiveUpMode ();
            if (screens.Monitors.FirstOrDefault (m => m.Name == monitor) is not { } state)
                return;

            var before = _beforeTrial ?? (monitor, state.Mode);
            if (mode == state.Mode || !screens.Use (monitor, mode))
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

        private void GiveUpMode ()
        {
            _trial?.Stop ();
            if (_beforeTrial is not { } before)
                return;

            _beforeTrial = null;
            _screenModes?.Use (before.Monitor, before.Mode);
            ScreenChanged?.Invoke ();
        }
    }
}
