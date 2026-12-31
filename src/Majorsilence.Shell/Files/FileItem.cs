using System.Globalization;

namespace Majorsilence.Shell.Files
{
    /// <summary>What a file is, as far as its picture goes.</summary>
    internal enum FileKind { File, Folder, Text, Picture, Sound, Video, Archive, Application, Home, Trash, Drive }

    internal enum FileOrder { Name, Modified, Size, Kind }

    /// <summary>A file or folder to show.</summary>
    /// <param name="Name">What to call it, which for an application is not the file's name.</param>
    /// <param name="Size">In bytes; 0 for a folder.</param>
    internal sealed record FileItem (string Path, string Name, FileKind Kind, long Size, DateTime Modified)
    {
        public bool IsFolder => Kind is FileKind.Folder or FileKind.Home or FileKind.Trash or FileKind.Drive;

        private static readonly Dictionary<string, FileKind> Kinds = Table (
            (FileKind.Text, "txt md log csv json xml yaml yml toml ini conf cfg html css js ts cs c h cpp hpp py rb rs go java sh sql tex rtf pdf doc docx odt ods odp xls xlsx ppt pptx epub"),
            (FileKind.Picture, "png jpg jpeg gif webp bmp svg ico tif tiff avif heic"),
            (FileKind.Sound, "mp3 ogg oga opus flac wav m4a aac wma"),
            (FileKind.Video, "mp4 mkv webm avi mov ogv m4v mpg mpeg wmv"),
            (FileKind.Archive, "zip gz tgz xz bz2 zst 7z rar tar deb rpm iso jar"),
            (FileKind.Application, "desktop appimage"));

        private static Dictionary<string, FileKind> Table (params (FileKind Kind, string Extensions)[] all)
            => all.SelectMany (a => a.Extensions.Split (' ').Select (e => (e, a.Kind))).ToDictionary (p => "." + p.e, p => p.Kind, StringComparer.OrdinalIgnoreCase);

        public static FileItem Of (FileSystemInfo found)
        {
            if (found is DirectoryInfo)
                return new FileItem (found.FullName, found.Name, FileKind.Folder, 0, found.LastWriteTime);

            // A link to nothing is there all the same.
            var size = found is FileInfo { Exists: true } file && (file.Attributes & FileAttributes.ReparsePoint) == 0 ? file.Length : 0;
            return new FileItem (found.FullName, found.Name, Kinds.GetValueOrDefault (found.Extension), size, found.LastWriteTime);
        }

        /// <summary>What is in a folder, unsorted. One that cannot be read throws.</summary>
        public static List<FileItem> In (string folder, bool hidden)
        {
            var items = new List<FileItem> ();
            // Nothing is left out unasked, which the defaults would do.
            foreach (var found in new DirectoryInfo (folder).EnumerateFileSystemInfos ("*", new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false })) {
                if (!hidden && found.Name.StartsWith ('.'))
                    continue;

                try {
                    items.Add (Of (found));
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    // Gone since it was listed.
                }
            }

            return items;
        }

        /// <summary>What is in it and the folders inside whose name has <paramref name="words"/> in it.</summary>
        public static List<FileItem> Search (string folder, string words, bool hidden, int most, CancellationToken cancel)
        {
            var items = new List<FileItem> ();
            var options = new EnumerationOptions {
                // Links are not followed: they can lead round in a ring.
                RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | (hidden ? 0 : FileAttributes.Hidden)
            };
            foreach (var found in new DirectoryInfo (folder).EnumerateFileSystemInfos ("*", options)) {
                if (cancel.IsCancellationRequested || items.Count == most)
                    break;
                if (!found.Name.Contains (words, StringComparison.CurrentCultureIgnoreCase))
                    continue;

                try {
                    items.Add (Of (found));
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    // Gone since it was listed.
                }
            }

            return items;
        }

        /// <summary>Sorted, folders first, with "2" before "10".</summary>
        public static List<FileItem> Sort (IEnumerable<FileItem> items, FileOrder order, bool backwards = false)
        {
            var names = StringComparer.Create (CultureInfo.CurrentCulture, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
            var folders = items.OrderByDescending (i => i.IsFolder);
            var sorted = (order, backwards) switch {
                (FileOrder.Modified, false) => folders.ThenByDescending (i => i.Modified),
                (FileOrder.Modified, true) => folders.ThenBy (i => i.Modified),
                (FileOrder.Size, false) => folders.ThenByDescending (i => i.Size),
                (FileOrder.Size, true) => folders.ThenBy (i => i.Size),
                (FileOrder.Kind, false) => folders.ThenBy (i => System.IO.Path.GetExtension (i.Path), names),
                (FileOrder.Kind, true) => folders.ThenByDescending (i => System.IO.Path.GetExtension (i.Path), names),
                (_, true) => folders.ThenByDescending (i => i.Name, names),
                _ => folders.ThenBy (i => i.Name, names)
            };
            return sorted.ThenBy (i => i.Name, names).ToList ();
        }

        public static string Describe (long bytes)
        {
            string[] units = ["bytes", "KB", "MB", "GB", "TB"];
            var (amount, unit) = ((double) bytes, 0);
            while (amount >= 1000 && unit < units.Length - 1) {
                amount /= 1000;
                unit++;
            }

            return $"{amount.ToString (unit == 0 || amount >= 100 ? "0" : "0.#", CultureInfo.CurrentCulture)} {units[unit]}";
        }
    }
}
