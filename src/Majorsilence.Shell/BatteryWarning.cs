namespace Majorsilence.Shell
{
    /// <summary>Says when the battery is nearly out: once when it is low, and again when it is very low.</summary>
    internal sealed class BatteryWarning (Action<Notification> post, Action<uint> withdraw)
    {
        /// <summary>One no program's notification will have, as theirs count up from 1.</summary>
        public const uint Id = uint.MaxValue;

        private const int Low = 15, VeryLow = 5;

        // The lowest level already spoken of since it was last on charge.
        private int _said = 100;

        /// <summary>Looks at the battery: what <see cref="Battery.Measure"/> makes of it.</summary>
        public void Look ((bool Draining, int Percent)? battery)
        {
            if (battery is not { Draining: true } now) {
                if (_said < 100)
                    withdraw (Id);
                _said = 100;
                return;
            }

            var level = now.Percent <= VeryLow ? VeryLow : now.Percent <= Low ? Low : 100;
            if (level >= _said)
                return;

            _said = level;
            post (new Notification (Id, "Power", level == VeryLow ? "Battery very low" : "Battery low",
                $"{now.Percent}% left. Plug in the charger.", [], Critical: true, Expires: null));
        }
    }
}
