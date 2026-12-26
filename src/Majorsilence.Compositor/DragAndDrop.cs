using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;
using SkiaSharp;

namespace Majorsilence.Compositor
{
    // Drag and drop. While a button holds a drag, the pointer belongs to it: the client under it is offered
    // the data instead of hearing of the pointer, and letting go drops it there.
    internal sealed partial class Clipboard
    {
        private const WlDataDeviceManagerDndAction AllActions =
            WlDataDeviceManagerDndAction.Copy | WlDataDeviceManagerDndAction.Move | WlDataDeviceManagerDndAction.Ask;

        private DragState? _drag;

        public bool Dragging => _drag is not null;

        /// <summary>What the pointer looks like, which says what would happen on letting go.</summary>
        public string DragShape => _drag?.Target?.Chosen () switch {
            { Accepted: true, Action: WlDataDeviceManagerDndAction.Copy } => "copy",
            { Accepted: true } => "grabbing",
            // A drag within one program offers nothing to accept.
            _ => _drag is { Source: null, Target: not null } ? "grabbing" : "no-drop"
        };

        private void StartDrag (WlDataDevice device, WlDataSource? source, WlSurface? origin, WlSurface? icon, uint serial)
        {
            // Only from a button held on the client's own surface. Anything else never starts.
            if (_drag is not null || origin is null || !_compositor.Seat.HoldsPress (device.Client, serial)) {
                source?.Cancelled ();
                return;
            }

            DragIcon? picture = null;
            if (icon is not null && _compositor.Find (icon) is { } surface) {
                if (surface.Role is not (null or DragIcon)) {
                    device.PostError ((uint) WlDataDeviceError.Role, "The surface already has another role.");
                    return;
                }

                surface.Role = picture = surface.Role as DragIcon ?? new DragIcon (surface);
                picture.Offset = default;
                surface.EnterOutput ();
            }

            _drag = new DragState (device.Client, source, picture);
            _compositor.CloseAssist ();
            _compositor.Seat.Refresh ();
        }

        /// <summary>The pointer is now over <paramref name="surface"/>, or nothing that could take a drop.</summary>
        public void DragOver (Surface? surface)
        {
            if (_drag is not { } drag)
                return;

            // With no data to offer, only the client dragging can make anything of it.
            if (drag.Source is null && surface?.Resource.Client != drag.Origin)
                surface = null;
            if (surface == drag.Target?.Surface)
                return;

            Leave (drag);
            if (surface is null) {
                _compositor.Seat.ShowDrag (DragShape);
                return;
            }

            var target = drag.Target = new DragTarget (surface);
            var serial = _compositor.Server.NextSerial ();
            var (x, y) = _compositor.Seat.Local (surface);
            foreach (var device in _devices.Where (d => d.Client == surface.Resource.Client && !d.IsDestroyed)) {
                WlDataOffer? offer = null;
                if (drag.Source is { IsDestroyed: false } source)
                    offer = Offer (drag, target, device, source);
                target.Devices.Add (device);
                device.Enter (serial, surface.Resource, x, y, offer);
            }

            _compositor.Seat.ShowDrag (DragShape);
        }

        public void DragMoved (uint time)
        {
            if (_drag?.Target is not { } target)
                return;

            var (x, y) = _compositor.Seat.Local (target.Surface);
            foreach (var device in target.Devices.Where (d => !d.IsDestroyed))
                device.Motion (time, x, y);
        }

        /// <summary>The button was let go: the data is dropped if it is wanted here.</summary>
        public void Drop ()
        {
            if (_drag is not { } drag)
                return;

            var chosen = drag.Target?.Chosen ();
            var wanted = drag.Source is null ? drag.Target is not null : chosen is { Accepted: true } taken
                && (taken.Offer.Version < 3 || taken.Action != 0);
            if (!wanted) {
                CancelDrop ();
                return;
            }

            _drag = null;
            drag.Icon?.Hide ();
            foreach (var device in drag.Target!.Devices.Where (d => !d.IsDestroyed))
                device.Drop ();
            if (chosen is not null) {
                chosen.Dropped = true;
                if (drag.Source is { IsDestroyed: false, Version: >= 3 } source)
                    source.DndDropPerformed ();
            }
        }

        /// <summary>Ends a drag without dropping anything.</summary>
        public void CancelDrop ()
        {
            if (_drag is not { } drag)
                return;

            _drag = null;
            drag.Icon?.Hide ();
            Leave (drag);
            if (drag.Source is { IsDestroyed: false } source)
                source.Cancelled ();
        }

        public void DrawDragIcon (SKCanvas canvas, double x, double y)
        {
            if (_drag?.Icon is { } icon && !icon.Surface.Resource.IsDestroyed)
                icon.Surface.Draw (canvas, (int) x + icon.Offset.X, (int) y + icon.Offset.Y);
        }

        private void SourceGone (WlDataSource source)
        {
            if (_drag?.Source != source)
                return;

            CancelDrop ();
            _compositor.Seat.Refresh ();
        }

