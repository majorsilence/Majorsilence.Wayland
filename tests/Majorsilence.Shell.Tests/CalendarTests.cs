using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class CalendarTests : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory ("wl-calendar");

        public void Dispose () => _directory.Delete (recursive: true);

        private string Write (string name, string content)
        {
            var path = Path.Combine (_directory.FullName, name);
            File.WriteAllText (path, content);
            return path;
        }

        [Fact]
        public void TheDefaultIsTheFirstListedThatIsInstalled ()
        {
            Write ("cal.desktop", "[Desktop Entry]\nType=Application\nName=Dates\nExec=dates %U\nNoDisplay=true\n");
            var own = Write ("own.list", "[Added Associations]\ntext/calendar=other.desktop\n[Default Applications]\ntext/plain=edit.desktop\n");
            var system = Write ("system.list", "[Default Applications]\ntext/calendar=gone.desktop;cal.desktop;\n");
            string[] folders = [_directory.FullName];

            var found = Calendar.Default ([Path.Combine (_directory.FullName, "none.list"), own, system], folders, "en");

            Assert.Equal ("Dates", found?.Name);
            Assert.Equal (["dates"], found!.Command);
            Assert.Null (Calendar.Default ([own], folders, "en"));
        }
    }
}
