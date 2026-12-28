namespace Majorsilence.Compositor
{
    /// <summary>Warmer colours, by the monitor's colour ramps: the picture itself, and so screenshots, are unchanged.</summary>
    internal sealed partial class Compositor
    {
        private int _warmth;

        /// <summary>True where the monitor's colours can be changed.</summary>
        public bool CanWarm => Gamma is { GammaSize: > 1 };

        /// <summary>Colours the screen as a light of <paramref name="kelvin"/> would, or not at all for 0.</summary>
        public void Warm (int kelvin)
        {
            if (_warmth == kelvin)
                return;

            _warmth = kelvin;
            ApplyWarmth ();
        }

        // A program that has taken the colour ramps for itself keeps them until it lets go.
        private void ApplyWarmth ()
        {
            if (_gammaControl is not null || Gamma is not { GammaSize: > 1 } gamma)
                return;

            if (_warmth == 0)
                gamma.ResetGamma ();
            else
                gamma.SetGamma (Ramps (gamma.GammaSize, _warmth));
        }

        /// <summary>Red, green and blue ramps, one after the other, for light of a colour temperature.</summary>
        internal static ushort[] Ramps (int size, int kelvin)
        {
            // Tanner Helland's fit to the colour of a black body, for temperatures up to daylight.
            var t = Math.Clamp (kelvin, 1000, 6600) / 100.0;
            var green = Math.Clamp ((99.4708 * Math.Log (t) - 161.1196) / 255, 0, 1);
            var blue = t <= 19 ? 0 : Math.Clamp ((138.5177 * Math.Log (t - 10) - 305.0448) / 255, 0, 1);
            var ramps = new ushort[size * 3];
            for (var i = 0; i < size; i++) {
                var straight = i * (double) ushort.MaxValue / (size - 1);
                ramps[i] = (ushort) straight;
                ramps[size + i] = (ushort) (straight * green);
                ramps[2 * size + i] = (ushort) (straight * blue);
            }

            return ramps;
        }
    }
}
