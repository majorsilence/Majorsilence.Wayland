using System.Diagnostics;
using Majorsilence.Shell.Files;
using Xunit;

namespace Majorsilence.Shell.Tests
{
    [System.Runtime.Versioning.SupportedOSPlatform ("linux")]
    public sealed class FileOperationsTests : IDisposable
    {
        private readonly string _root = Directory.CreateTempSubdirectory ("files").FullName;

        public void Dispose () => Directory.Delete (_root, recursive: true);

        private string File_ (string path, string text = "words")
        {
            var full = Path.Combine (_root, path);
            Directory.CreateDirectory (Path.GetDirectoryName (full)!);
            File.WriteAllText (full, text);
            return full;
        }

        private static List<string> Transfer (IEnumerable<string> paths, string folder, bool move)
            => FileOperations.Transfer (paths, folder, move, cancel: TestContext.Current.CancellationToken);

        private string Folder (string path) => Directory.CreateDirectory (Path.Combine (_root, path)).FullName;

        [Fact]
        public void WhatIsThereIsNeverWrittenOver ()
        {
            var (one, target) = (File_ ("a/notes.tar.txt", "new"), Folder ("b"));
            var old = File_ ("b/notes.tar.txt", "old");
            Assert.Empty (Transfer ([one], target, move: false));
            Assert.Equal ("old", File.ReadAllText (old));
            Assert.Equal ("new", File.ReadAllText (Path.Combine (target, "notes.tar (2).txt")));
            Assert.Empty (Transfer ([one], target, move: true));
            Assert.Equal ("new", File.ReadAllText (Path.Combine (target, "notes.tar (3).txt")));
            Assert.False (File.Exists (one));

            // A link to nothing holds its name too.
            File.CreateSymbolicLink (Path.Combine (target, ".profile"), "/nowhere");
            Assert.Equal (Path.Combine (target, ".profile (2)"), FileOperations.Free (target, ".profile"));
            Assert.Throws<IOException> (() => FileOperations.Rename (old, "notes.tar (2).txt"));
            Assert.Throws<IOException> (() => FileOperations.Rename (old, "../up"));
            Assert.Equal ("old", File.ReadAllText (old));
        }

