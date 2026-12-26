using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class BatteryTests : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory ("wl-battery");

        public void Dispose () => _directory.Delete (recursive: true);

        private void Supply (string name, params (string File, string Text)[] files)
        {
            var folder = _directory.CreateSubdirectory (name);
            foreach (var (file, text) in files)
                File.WriteAllText (Path.Combine (folder.FullName, file), text + "\n");
        }

        [Fact]
        public void TheMachinesOwnBatteriesAreSpokenFor ()
        {
            string? Describe () => Battery.Describe (_directory.FullName);

            Supply ("AC", ("type", "Mains"));
            Supply ("mouse", ("type", "Battery"), ("scope", "Device"), ("capacity", "5"));
            Assert.Null (Describe ());

            Supply ("BAT0", ("type", "Battery"), ("capacity", "80"), ("status", "Discharging"));
            Assert.Equal ("Battery 80%", Describe ());

            Supply ("BAT1", ("type", "Battery"), ("capacity", "40"), ("status", "Charging"));
            Assert.Equal ("Charging 60%", Describe ());
        }
    }
}
