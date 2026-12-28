using System.Runtime.InteropServices;
using Majorsilence.Wayland.Server.Protocols;
using Microsoft.Win32.SafeHandles;

namespace Majorsilence.Compositor
{
    /// <summary>A screen whose colours can be bent, as a night light does.</summary>
    internal interface IGamma
    {
        /// <summary>How many steps each of the three ramps has; zero if they cannot be set.</summary>
        int GammaSize { get; }

        /// <summary>Sets them: the red ramp, then the green, then the blue.</summary>
        bool SetGamma (ReadOnlySpan<ushort> ramps);

        void ResetGamma ();
    }

    // wlr-gamma-control, for night lights.
    internal sealed partial class Compositor
    {
        private ZwlrGammaControlV1? _gammaControl;

        /// <summary>Where colour ramps are set, if anywhere.</summary>
        public IGamma? Gamma { get; set; }

        private void BindGamma (ZwlrGammaControlManagerV1 manager)
            => manager.GetGammaControl += (control, _) => {
                // One program at a time, or they would undo each other.
                if (_gammaControl is not null || Gamma is not { GammaSize: > 0 } gamma) {
                    control.Failed ();
                    return;
                }

                _gammaControl = control;
                control.Destroyed += () => {
                    if (_gammaControl != control)
                        return;

                    _gammaControl = null;
                    gamma.ResetGamma ();
                    // The night light the program had displaced.
                    if (_warmth != 0)
                        ApplyWarmth ();
                };
                control.SetGamma += descriptor => SetGamma (control, gamma, descriptor);
                control.GammaSize ((uint) gamma.GammaSize);
            };

        private void SetGamma (ZwlrGammaControlV1 control, IGamma gamma, int descriptor)
        {
            using var file = new SafeFileHandle (descriptor, ownsHandle: true);
            if (_gammaControl != control)
                return;

            var ramps = new ushort[gamma.GammaSize * 3];
            var bytes = MemoryMarshal.AsBytes (ramps.AsSpan ());
            try {
                // From a file, never a pipe, which the client could leave us waiting on.
                if (RandomAccess.GetLength (file) < bytes.Length || RandomAccess.Read (file, bytes, 0) != bytes.Length) {
                    control.PostError ((uint) ZwlrGammaControlV1Error.InvalidGamma, "The tables are not the size asked for.");
                    return;
                }
            } catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException) {
                control.PostError ((uint) ZwlrGammaControlV1Error.InvalidGamma, "The tables cannot be read.");
                return;
            }

            if (!gamma.SetGamma (ramps)) {
                _gammaControl = null;
                control.Failed ();
            }
        }
    }
}