        private static void Leave (DragState drag)
        {
            if (drag.Target is not { } target)
                return;

            drag.Target = null;
            foreach (var device in target.Devices.Where (d => !d.IsDestroyed))
                device.Leave ();
        }

        private WlDataOffer Offer (DragState drag, DragTarget target, WlDataDevice device, WlDataSource source)
        {
            var made = _sources[source];
            var offer = _compositor.Server.CreateResource<WlDataOffer> (device.Client, device.Version);
            var taken = new TargetOffer (offer);
            target.Offers.Add (taken);
            var finished = false;
            offer.Accept += (_, type) => {
                if (taken.Dropped)
                    return;

                taken.Accepted = type is not null;
                target.Last = taken;
                if (!source.IsDestroyed)
                    source.Target (type);
                Show ();
            };
            offer.SetActions += (actions, preferred) => {
                if ((actions & ~AllActions) != 0) {
                    offer.PostError ((uint) WlDataOfferError.InvalidActionMask, "There is no such action.");
                    return;
                }

                if (preferred != 0 && ((preferred & actions) != preferred || !System.Numerics.BitOperations.IsPow2 ((uint) preferred))) {
                    offer.PostError ((uint) WlDataOfferError.InvalidAction, "The preferred action must be one of those accepted.");
                    return;
                }

                var action = Negotiate (source.Version < 3 ? WlDataDeviceManagerDndAction.Copy : made.Actions, actions, preferred);
                if (action != taken.Action) {
                    taken.Action = action;
                    if (!source.IsDestroyed && source.Version >= 3)
                        source.Action (action);
                    offer.Action (action);
                }

                target.Last = taken;
                Show ();
            };
            offer.Receive += (type, fd) => {
                if (!source.IsDestroyed)
                    source.Send (type, fd);
                _ = Close (fd);
            };
            offer.Finish += () => {
                if (!taken.Dropped || !taken.Accepted || taken.Action == 0 || finished) {
                    offer.PostError ((uint) WlDataOfferError.InvalidFinish, "There is nothing to finish.");
                    return;
                }

                finished = true;
                if (!source.IsDestroyed && source.Version >= 3)
                    source.DndFinished ();
            };
            offer.Destroyed += () => {
                // Let go of without a word: an old program has its data, a newer one gave up.
                if (!taken.Dropped || finished || source.IsDestroyed || source.Version < 3)
                    return;

                if (offer.Version < 3)
                    source.DndFinished ();
                else
                    source.Cancelled ();
            };
            device.DataOffer (offer);
            foreach (var type in made.Types)
                offer.Offer (type);
            if (offer.Version >= 3)
                offer.SourceActions (source.Version < 3 ? WlDataDeviceManagerDndAction.Copy : made.Actions);
            return offer;

            void Show ()
            {
                if (_drag == drag && drag.Target == target)
                    _compositor.Seat.ShowDrag (DragShape);
            }
        }

        // The one the target would rather have if both allow it, and otherwise the first they both do.
        private static WlDataDeviceManagerDndAction Negotiate (
            WlDataDeviceManagerDndAction source, WlDataDeviceManagerDndAction target, WlDataDeviceManagerDndAction preferred)
        {
            var both = source & target;
            if ((both & preferred) != 0)
                return preferred;

            return (WlDataDeviceManagerDndAction) ((uint) both & (0u - (uint) both));
        }

        private sealed class DragState (WaylandClient origin, WlDataSource? source, DragIcon? icon)
        {
            public WaylandClient Origin { get; } = origin;

            public WlDataSource? Source { get; } = source;

            public DragIcon? Icon { get; } = icon;

            public DragTarget? Target { get; set; }
        }

        // What the pointer is over, and what its client was offered there.
        private sealed class DragTarget (Surface surface)
        {
            public Surface Surface { get; } = surface;

            public List<WlDataDevice> Devices { get; } = new ();

            public List<TargetOffer> Offers { get; } = new ();

            // A client with several seats' devices answers through one of them.
            public TargetOffer? Last { get; set; }

            public TargetOffer? Chosen () => Last ?? Offers.FirstOrDefault ();
        }

        private sealed class TargetOffer (WlDataOffer offer)
        {
            public WlDataOffer Offer { get; } = offer;

            public bool Accepted { get; set; }

            public bool Dropped { get; set; }

            public WlDataDeviceManagerDndAction Action { get; set; }
        }
    }

    /// <summary>The picture of what is being dragged, which follows the pointer.</summary>
    internal sealed class DragIcon (Surface surface) : ISurfaceRole
    {
        public Surface Surface { get; } = surface;

        /// <summary>From the pointer to the picture's top left, as the client has moved it.</summary>
        public SKPointI Offset { get; set; }

        public void Committed (bool attached)
        {
            var moved = Surface.TakeOffset ();
            Offset = new SKPointI (Offset.X + moved.X, Offset.Y + moved.Y);
        }

        public void Hide () => Surface.LeaveOutput ();
    }
}
