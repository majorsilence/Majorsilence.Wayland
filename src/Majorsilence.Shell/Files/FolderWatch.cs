using Majorsilence.Forms.Backends;

namespace Majorsilence.Shell.Files
{
    /// <summary>Says when something in a folder has changed; once for many changes together.</summary>
    internal sealed class FolderWatch (Action changed) : IDisposable
    {
        private const int Settle = 250;

        private readonly IPlatformBackend _here = Platform.Backend;
        private FileSystemWatcher? _watcher;
        private int _waiting;

        /// <summary>Watches this folder from now on, or none.</summary>
        public void Watch (string? folder)
        {
            _watcher?.Dispose ();
            _watcher = null;
            if (folder is null)
                return;

            try {
                var watcher = new FileSystemWatcher (folder) {
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                };
                watcher.Created += Heard;
                watcher.Deleted += Heard;
                watcher.Changed += Heard;
                watcher.Renamed += Heard;
                // More than could be told of one at a time.
                watcher.Error += (_, _) => Heard (watcher, null);
                watcher.EnableRaisingEvents = true;
                _watcher = watcher;
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) {
                // No more can be watched, or it has gone: F5 is left.
            }
        }

        // On a thread of its own.
        private void Heard (object from, FileSystemEventArgs? e)
        {
            if (Interlocked.Exchange (ref _waiting, 1) == 1)
                return;

            _ = Task.Delay (Settle).ContinueWith (_ => _here.Post (() => {
                Volatile.Write (ref _waiting, 0);
                if (_watcher == from)
                    changed ();
            }), TaskScheduler.Default);
        }

        public void Dispose () => Watch (null);
    }
}
