using System.Globalization;

namespace Majorsilence.Shell.Files
{
    /// <param name="Path">Where it is now.</param>
    /// <param name="Info">The file that says where it was.</param>
    /// <param name="Original">Where it was.</param>
    internal sealed record Trashed (string Path, string Info, string Original, DateTime Deleted);

    /// <summary>
    /// The trash, as the freedesktop.org specification has it, so shared with other file managers: one in the
    /// person's home, and one at the top of each other disk.
    /// </summary>
    /// <param name="home">The one in the person's home.</param>
    /// <param name="mounts">Where other disks are.</param>
    internal sealed class Trash (string home, Func<IEnumerable<string>> mounts)
    {
        private readonly uint _user = Unix.User ();

        public static Trash Mine ()
        {
            var data = Environment.GetEnvironmentVariable ("XDG_DATA_HOME") is { Length: > 0 } set
                ? set : Path.Combine (Environment.GetFolderPath (Environment.SpecialFolder.UserProfile), ".local", "share");
            return new Trash (Path.Combine (data, "Trash"), Places.Mounts);
        }

        /// <summary>Puts it in the trash. Throws if there is none for the disk it is on, and it is then where it was.</summary>
        public void Put (string path)
        {
            path = Path.TrimEndingDirectorySeparator (Path.GetFullPath (path));
            var status = Unix.Look (path) ?? throw new IOException ("It is not there any more.");
            if ((home + "/").StartsWith (path + "/", StringComparison.Ordinal))
                throw new IOException ("The trash is in it.");

            Directory.CreateDirectory (home, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            var (trash, original) = (home, path);
            if (Unix.Look (home)?.Device != status.Device) {
                var top = Top (path, status.Device);
                if (top == path)
                    throw new IOException ("It is a whole disk.");
                trash = Path.Combine (top, $".Trash-{_user}");
                if (!FileOperations.Exists (trash))
                    Directory.CreateDirectory (trash, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
                if (!Trusted (trash))
                    throw new IOException ("The trash on its disk belongs to somebody else.");
                original = Path.GetRelativePath (top, path);
            }

            var (files, infos) = (Path.Combine (trash, "files"), Path.Combine (trash, "info"));
            Directory.CreateDirectory (files);
            Directory.CreateDirectory (infos);
            var text = "[Trash Info]\nPath=" + string.Join ('/', original.Split ('/').Select (Uri.EscapeDataString))
                + "\nDeletionDate=" + DateTime.Now.ToString ("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture) + "\n";
            var name = Path.GetFileName (path);
            for (var i = 1; ; i++) {
                // The information first, made only if it is not there: that is what takes the name.
                var stem = Path.GetFileNameWithoutExtension (name) is { Length: > 0 } before ? before : name;
                var tried = i == 1 ? name : $"{stem}.{i}{name[stem.Length..]}";
                var (info, target) = (Path.Combine (infos, tried + ".trashinfo"), Path.Combine (files, tried));
                if (FileOperations.Exists (target) || FileOperations.Exists (info))
                    continue;

                using (var stream = new FileStream (info, FileMode.CreateNew))
                    stream.Write (System.Text.Encoding.UTF8.GetBytes (text));
                try {
                    Unix.Rename (path, target);
                    return;
                } catch {
                    File.Delete (info);
                    throw;
                }
            }
        }

        // The highest folder over it on the same disk.
        private static string Top (string path, ulong device)
        {
            while (Path.GetDirectoryName (path) is { } parent && Unix.Look (parent)?.Device == device)
                path = parent;
            return path;
        }

        // Not a link, and not made for us by somebody else on a disk that is shared.
        private bool Trusted (string trash) => Unix.Look (trash) is { Type: Unix.Folder } status && status.Owner == _user;

        /// <summary>What is in it, the latest first.</summary>
        public List<Trashed> List ()
        {
            var all = new List<Trashed> ();
            foreach (var (trash, top) in mounts ().Select (m => (Path.Combine (m, $".Trash-{_user}"), m)).Prepend ((home, "/"))) {
                try {
                    var infos = Path.Combine (trash, "info");
                    if (!Trusted (trash) || !Directory.Exists (infos))
                        continue;

                    foreach (var info in Directory.EnumerateFiles (infos, "*.trashinfo")) {
                        var path = Path.Combine (trash, "files", Path.GetFileNameWithoutExtension (info));
                        if (FileOperations.Exists (path) && Read (info, top) is { } found)
                            all.Add (new Trashed (path, info, found.Original, found.Deleted));
                    }
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    // A disk just taken out, say.
                }
            }

            return all.OrderByDescending (t => t.Deleted).ToList ();
        }

        private static (string Original, DateTime Deleted)? Read (string info, string top)
        {
            string? path = null;
            var deleted = DateTime.MinValue;
            foreach (var line in File.ReadLines (info)) {
                if (path is null && line.StartsWith ("Path=", StringComparison.Ordinal))
                    path = Uri.UnescapeDataString (line[5..]);
                else if (line.StartsWith ("DeletionDate=", StringComparison.Ordinal))
                    _ = DateTime.TryParse (line[13..], CultureInfo.InvariantCulture, DateTimeStyles.None, out deleted);
            }

            // On another disk it is said from the top of that disk, and leads nowhere else.
            return path is not { Length: > 0 } || top != "/" && (Path.IsPathRooted (path) || path.Split ('/').Contains ("..")) ? null
                : (Path.Combine (top, path), deleted);
        }

        /// <summary>Puts it back where it was, or beside what has taken its place.</summary>
        /// <returns>Where it is now.</returns>
        public static string Restore (Trashed item)
        {
            var folder = Path.GetDirectoryName (item.Original) ?? throw new IOException ("It does not say where it was.");
            Directory.CreateDirectory (folder);
            var target = FileOperations.Free (folder, Path.GetFileName (item.Original));
            Unix.Rename (item.Path, target);
            File.Delete (item.Info);
            return target;
        }

        /// <summary>Deletes it for good.</summary>
        public static void Remove (Trashed item)
        {
            FileOperations.Delete (item.Path);
            File.Delete (item.Info);
        }
    }
}
