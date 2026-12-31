using System.Diagnostics;
using Majorsilence.Forms.Backends;
using Majorsilence.Forms.Wayland;
using Majorsilence.Wayland.Windowing;

namespace Majorsilence.Shell.Files
{
    /// <summary>What can be done with files, for the file window and the desktop alike.</summary>
    /// <param name="ask">Shows a question.</param>
    /// <param name="start">Starts a program; says what went wrong.</param>
    /// <param name="program">How to start an application.</param>
    internal sealed class FileWork (Trash trash, Action<AskWindow> ask, Func<ProcessStartInfo, string?> start, Func<DesktopEntry, ProcessStartInfo> program) : IDisposable
    {
        private CancellationTokenSource? _stop;
        private HashSet<string> _cut = [];

        /// <summary>Said of what is being done, or of what went wrong.</summary>
        public event Action<string>? Told;

        /// <summary>Said of what went wrong, as well.</summary>
        public event Action<string>? Failed;

        private void Fail (string text)
        {
            Told?.Invoke (text);
            Failed?.Invoke (text);
        }

        /// <summary>Something has been done: look again, and choose these.</summary>
        public event Action<IReadOnlyList<string>>? Done;

        /// <summary>Copying or the like is under way.</summary>
        public bool Busy => _stop is not null;

        public Trash Trash => trash;

        /// <summary>Those cut here and not yet pasted.</summary>
        public IReadOnlySet<string> Cut => _cut;

        /// <summary>Asks what is under way to stop.</summary>
        public void Stop () => _stop?.Cancel ();

        // What is under way lets go of it.
        public void Dispose () => Stop ();

        /// <summary>Opens a file. Folders are for the caller.</summary>
        public void Open (FileItem item)
        {
            string? failed;
            if (item.Path.EndsWith (".desktop", StringComparison.OrdinalIgnoreCase)
                && FileOpener.Program (item.Path, DesktopEntry.Folders (), Environment.GetEnvironmentVariable ("LANG") ?? "en") is ({ } entry, var allowed)) {
                if (!allowed) {
                    ask (new AskWindow ("Start a program?", $"\"{entry.Name}\" starts a program: {string.Join (' ', entry.Command)}. Only start it if you know where it came from.",
                        "Allow and start", _ => {
                            Try (() => FileOpener.Allow (item.Path));
                            if (start (program (entry)) is { } wrong)
                                Fail ($"{entry.Name} could not be started: {wrong}");
                            else
                                Told?.Invoke ($"Starting {entry.Name}");
                        }));
                    return;
                }

                failed = start (program (entry));
            } else {
                failed = start (FileOpener.Default (item.Path));
            }

            if (failed is null)
                Told?.Invoke ($"Opening {item.Name}");
            else
                Fail ($"{item.Name} could not be opened: {failed}");
        }

        public void Copy (IReadOnlyList<FileItem> items, bool cut)
        {
            if (items.Count == 0)
                return;

            var paths = items.Select (i => i.Path).ToArray ();
            WaylandApplication.SetClipboardFiles (new CopiedFiles (paths, cut));
            _cut = cut ? paths.ToHashSet (StringComparer.Ordinal) : [];
            Told?.Invoke ($"{Count (items.Count)} {(cut ? "to move" : "copied")}: paste where wanted");
            Done?.Invoke (paths);
        }

        private static string Count (int items) => items == 1 ? "1 item" : $"{items} items";

        public void Paste (string folder)
        {
            if (WaylandApplication.GetClipboardFiles () is not { } files) {
                Fail ("There are no files to paste");
                return;
            }

            // Once moved, they are not where the clipboard says.
            Bring (files.Paths, folder, files.Move, files.Move ? Majorsilence.Forms.Clipboard.Clear : null);
            _cut = [];
        }

        /// <summary>Copies or moves files into a folder, while the window goes on.</summary>
        public void Bring (IReadOnlyList<string> paths, string folder, bool move, Action? then = null)
        {
            if (Busy) {
                Fail ("Wait for what is being done to finish");
                return;
            }

            var stop = _stop = new CancellationTokenSource ();
            var here = Platform.Backend;
            var doing = move ? "Moving" : "Copying";
            Told?.Invoke ($"{doing} {Count (paths.Count)}…");
            var said = 0L;
            _ = Task.Run (() => {
                List<string> failed;
                var before = Names (folder);
                try {
                    failed = FileOperations.Transfer (paths, folder, move, name => {
                        // Not for each of ten thousand files.
                        if (Environment.TickCount64 - said < 150)
                            return;
                        said = Environment.TickCount64;
                        here.Post (() => {
                            if (_stop == stop)
                                Told?.Invoke ($"{doing} {name}…");
                        });
                    }, stop.Token);
                } catch (Exception ex) {
                    // Whatever it is, the window is not to be left waiting.
                    failed = [ex.Message];
                }

                var arrived = Names (folder).Except (before).ToArray ();
                here.Post (() => {
                    _stop = null;
                    stop.Dispose ();
                    if (failed.Count == 0)
                        then?.Invoke ();
                    Done?.Invoke (arrived);
                    if (failed.Count == 0)
                        Told?.Invoke ($"{Count (paths.Count)} {(move ? "moved" : "copied")}");
                    else
                        Fail (failed.Count == 1 ? failed[0] : $"{failed.Count} things went wrong. The first: {failed[0]}");
                });
            });
        }

