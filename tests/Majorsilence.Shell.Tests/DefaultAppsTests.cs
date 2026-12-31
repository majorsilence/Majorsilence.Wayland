using Majorsilence.Compositor.Tests;
using Majorsilence.Forms;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class DefaultAppsTests : IDisposable
    {
        private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory ("wl-apps");

        public void Dispose () => _directory.Delete (recursive: true);

        private string Write (string name, string content)
        {
            var path = Path.Combine (_directory.FullName, name);
            File.WriteAllText (path, content);
            return path;
        }

        [Fact]
        public void OurFileManagerOpensFoldersUntilAnotherIsChosenAndTheSuiteIsStillTheirs ()
        {
            static string Files (string name) => $"[Desktop Entry]\nType=Application\nName={name}\nExec=run\nMimeType=inode/directory;\n";
            Write (DefaultApps.OwnFiles, Files ("Files"));
            Write ("org.kde.dolphin.desktop", Files ("Dolphin"));
            var session = Write ("majorsilence-mimeapps.list", $"[Default Applications]\ninode/directory={DefaultApps.OwnFiles}\n");
            var system = Write ("system.list", "[Default Applications]\ninode/directory=org.kde.dolphin.desktop\n");
            var apps = new DefaultApps ([session, system], [_directory.FullName], Path.Combine (_directory.FullName, "mimeapps.list"), "en");
            Assert.True (apps.OpensFoldersItself);
            Assert.Equal ("org.kde.dolphin.desktop", apps.FileManager);
            apps.Choose (DefaultApps.Kinds.First (k => k.Name == "File manager"), "org.kde.dolphin.desktop");
            Assert.False (apps.OpensFoldersItself);
        }

        [Fact]
        public void AnotherBrowserIsChosenInSettingsAndTheRestOfTheListStays ()
        {
            static string Browser (string name) => $"[Desktop Entry]\nType=Application\nName={name}\nExec=run %U\nMimeType=x-scheme-handler/https;text/html;\n";
            Write ("fox.desktop", Browser ("Fox"));
            Write ("owl.desktop", Browser ("Owl"));
            Write ("edit.desktop", "[Desktop Entry]\nType=Application\nName=Edit\nExec=edit\nMimeType=text/plain;\n");
            var system = Write ("system.list", "[Default Applications]\nx-scheme-handler/https=fox.desktop\n");
            var own = Write ("mimeapps.list", "[Default Applications]\ntext/plain=edit.desktop\ntext/html=fox.desktop\n[Added Associations]\ntext/plain=edit.desktop;\n");
            var apps = new DefaultApps ([system], [_directory.FullName], own, "en");
            var browser = DefaultApps.Kinds[0];
            Assert.Equal (["Fox", "Owl"], apps.Choices (browser).Select (c => c.Name));
            Assert.Equal ("fox.desktop", apps.Current (browser));

            using var host = new CompositorHost (1280, 800);
            using var backend = new WaylandPlatformBackend (host.ConnectWindows);
            Platform.Backend = backend;
            backend.Initialize ();
            using var window = new SettingsWindow (new Settings (), _ => { }, null, apps: apps);
            window.Show ();
            window.ShowPage (SettingsPage.Apps);
            var shown = window.Devices["app.Web browser"];
            Assert.Equal ("Fox", shown.Text);
            ((Button) window.Devices["app.Web browser.more"]).PerformClick ();
            Assert.Equal ("Owl", shown.Text);
            // Nothing here opens mail, so it is not asked about.
            Assert.False (window.Devices.ContainsKey ("app.Mail"));

            Assert.Equal ("owl.desktop", apps.Current (browser));
            var lines = File.ReadAllLines (own);
            Assert.Contains ("x-scheme-handler/http=owl.desktop", lines);
            Assert.Contains ("text/html=owl.desktop", lines);
            Assert.Contains ("text/plain=edit.desktop", lines);
            Assert.Equal ("text/plain=edit.desktop;", lines[^1]);
        }
    }
}