        [Fact]
        public void AFolderIsCopiedWithItsLinksHiddenFilesAndRights ()
        {
            File_ ("from/.hidden");
            var program = File_ ("from/in/run.sh");
            File.SetUnixFileMode (program, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var outside = File_ ("outside/kept");
            File.CreateSymbolicLink (Path.Combine (_root, "from/link"), Path.Combine (_root, "outside"));
            var target = Folder ("to");
            Assert.Empty (Transfer ([Path.Combine (_root, "from") + "/"], target, move: false));
            Assert.True (File.Exists (Path.Combine (target, "from/.hidden")));
            Assert.Equal (UnixFileMode.UserRead | UnixFileMode.UserExecute, File.GetUnixFileMode (Path.Combine (target, "from/in/run.sh")));
            Assert.Equal (Path.Combine (_root, "outside"), new FileInfo (Path.Combine (target, "from/link")).LinkTarget);

            // Deleting the copy leaves what its link leads to.
            FileOperations.Delete (Path.Combine (target, "from"));
            Assert.True (File.Exists (outside));
        }

        [Fact]
        public void AFolderIsNotPutInsideItself ()
        {
            var kept = File_ ("folder/kept");
            var inner = Folder ("folder/inner");
            var round = Path.Combine (_root, "round");
            File.CreateSymbolicLink (round, inner);
            foreach (var target in new[] { inner, round, Path.Combine (_root, "folder") })
                foreach (var move in new[] { true, false })
                    Assert.Single (Transfer ([Path.Combine (_root, "folder")], target, move));
            Assert.True (File.Exists (kept));
            Assert.Empty (Directory.GetFileSystemEntries (inner));
            // Moved to where it is, it stays; and one of a like name beside it is not inside it.
            Assert.Empty (Transfer ([kept], Path.Combine (_root, "folder"), move: true));
            Assert.Empty (Transfer ([Path.Combine (_root, "folder")], Folder ("folder two"), move: true));
            Assert.True (File.Exists (Path.Combine (_root, "folder two/folder/kept")));
        }

        [Fact]
        public void ALinkToAFolderIsHandledAsTheLinkItIs ()
        {
            var inside = File_ ("real/kept");
            var link = Path.Combine (_root, "link");
            File.CreateSymbolicLink (link, Path.Combine (_root, "real"));
            link = FileOperations.Rename (link, "renamed");
            var target = Folder ("to");
            Assert.Empty (Transfer ([link], target, move: true));
            link = Path.Combine (target, "renamed");
            Assert.Equal (Path.Combine (_root, "real"), new FileInfo (link).LinkTarget);
            var trash = new Trash (Path.Combine (_root, "Trash"), () => []);
            trash.Put (link);
            Assert.Equal (link, Trash.Restore (Assert.Single (trash.List ())));
            FileOperations.Delete (link);
            Assert.False (FileOperations.Exists (link));
            Assert.True (File.Exists (inside));
        }

        [Fact]
        public void APipeIsNotWaitedForAndTheRestIsStillCopied ()
        {
            File_ ("from/a");
            File_ ("from/z");
            using (var made = Process.Start ("mkfifo", [Path.Combine (_root, "from/pipe")]))
                made.WaitForExit ();
            var target = Folder ("to");
            var failed = Assert.Single (Transfer ([Path.Combine (_root, "from"), Path.Combine (_root, "gone")], target, move: false),
                f => f.Contains ("pipe", StringComparison.Ordinal));
            Assert.Contains ("can be copied", failed, StringComparison.Ordinal);
            Assert.True (File.Exists (Path.Combine (target, "from/a")) && File.Exists (Path.Combine (target, "from/z")));
        }

        [Fact]
        public void MovingToAnotherDiskTakesTheOriginalAwayOnlyWhenAllOfItArrived ()
        {
            // Another file system, where there is one: elsewhere there is nothing to try.
            if (!Directory.Exists ("/dev/shm") || Unix.Look ("/dev/shm")?.Device == Unix.Look (_root)?.Device)
                return;

            var there = Directory.CreateDirectory ($"/dev/shm/files-{Guid.NewGuid ():N}").FullName;
            try {
                File_ ("whole/in/a", "kept");
                File_ ("part/a");
                using (var made = Process.Start ("mkfifo", [Path.Combine (_root, "part/pipe")]))
                    made.WaitForExit ();
                Assert.Single (Transfer ([Path.Combine (_root, "whole"), Path.Combine (_root, "part")], there, move: true));
                Assert.False (Directory.Exists (Path.Combine (_root, "whole")));
                Assert.Equal ("kept", File.ReadAllText (Path.Combine (there, "whole/in/a")));
                Assert.True (File.Exists (Path.Combine (_root, "part/a")));

                // The trash of that disk is on that disk, and what is in it goes back.
                var trash = new Trash (Path.Combine (_root, "Trash"), () => ["/dev/shm"]);
                var path = Path.Combine (there, "whole");
                trash.Put (path);
                var item = Assert.Single (trash.List (), t => t.Original == path);
                Assert.StartsWith ("/dev/shm/.Trash-", item.Path, StringComparison.Ordinal);
                Assert.Equal (path, Trash.Restore (item));
                Assert.Equal ("kept", File.ReadAllText (Path.Combine (path, "in/a")));
            } finally {
                Directory.Delete (there, recursive: true);
            }
        }

        [Fact]
        public void TheTrashGivesBackWhatWasPutInIt ()
        {
            var trash = new Trash (Path.Combine (_root, "Trash"), () => []);
            var first = File_ ("x/50% café.txt", "first");
            trash.Put (first);
            Assert.False (File.Exists (first));
            File_ ("x/50% café.txt", "second");
            trash.Put (first);

            var info = File.ReadAllText (Path.Combine (_root, "Trash/info/50% café.txt.trashinfo"));
            Assert.StartsWith ("[Trash Info]\nPath=" + _root + "/x/50%25%20caf%C3%A9.txt\nDeletionDate=", info, StringComparison.Ordinal);
            var both = trash.List ();
            Assert.Equal ([first, first], both.Select (t => t.Original));

            // The folder it was in has gone, and is made again; the second finds its place taken.
            Directory.Delete (Path.Combine (_root, "x"));
            Assert.Equal (first, Trash.Restore (both[0]));
            Assert.Equal (Path.Combine (_root, "x/50% café (2).txt"), Trash.Restore (both[1]));
            Assert.Empty (trash.List ());
            Assert.Empty (Directory.GetFileSystemEntries (Path.Combine (_root, "Trash/info")));

            trash.Put (Path.Combine (_root, "x"));
            Trash.Remove (Assert.Single (trash.List ()));
            Assert.Empty (Directory.GetFileSystemEntries (Path.Combine (_root, "Trash/files")));
            // What the trash itself is in cannot go into it.
            Assert.Throws<IOException> (() => trash.Put (_root));
        }

        [Fact]
        public void FoldersComeFirstAndNumbersInOrder ()
        {
            foreach (var name in new[] { "b10.txt", "b2.txt", "A.png", ".hidden" })
                File_ ("list/" + name);
            Folder ("list/zebra");
            var folder = Path.Combine (_root, "list");
            Assert.Equal (["zebra", "A.png", "b2.txt", "b10.txt"], FileItem.Sort (FileItem.In (folder, hidden: false), FileOrder.Name).Select (i => i.Name));
            Assert.Equal (5, FileItem.In (folder, hidden: true).Count);
            Assert.Equal (FileKind.Picture, FileItem.In (folder, false).Single (i => i.Name == "A.png").Kind);
            Assert.Equal (["b10.txt"], FileItem.Search (_root, "B1", hidden: false, 10, TestContext.Current.CancellationToken).Select (i => i.Name));
        }

        [Fact]
        public void FoldersAreThoseTheSystemNames ()
        {
            string[] lines = ["# a comment", "XDG_DESKTOP_DIR=\"$HOME/Schreibtisch\"", "XDG_MUSIC_DIR=\"/srv/music/\""];
            Assert.Equal ("/home/a/Schreibtisch", Places.Named (lines, "DESKTOP", "/home/a"));
            Assert.Equal ("/srv/music", Places.Named (lines, "MUSIC", "/home/a"));
            Assert.Equal (["/mnt/a", "/mnt/ab"], Places.Outermost (["/mnt/a", "/mnt/a/docker/merged", "/mnt/ab"]));
            Assert.Equal ("/home/a/Videos", Places.Named (lines, "VIDEOS", "/home/a"));
        }

        [Fact]
        public void AProgramFromElsewhereIsNotStartedUntilItIsAllowed ()
        {
            const string text = "[Desktop Entry]\nType=Application\nName=Game\nExec=game\n";
            var (loose, installed) = (File_ ("Desktop/game.desktop", text), File_ ("applications/game.desktop", text));
            var link = Path.Combine (_root, "Desktop/link.desktop");
            File.CreateSymbolicLink (link, installed);
            string[] folders = [Path.Combine (_root, "applications")];
            Assert.False (FileOpener.Program (loose, folders, "en").Allowed);
            Assert.True (FileOpener.Program (link, folders, "en").Allowed);
            FileOpener.Allow (loose);
            Assert.Equal ((true, "Game"), (FileOpener.Program (loose, folders, "en").Allowed, FileOpener.Program (loose, folders, "en").Entry!.Name));
        }
    }
}