        private static HashSet<string> Names (string folder)
        {
            try {
                return Directory.GetFileSystemEntries (folder, "*", new EnumerationOptions { AttributesToSkip = 0 }).ToHashSet (StringComparer.Ordinal);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                return [];
            }
        }

        public void ToTrash (IReadOnlyList<FileItem> items)
        {
            if (items.Count == 0)
                return;

            var left = new List<FileItem> ();
            var why = string.Empty;
            foreach (var item in items) {
                try {
                    trash.Put (item.Path);
                } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                    left.Add (item);
                    why = ex.Message;
                }
            }

            Done?.Invoke ([]);
            if (left.Count == 0) {
                Told?.Invoke ($"{Count (items.Count)} moved to the trash");
                return;
            }

            Told?.Invoke ($"{Count (left.Count)} could not be put in the trash: {why}");
            Delete (left, $"{What (left)} cannot be put in the trash. Delete for good instead? This cannot be undone.");
        }

        private static string What (IReadOnlyList<FileItem> items) => items.Count == 1 ? $"\"{items[0].Name}\"" : Count (items.Count);

        /// <summary>Asks, then deletes for good.</summary>
        public void Delete (IReadOnlyList<FileItem> items, string? question = null)
        {
            if (items.Count == 0)
                return;

            ask (new AskWindow ("Delete for good?", question ?? $"Delete {What (items)} for good? This cannot be undone.", "Delete", _ => {
                var in_ = trash.List ().ToDictionary (t => t.Path, StringComparer.Ordinal);
                Each (items.Select (i => i.Path).ToArray (), "deleted", path => {
                    if (in_.TryGetValue (path, out var trashed))
                        Trash.Remove (trashed);
                    else
                        FileOperations.Delete (path);
                });
            }, danger: true));
        }

        public void Restore (IReadOnlyList<FileItem> items)
        {
            var in_ = trash.List ().ToDictionary (t => t.Path, StringComparer.Ordinal);
            Each (items.Select (i => i.Path).Where (in_.ContainsKey).ToArray (), "put back", path => Trash.Restore (in_[path]));
        }

        public void EmptyTrash ()
        {
            var all = trash.List ();
            if (all.Count > 0)
                ask (new AskWindow ("Empty the trash?", $"Delete {Count (all.Count)} in the trash for good? This cannot be undone.", "Empty",
                    _ => Each (all, "deleted", Trash.Remove), danger: true));
        }

        // Large folders take a while to delete, and the window is not to stop for it.
        private void Each<T> (IReadOnlyList<T> all, string done, Action<T> act)
        {
            if (Busy) {
                Fail ("Wait for what is being done to finish");
                return;
            }

            var stop = _stop = new CancellationTokenSource ();
            var here = Platform.Backend;
            _ = Task.Run (() => {
                var (count, failed) = (0, string.Empty);
                foreach (var one in all) {
                    if (stop.IsCancellationRequested)
                        break;
                    try {
                        act (one);
                        count++;
                    } catch (Exception ex) {
                        failed = ex.Message;
                    }
                }

                here.Post (() => {
                    _stop = null;
                    stop.Dispose ();
                    Done?.Invoke ([]);
                    if (failed.Length == 0)
                        Told?.Invoke ($"{Count (count)} {done}");
                    else
                        Fail ($"{count} of {all.Count} {done}: {failed}");
                });
            });
        }

        public void Rename (FileItem item)
            => ask (new AskWindow ("Rename", $"A new name for \"{Path.GetFileName (item.Path)}\"", "Rename", name => {
                string? now = null;
                if (Try (() => now = FileOperations.Rename (item.Path, name)))
                    Done?.Invoke ([now!]);
            }, Path.GetFileName (item.Path)));

        public void NewFolder (string folder)
            => ask (new AskWindow ("New folder", "What to call it", "Create", name => {
                var path = Path.Combine (folder, name);
                if (FileOperations.Exists (path))
                    Fail ($"There is a \"{name}\" here already");
                else if (Try (() => Directory.CreateDirectory (path)))
                    Done?.Invoke ([path]);
            }, Path.GetFileName (FileOperations.Free (folder, "New folder"))));

        private bool Try (Action act)
        {
            try {
                act ();
                return true;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Fail (ex.Message);
                return false;
            }
        }
    }
}
