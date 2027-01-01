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

        /// <summary>True while a drag has the pointer. One begun by an X11 program leaves it with that program.</summary>
        public bool Dragging => _drag is { Foreign: false };

        /// <summary>What the pointer looks like, which says what would happen on letting go.</summary>
        public string DragShape => _drag?.Target?.Chosen () switch {
            { Accepted: true, Action: WlDataDeviceManagerDndAction.Copy } => "copy",
            { Accepted: true } => "grabbing",
            // A drag within one program offers nothing to accept.
            _ => _drag is { Source: null, Target: not null } ? "grabbing" : "no-drop"
        };

        public bool HasForeignDrag => _drag is { Foreign: true };

        /// <summary>A drag an X11 program has begun, which it goes on following the pointer for itself.</summary>
        public void StartForeignDrag (IDragSource source, WaylandClient origin)
        {
            CancelDrop ();
            _drag = new DragState (origin, source, null, foreign: true);
        }

        /// <summary>Gives up an X11 program's drag, if one is under way.</summary>
        public void EndForeignDrag ()
        {
            if (_drag is { Foreign: true })
                CancelDrop ();
        }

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

            _drag = new DragState (device.Client, source is null ? null : new WaylandDragSource (source, _sources[source]), picture,
                foreign: false);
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
                Show (drag);
                return;
            }

            var target = drag.Target = new DragTarget (surface);
            // The X server hears of drags in X's own way, from whoever stands between.
            if (!drag.Foreign && surface.Resource.Client == _compositor.XWaylandClient) {
                if (drag.Source is { IsGone: false } carried && _compositor.XDragTarget is { } x11) {
                    var taken = new TargetOffer (3);
                    if (x11.Enter (surface, carried, taken, () => Show (drag))) {
                        target.Offers.Add (taken);
                        target.X11 = x11;
                    }
                }

                Show (drag);
                return;
            }

            var serial = _compositor.Server.NextSerial ();
            var (x, y) = _compositor.Seat.Local (surface);
            foreach (var device in _devices.Where (d => d.Client == surface.Resource.Client && !d.IsDestroyed)) {
                WlDataOffer? offer = null;
                if (drag.Source is { IsGone: false } source)
                    offer = Offer (drag, target, device, source);
                target.Devices.Add (device);
                device.Enter (serial, surface.Resource, x, y, offer);
            }

            Show (drag);
        }

        // An X11 program shows for itself how its drag is going.
        private void Show (DragState drag)
        {
            if (_drag == drag && !drag.Foreign)
                _compositor.Seat.ShowDrag (DragShape);
        }

        public void DragMoved (uint time)
        {
            if (_drag?.Target is not { } target)
                return;

            target.X11?.Moved ();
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
                && (taken.Version < 3 || taken.Action != 0);
            if (!wanted) {
                CancelDrop ();
                return;
            }

            _drag = null;
            drag.Icon?.Hide ();
            foreach (var device in drag.Target!.Devices.Where (d => !d.IsDestroyed))
                device.Drop ();
            drag.Target.X11?.Drop ();
            if (chosen is not null) {
                chosen.Dropped = true;
                if (drag.Source is { IsGone: false, Version: >= 3 } source)
                    source.DropPerformed ();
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
            if (drag.Source is { IsGone: false } source)
                source.Cancelled ();
        }

        public void DrawDragIcon (SKCanvas canvas, double x, double y)
        {
            if (_drag?.Icon is { } icon && !icon.Surface.Resource.IsDestroyed)
                icon.Surface.Draw (canvas, (int) x + icon.Offset.X, (int) y + icon.Offset.Y);
        }

        /// <summary>Where that is, if there is one.</summary>
        public SKRect? DragIconArea (double x, double y)
            => _drag?.Icon is { Surface: { Resource.IsDestroyed: false, Content: not null } } icon
                ? SKRect.Create ((int) x + icon.Offset.X, (int) y + icon.Offset.Y, icon.Surface.Size.Width, icon.Surface.Size.Height) : null;

        private void SourceGone (WlDataSource source)
        {
            if (_drag?.Source is not WaylandDragSource gone || gone.Resource != source)
                return;

            CancelDrop ();
            _compositor.Seat.Refresh ();
        }

        private static void Leave (DragState drag)
        {
            if (drag.Target is not { } target)
                return;

            drag.Target = null;
            target.X11?.Leave ();
            foreach (var device in target.Devices.Where (d => !d.IsDestroyed))
                device.Leave ();
        }

        private WlDataOffer Offer (DragState drag, DragTarget target, WlDataDevice device, IDragSource source)
        {
            var offer = _compositor.Server.CreateResource<WlDataOffer> (device.Client, device.Version);
            var taken = new TargetOffer (offer.Version);
            target.Offers.Add (taken);
            var finished = false;
            offer.Accept += (_, type) => {
                if (taken.Dropped)
                    return;

                taken.Accepted = type is not null;
                target.Last = taken;
                if (!source.IsGone)
                    source.Target (type);
                Changed ();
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

                var action = Negotiate (source.Version < 3 ? WlDataDeviceManagerDndAction.Copy : source.Actions, actions, preferred);
                if (action != taken.Action) {
                    taken.Action = action;
                    if (!source.IsGone && source.Version >= 3)
                        source.Action (action);
                    offer.Action (action);
                }

                target.Last = taken;
                Changed ();
            };
            offer.Receive += (type, fd) => {
                if (!source.IsGone)
                    source.Send (type, fd);
                _ = Close (fd);
            };
            offer.Finish += () => {
                if (!taken.Dropped || !taken.Accepted || taken.Action == 0 || finished) {
                    offer.PostError ((uint) WlDataOfferError.InvalidFinish, "There is nothing to finish.");
                    return;
                }

                finished = true;
                if (!source.IsGone && source.Version >= 3)
                    source.Finished ();
            };
            offer.Destroyed += () => {
                // Let go of without a word: an old program has its data, a newer one gave up.
                if (!taken.Dropped || finished || source.IsGone || source.Version < 3)
                    return;

                if (offer.Version < 3)
                    source.Finished ();
                else
                    source.Cancelled ();
            };
            device.DataOffer (offer);
            foreach (var type in source.Types)
                offer.Offer (type);
            if (offer.Version >= 3)
                offer.SourceActions (source.Version < 3 ? WlDataDeviceManagerDndAction.Copy : source.Actions);
            return offer;

            void Changed ()
            {
                if (drag.Target == target)
                    Show (drag);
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

        private sealed class WaylandDragSource (WlDataSource resource, DataSource made) : IDragSource
        {
            public WlDataSource Resource { get; } = resource;

            public IReadOnlyList<string> Types => made.Types;

            public WlDataDeviceManagerDndAction Actions => made.Actions;

            public uint Version => Resource.Version;

            public bool IsGone => Resource.IsDestroyed;

            public void Target (string? type) => Resource.Target (type);

            public void Action (WlDataDeviceManagerDndAction action) => Resource.Action (action);

            public void Send (string type, int descriptor) => Resource.Send (type, descriptor);

            public void DropPerformed () => Resource.DndDropPerformed ();

            public void Finished () => Resource.DndFinished ();

            public void Cancelled () => Resource.Cancelled ();
        }

        private sealed class DragState (WaylandClient origin, IDragSource? source, DragIcon? icon, bool foreign)
        {
            public bool Foreign { get; } = foreign;

            public WaylandClient Origin { get; } = origin;

            public IDragSource? Source { get; } = source;

            public DragIcon? Icon { get; } = icon;

            public DragTarget? Target { get; set; }
        }

        // What the pointer is over, and what its client was offered there.
        private sealed class DragTarget (Surface surface)
        {
            public Surface Surface { get; } = surface;

            public List<WlDataDevice> Devices { get; } = new ();

            public List<TargetOffer> Offers { get; } = new ();

            // Set where it is an X11 window underneath, which has no devices.
            public IXDragTarget? X11 { get; set; }

            // A client with several seats' devices answers through one of them.
            public TargetOffer? Last { get; set; }

            public TargetOffer? Chosen () => Last ?? Offers.FirstOrDefault ();
        }
    }

    // What one being dragged over has said of it.
    internal sealed class TargetOffer (uint version)
    {
        public uint Version { get; } = version;

        public bool Accepted { get; set; }

        public bool Dropped { get; set; }

        public WlDataDeviceManagerDndAction Action { get; set; }
    }

    /// <summary>What is being dragged, and whoever is dragging it: a Wayland client, or an X11 program.</summary>
    internal interface IDragSource
    {
        IReadOnlyList<string> Types { get; }

        WlDataDeviceManagerDndAction Actions { get; }

        uint Version { get; }

        bool IsGone { get; }

        void Target (string? type);

        void Action (WlDataDeviceManagerDndAction action);

        /// <summary>Asks for the data to be written to a descriptor, which stays the caller's.</summary>
        void Send (string type, int descriptor);

        void DropPerformed ();

        void Finished ();

        void Cancelled ();
    }

    /// <summary>X11 windows, as somewhere a Wayland client's drag can go.</summary>
    internal interface IXDragTarget
    {
        /// <summary>False if the window under the pointer takes no drops.</summary>
        bool Enter (Surface surface, IDragSource source, TargetOffer taken, Action changed);

        void Moved ();

        void Drop ();

        void Leave ();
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
