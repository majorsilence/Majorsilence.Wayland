using System.Runtime.InteropServices;

namespace Majorsilence.Wayland.Server
{
    /// <summary>Something besides clients that <see cref="WaylandServer.Dispatch"/> waits for.</summary>
    /// <remarks>
    /// A callback that throws has its source disposed, and the exception is reported as
    /// <see cref="WaylandServer.HandlerFailed"/> describes, with no client.
    /// </remarks>
    public abstract class WaylandEventSource : IDisposable
    {
        private GCHandle _self;

        private protected WaylandEventSource (WaylandServer server)
        {
            Server = server;
            _self = GCHandle.Alloc (this);
        }

        /// <summary>The compositor whose event loop this is part of.</summary>
        public WaylandServer Server { get; }

        /// <summary>True once it has been removed from the event loop.</summary>
        public bool IsDisposed { get; private set; }

        private protected nint Source { get; private set; }

        internal nint Data => GCHandle.ToIntPtr (_self);

        internal void Attach (nint source)
        {
            if (source == 0) {
                var error = Majorsilence.Wayland.LibC.Error ("Adding to the event loop");
                _self.Free ();
                throw error;
            }

            Source = source;
            Server.Track (this);
        }

        /// <summary>Removes it from the event loop. Safe from its own callback.</summary>
        public void Dispose ()
        {
            if (IsDisposed)
                return;

            IsDisposed = true;
            // libwayland does not call a removed source again, even within the same dispatch.
            _ = LibWaylandServer.wl_event_source_remove (Source);
            Server.Untrack (this);
            _self.Free ();
            GC.SuppressFinalize (this);
        }

        private protected void ThrowIfDisposed () => ObjectDisposedException.ThrowIf (IsDisposed, this);

        private protected static T From<T> (nint data) where T : WaylandEventSource => (T) GCHandle.FromIntPtr (data).Target!;

        private protected void Failed (Exception exception)
        {
            Dispose ();
            Server.Failed (null, exception);
        }
    }

    /// <summary>What a watched descriptor is ready for.</summary>
    [Flags]
    public enum WaylandDescriptorEvents
    {
        /// <summary>Nothing.</summary>
        None = 0,

        /// <summary>There is something to read.</summary>
        Readable = 1,

        /// <summary>It can be written to.</summary>
        Writable = 2,

        /// <summary>The other end has closed. Reported whether or not it was asked for.</summary>
        HangUp = 4,

        /// <summary>Something is wrong with it. Reported whether or not it was asked for.</summary>
        Error = 8
    }

    /// <summary>A watched descriptor, from <see cref="WaylandServer.WatchDescriptor"/>.</summary>
    public sealed class WaylandDescriptorSource : WaylandEventSource
    {
        private readonly Action<WaylandDescriptorEvents> _ready;

        internal WaylandDescriptorSource (WaylandServer server, Action<WaylandDescriptorEvents> ready) : base (server) => _ready = ready;

        /// <summary>Changes what is waited for.</summary>
        public void Update (WaylandDescriptorEvents events)
        {
            ThrowIfDisposed ();
            if (LibWaylandServer.wl_event_source_fd_update (Source, (uint) events) != 0)
                throw Majorsilence.Wayland.LibC.Error ("Updating a watched descriptor");
        }

        [UnmanagedCallersOnly]
        internal static int OnReady (int fd, uint mask, nint data)
        {
            var source = From<WaylandDescriptorSource> (data);
            try {
                source._ready ((WaylandDescriptorEvents) mask);
            } catch (Exception ex) {
                source.Failed (ex);
            }

            return 0;
        }
    }

    /// <summary>A one-shot timer, from <see cref="WaylandServer.CreateTimer"/>.</summary>
    public sealed class WaylandTimer : WaylandEventSource
    {
        private readonly Action _elapsed;

        internal WaylandTimer (WaylandServer server, Action elapsed) : base (server) => _elapsed = elapsed;

        /// <summary>
        /// Fires once, <paramref name="delay"/> from now, replacing any earlier start. Call it again from the
        /// callback to repeat.
        /// </summary>
        public void Start (TimeSpan delay)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan (delay, TimeSpan.Zero);
            // libwayland counts whole milliseconds, and takes none to mean stop.
            Arm (checked ((int) Math.Max (1, Math.Ceiling (delay.TotalMilliseconds))));
        }

        /// <summary>Stops it firing.</summary>
        public void Stop () => Arm (0);

        private void Arm (int milliseconds)
        {
            ThrowIfDisposed ();
            if (LibWaylandServer.wl_event_source_timer_update (Source, milliseconds) != 0)
                throw Majorsilence.Wayland.LibC.Error ("Setting a timer");
        }

        [UnmanagedCallersOnly]
        internal static int OnElapsed (nint data)
        {
            var timer = From<WaylandTimer> (data);
            try {
                timer._elapsed ();
            } catch (Exception ex) {
                timer.Failed (ex);
            }

            return 0;
        }
    }
}
