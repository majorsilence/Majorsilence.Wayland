using Majorsilence.Wayland.Protocols;

namespace Majorsilence.Wayland.Windowing
{
    // Another client's data on offer: what it can be had as.
    internal sealed class DataOffer
    {
        public DataOffer (WlDataOffer proxy)
        {
            Proxy = proxy;
            proxy.Offer += type => MimeTypes.Add (type);
            proxy.SourceActions += actions => SourceActions = (DragActions) ((uint) actions & Supported);
            proxy.Action += action => Action = (DragActions) ((uint) action & Supported);
        }

        // Copy and move; "ask" needs a menu this library does not have.
        private const uint Supported = (uint) (DragActions.Copy | DragActions.Move);

        public WlDataOffer Proxy { get; }

        public List<string> MimeTypes { get; } = new ();

        // Compositors too old to say allow copying.
        public DragActions SourceActions { get; private set; } = DragActions.Copy;

        // What the compositor has settled on, from what each side allows.
        public DragActions Action { get; private set; }
    }

    // One seat's wl_data_device: keeps track of the offers the compositor makes, and takes drags to windows.
    internal sealed class DataDevice : IDisposable
    {
        private readonly WindowSystem _system;
        private DataOffer? _introduced;

        // The drag over one of our windows, if any.
        private DataOffer? _offer;
        private Window? _window;
        private uint _serial;
        // Non-null while the pointer is over the window's content, where the application has a say.
        private Drag? _drag;
        private DragActions _accepted;

        public DataDevice (WindowSystem system, WlDataDevice proxy)
        {
            _system = system;
            Proxy = proxy;
            // An offer is introduced, described, and only then said to be a selection or a drag.
            proxy.DataOffer += offer => _introduced = new DataOffer (offer);
            proxy.Selection += offer => {
                Selection?.Proxy.Destroy ();
                Selection = Take (offer);
            };
            proxy.Enter += OnEnter;
            proxy.Motion += (_, x, y) => Move (x, y);
            proxy.Leave += EndDrag;
            proxy.Drop += OnDrop;
        }

        public WlDataDevice Proxy { get; }

        public DataOffer? Selection { get; private set; }

        public void Forget (Window window)
        {
            if (_window != window)
                return;

            _window = null;
            _drag = null;
        }

        public void Dispose ()
        {
            Selection?.Proxy.Destroy ();
            Selection = null;
            EndDrag ();
            if (Proxy.Version >= 2)
                Proxy.Release ();
        }

        private DataOffer? Take (WlDataOffer? offer)
        {
            if (offer is null || _introduced?.Proxy != offer)
                return null;

            var taken = _introduced;
            _introduced = null;
            return taken;
        }

        private void OnEnter (uint serial, WlSurface? surface, double x, double y, WlDataOffer? offer)
        {
            EndDrag ();
            _offer = Take (offer);
            _window = _system.FindWindow (surface);
            _serial = serial;
            Move (x, y);
        }

        private void Move (double x, double y)
        {
            if (_offer is not { } offer)
                return;

            var accept = DragActions.None;
            if (_window is { } window) {
                var (contentX, contentY) = (x - window.Insets.Left, y - window.Insets.Top);
                if (contentX >= 0 && contentY >= 0 && contentX < window.Size.Width && contentY < window.Size.Height) {
                    var drag = _drag ??= new Drag (_system, offer);
                    (drag.X, drag.Y) = (contentX, contentY);
                    drag.Accept = DragActions.None;
                    window.OnDragOver (drag);
                    // The handler may have run a loop that ended this drag.
                    if (_offer != offer)
                        return;
                    accept = drag.Accept & offer.SourceActions;
                } else if (_drag is not null) {
                    _drag = null;
                    window.OnDragLeave ();
                    if (_offer != offer)
                        return;
                }
            }

            Answer (offer, accept);
        }

        private void Answer (DataOffer offer, DragActions accept)
        {
            _accepted = accept;
            offer.Proxy.Accept (_serial, accept != DragActions.None && offer.MimeTypes.Count > 0 ? offer.MimeTypes[0] : null);
            if (offer.Proxy.Version >= 3) {
                var preferred = accept.HasFlag (DragActions.Copy) ? DragActions.Copy : accept;
                offer.Proxy.SetActions ((WlDataDeviceManagerDndAction) accept, (WlDataDeviceManagerDndAction) preferred);
            }
        }

        private void OnDrop ()
        {
            var (offer, window, drag, accepted) = (_offer, _window, _drag, _accepted);
            // Detached first: the handler may show a dialog, and another drag arrive while it is up.
            (_offer, _window, _drag) = (null, null, null);
            if (offer is null)
                return;

            var taken = false;
            try {
                if (window is not null && drag is not null && accepted != DragActions.None) {
                    drag.Accept = accepted;
                    window.OnDrop (drag);
                    taken = drag.Accept != DragActions.None;
                } else {
                    window?.OnDragLeave ();
                }
            } finally {
                if (!offer.Proxy.IsDestroyed) {
                    // Tells the source the transfer succeeded; only allowed once an action is agreed.
                    if (taken && offer.Proxy.Version >= 3 && offer.Action != DragActions.None)
                        offer.Proxy.Finish ();
                    offer.Proxy.Destroy ();
                }
            }
        }

        private void EndDrag ()
        {
            var (offer, window, drag) = (_offer, _window, _drag);
            (_offer, _window, _drag) = (null, null, null);
            if (drag is not null)
                window?.OnDragLeave ();
            offer?.Proxy.Destroy ();
        }
    }
}
