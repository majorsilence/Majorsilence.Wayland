using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // Screen locking (ext-session-lock). From the moment a lock is asked for until its owner unlocks it, only
    // that client's lock surfaces are drawn or given input. A lock program that dies leaves the screen locked;
    // another may then take over.
    internal sealed partial class Compositor
    {
        private SessionLock? _lock;

        public bool IsLocked => _lock is not null;

        /// <summary>True once nothing of the session is shown, as the lock program has been told.</summary>
        public bool IsSecured => _lock is { Confirmed: true };

        /// <summary>Raised when <see cref="IsSecured"/> becomes true.</summary>
        public event Action? SessionLocked;

        // That of the screen the pointer is on, if it has one.
        private Surface? LockTarget
            => _lock?.Surfaces.Where (s => s.IsMapped).OrderBy (s => s.Output == OutputAt (Seat.PointerPosition)).LastOrDefault ()?.Surface;

        private void BindSessionLock (ExtSessionLockManagerV1 manager)
            => manager.Lock += resource => {
                var requested = new SessionLock (resource);
                resource.GetLockSurface += (created, wlSurface, wlOutput) => AddLockSurface (requested, created, wlSurface, wlOutput);
                resource.UnlockAndDestroy += () => Unlock (requested);
                resource.DestroyRequest += () => {
                    if (_lock != requested)
                        return;

                    if (requested.Confirmed)
                        resource.PostError ((uint) ExtSessionLockV1Error.InvalidDestroy, "A locked session must be unlocked first.");
                    else
                        Release ();   // Thought better of it before hearing that the screen was locked.
                };

                // Someone alive already holds it.
                if (_lock is { Resource.IsDestroyed: false }) {
                    resource.Finished ();
                    return;
                }

                _lock = requested;
                DismissPopups ();
                Seat.Locked ();
                ScheduleFrame ();
            };

        // Only once the screen no longer shows anything else is the client told that it is locked.
        private void ConfirmLock ()
        {
            if (_lock is { Confirmed: false, Resource.IsDestroyed: false } pending) {
                pending.Confirmed = true;
                pending.Resource.Locked ();
                SessionLocked?.Invoke ();
            }
        }

        private void Unlock (SessionLock requested)
        {
            if (!requested.Confirmed) {
                requested.Resource.PostError ((uint) ExtSessionLockV1Error.InvalidUnlock, "The session was never reported locked.");
                return;
            }

            if (_lock == requested)
                Release ();
        }

        private void Release ()
        {
            _lock = null;
            Seat.Refresh ();
            ScheduleFrame ();
        }

        private void AddLockSurface (SessionLock owner, ExtSessionLockSurfaceV1 resource, WlSurface wlSurface, WlOutput wlOutput)
        {
            var surface = Find (wlSurface)!;
            if (surface.Role is not null) {
                owner.Resource.PostError ((uint) ExtSessionLockV1Error.Role, "The surface already has a role.");
                return;
            }

            if (surface.HasBuffer) {
                owner.Resource.PostError ((uint) ExtSessionLockV1Error.AlreadyConstructed, "The surface already has a buffer.");
                return;
            }

            // For a screen that has just gone: it is never configured, so never shown.
            if (Find (wlOutput) is not { } output)
                return;

            if (owner.Surfaces.Any (s => s.Output == output)) {
                owner.Resource.PostError ((uint) ExtSessionLockV1Error.DuplicateOutput, "The output already has a lock surface.");
                return;
            }

            var created = new LockSurface (this, owner, resource, surface, output);
            surface.Role = created;
            owner.Surfaces.Add (created);
            created.Configure ();
        }

        /// <summary>One request to lock, and the surfaces it shows.</summary>
        internal sealed class SessionLock (ExtSessionLockV1 resource)
        {
            public ExtSessionLockV1 Resource { get; } = resource;

            /// <summary>True once the client has been told the screen is locked.</summary>
            public bool Confirmed { get; set; }

            public List<LockSurface> Surfaces { get; } = new ();
        }
    }
}
