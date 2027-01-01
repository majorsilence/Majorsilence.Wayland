using Xunit;

namespace Majorsilence.Shell.Tests
{
    public sealed class DesktopEntryTests : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory ("wl-shell");

        public void Dispose () => _root.Delete (recursive: true);

        private static DesktopEntry? Parse (string body, string language = "en_CA.UTF-8")
            => DesktopEntry.Parse (("[Desktop Entry]\nType=Application\n" + body).Split ('\n'), language);

        private string Folder (string name, params (string File, string Body)[] files)
        {
            var folder = _root.CreateSubdirectory (name).FullName;
            foreach (var (file, body) in files)
                File.WriteAllText (Path.Combine (folder, file), "[Desktop Entry]\nType=Application\n" + body);
            return folder;
        }

        [Fact]
        public void TheCommandIsSplitAndItsFileCodesDropped ()
        {
            var entry = Parse ("Name=Editor\nExec=\"/opt/My Editor/run\" --title \"a \\\"b\\\"\" %U --at=50%% \"\"");

            Assert.Equal (new[] { "/opt/My Editor/run", "--title", "a \"b\"", "--at=50%", "" }, entry!.Command);
        }

        [Fact]
        public void TheNameIsInTheUsersLanguage ()
        {
            const string Body = "Name=Color\nName[en_CA]=Colour\nName[fr]=Couleur\nExec=x";

            Assert.Equal ("Colour", Parse (Body)!.Name);
            Assert.Equal ("Couleur", Parse (Body, "fr_FR.UTF-8")!.Name);
            Assert.Equal ("Color", Parse (Body, "de_DE")!.Name);
        }

        [Theory]
        [InlineData ("Comment=Edit text\nComment[fr]=Modifier du texte\nGenericName=Editor", "Edit text")]
        [InlineData ("GenericName=Editor", "Editor")]
        [InlineData ("Comment=a\nGenericName=Editor", "Editor")]
        [InlineData ("Comment=", "")]
        [InlineData ("", "")]
        public void WhatItIsForIsTheCommentOrElseTheKindOfProgram (string body, string expected)
            => Assert.Equal (expected, Parse ("Name=A\nExec=a\n" + body)!.Description);

        [Fact]
        public void WhatItIsForIsInTheUsersLanguage ()
            => Assert.Equal ("Modifier", Parse ("Name=A\nExec=a\nComment=Edit\nComment[fr]=Modifier", "fr_CA.UTF-8")!.Description);

        [Theory]
        [InlineData ("Name=A\nExec=a\nNoDisplay=true")]
        [InlineData ("Name=A\nExec=a\nHidden=true")]
        [InlineData ("Name=A\nExec=a\nOnlyShowIn=GNOME;")]
        [InlineData ("Name=A")]
        public void WhatIsNotForAMenuIsLeftOut (string body) => Assert.Null (Parse (body));

        [Theory]
        [InlineData ("OnlyShowIn=GNOME;KDE;", true)]
        [InlineData ("OnlyShowIn=GNOME;", false)]
        [InlineData ("NotShowIn=KDE;", false)]
        [InlineData ("NotShowIn=GNOME;", true)]
        [InlineData ("NotShowIn=Majorsilence;", false)]
        [InlineData ("OnlyShowIn=KDE;\nNoDisplay=true", false)]
        public void TheApplicationsOfTheDesktopLeantOnAreOffered (string body, bool offered)
            => Assert.Equal (offered, DesktopEntry.Parse (("[Desktop Entry]\nType=Application\nName=A\nExec=a\n" + body).Split ('\n'), "en", ["KDE"]) is not null);

        [Theory]
        [InlineData ("foot", "foot top")]
        [InlineData ("/usr/bin/konsole", "/usr/bin/konsole -e top")]
        [InlineData ("gnome-terminal", "gnome-terminal -- top")]
        [InlineData ("xfce4-terminal", "xfce4-terminal -x top")]
        public void EachTerminalIsGivenACommandItsOwnWay (string terminal, string expected)
        {
            var start = new DesktopEntry ("Top", ["top"], Terminal: true).StartInfo (terminal);

            Assert.Equal (expected, string.Join (' ', start.ArgumentList.Prepend (start.FileName)));
        }

        [Fact]
        public void OtherSectionsDoNotCount ()
            => Assert.Equal (new[] { "a" }, Parse ("Name=A\nExec=a\n[Desktop Action new]\nName=B\nExec=b")!.Command);

        [Fact]
        public void TheUsersOwnFilesComeFirstAndCanHideOthers ()
        {
            var mine = Folder ("mine", ("a.desktop", "Name=Mine\nExec=a"), ("b.desktop", "Name=B\nExec=b\nHidden=true"));
            var theirs = Folder ("theirs", ("a.desktop", "Name=Theirs\nExec=a"), ("b.desktop", "Name=B\nExec=b"), ("c.desktop", "Name=Also\nExec=c"));

            var names = DesktopEntry.Load ([mine, theirs, Path.Combine (_root.FullName, "absent")], "en").Select (e => e.Name);

            Assert.Equal (new[] { "Also", "Mine" }, names);
        }

        [Fact]
        public void AProgramForATerminalIsStartedInOne ()
        {
            var start = Parse ("Name=Top\nExec=top -d 1\nTerminal=true")!.StartInfo ("foot");

            Assert.Equal ("foot", start.FileName);
            Assert.Equal (new[] { "top", "-d", "1" }, start.ArgumentList);
        }
    }
}
