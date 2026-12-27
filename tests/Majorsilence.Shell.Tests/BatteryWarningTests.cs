using Xunit;

namespace Majorsilence.Shell.Tests
{
    public class BatteryWarningTests
    {
        [Fact]
        public void ItSpeaksWhenTheBatteryIsLowAndAgainWhenItIsVeryLow ()
        {
            var said = new List<string> ();
            var warning = new BatteryWarning (n => said.Add ($"{n.Summary}: {n.Body}"), _ => said.Add ("withdrawn"));

            warning.Look ((true, 40));
            warning.Look (null);
            Assert.Empty (said);

            warning.Look ((true, 15));
            warning.Look ((true, 14));
            warning.Look ((true, 5));
            warning.Look ((true, 3));
            Assert.Equal (["Battery low: 15% left. Plug in the charger.", "Battery very low: 5% left. Plug in the charger."], said);

            // The charger takes the warning away, and the next time it runs down it is said again.
            warning.Look ((false, 6));
            warning.Look ((false, 7));
            warning.Look ((true, 9));
            Assert.Equal (["withdrawn", "Battery low: 9% left. Plug in the charger."], said.Skip (2));
        }
    }
}
