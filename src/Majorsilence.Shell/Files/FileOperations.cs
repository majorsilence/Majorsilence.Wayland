namespace Majorsilence.Shell.Files
{
    /// <summary>
    /// Copying, moving and deleting. Nothing is ever written over: what would land on something of the same name is
    /// given another.
    /// </summary>
    internal static class FileOperations
    {
        // rename(2) across file systems.
        private const int CrossDevice = 18;

        /// <summary>Whether there is something of that name, a broken link included.</summary>
        public static bool Exists (string path) => Unix.Look (path) is not null;

        /// <summary>A path in the folder that is not taken: "Name.txt", or else "Name (2).txt".</summary>
        public static string Free (string folder, string name)
        {
            var path = Path.Combine (folder, name);
            // A name that is all extension, such as ".profile", has none.
            var stem = Path.GetFileNameWithoutExtension (name) is { Length: > 0 } before ? before : name;
            var extension = name[stem.Length..];
            for (var i = 2; Exists (path); i++)
                path = Path.Combine (folder, $"{stem} ({i}){extension}");
            return path;
        }

        /// <summary>What is wrong with a name for a file, or null.</summary>
        public static string? Wrong (string name)
            => name.Length == 0 ? "It needs a name." : name is "." or ".." ? "That name is taken by the system."
                : name.Contains ('/', StringComparison.Ordinal) || name.Contains ('\0', StringComparison.Ordinal) ? "A name cannot have a / in it."
                : System.Text.Encoding.UTF8.GetByteCount (name) > 255 ? "That name is too long." : null;

        /// <summary>Gives it another name, beside where it is. Throws if that is taken.</summary>
        public static string Rename (string path, string name)
        {
            if (Wrong (name) is { } wrong)
                throw new IOException (wrong);

            var target = Path.Combine (Path.GetDirectoryName (path)!, name);
            if (target == path)
                return path;
            if (Exists (target))
                throw new IOException ($"There is a \"{name}\" here already.");

            Unix.Rename (path, target);
            return target;
        }

        /// <summary>
        /// Copies or moves files and folders into <paramref name="folder"/>. What fails is said, and the rest is
        /// still done.
        /// </summary>
        /// <param name="progress">Told each name as it comes to it.</param>
        /// <returns>What went wrong, a line for each.</returns>
        public static List<string> Transfer (IEnumerable<string> paths, string folder, bool move, Action<string>? progress = null, CancellationToken cancel = default)
        {
            var failed = new List<string> ();
            foreach (var path in paths) {
                var name = Path.GetFileName (Path.TrimEndingDirectorySeparator (path));
                try {
                    cancel.ThrowIfCancellationRequested ();
                    progress?.Invoke (name);
                    One (Path.TrimEndingDirectorySeparator (path), name, folder, move, failed, progress, cancel);
                } catch (OperationCanceledException) {
                    failed.Add ("Stopped before everything was done.");
                    break;
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    failed.Add ($"{name}: {ex.Message}");
                }
            }

            return failed;
        }

        private static void One (string path, string name, string folder, bool move, List<string> failed, Action<string>? progress, CancellationToken cancel)
        {
            if (Unix.Look (path) is not { } status)
                throw new IOException ("It is not there any more.");

            var isFolder = status.Type == Unix.Folder;
            var into = Unix.Real (folder);
            if (isFolder && (into + "/").StartsWith (Unix.Real (path) + "/", StringComparison.Ordinal))
                throw new IOException ("A folder cannot be put inside itself.");
            // It is where it is wanted.
            if (move && Unix.Real (Path.GetDirectoryName (path)!) == into)
                return;

            var target = Free (folder, name);
            if (move && Unix.Look (into)?.Device == status.Device) {
                try {
                    Unix.Rename (path, target);
                    return;
                } catch (IOException ex) when (ex.HResult == CrossDevice) {
                    // The same disk mounted twice: copied, then.
                }
            }

            var before = failed.Count;
            Copy (path, target, failed, progress, cancel);
            // Only when every part of it has arrived.
            if (move && failed.Count == before)
                Delete (path);
        }

        private static void Copy (string path, string target, List<string> failed, Action<string>? progress, CancellationToken cancel)
        {
            cancel.ThrowIfCancellationRequested ();
            switch (Unix.Look (path)?.Type) {
                case Unix.Link:
                    File.CreateSymbolicLink (target, new FileInfo (path).LinkTarget!);
                    break;
                case Unix.Folder:
                    Directory.CreateDirectory (target);
                    foreach (var inside in Directory.GetFileSystemEntries (path, "*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false })) {
                        try {
                            Copy (inside, Path.Combine (target, Path.GetFileName (inside)), failed, progress, cancel);
                        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                            failed.Add ($"{inside}: {ex.Message}");
                        }
                    }

                    // Last, as a folder that may not be written to could not have been filled.
                    File.SetUnixFileMode (target, File.GetUnixFileMode (path));
                    break;
                case Unix.RegularFile:
                    progress?.Invoke (Path.GetFileName (path));
                    try {
                        File.Copy (path, target, overwrite: false);
                    } catch (IOException) when (Unix.Look (target)?.Type == Unix.RegularFile) {
                        // Half a file, from a disk that filled up, would pass for the whole.
                        File.Delete (target);
                        throw;
                    }

                    break;
                case null:
                    throw new IOException ("It is not there any more.");
                default:
                    // Reading a pipe would wait for ever.
                    throw new IOException ("It is not a file that can be copied.");
            }
        }

        /// <summary>Deletes it for good. What a link points to is left alone.</summary>
        public static void Delete (string path)
        {
            if (Unix.Look (path)?.Type == Unix.Folder)
                Directory.Delete (path, recursive: true);
            else
                File.Delete (path);
        }
    }
}
