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
        }

        public WlDataOffer Proxy { get; }

        public List<string> MimeTypes { get; } = new ();
    }

    // One seat's wl_data_device: keeps track of the offers the compositor makes.
    internal sealed class DataDevice : IDisposable
    {
        private DataOffer? _introduced;
        private DataOffer? _drag;

        public DataDevice (WlDataDevice proxy)
        {
            Proxy = proxy;
            // An offer is introduced, described, and only then said to be a selection or a drag.
            proxy.DataOffer += offer => _introduced = new DataOffer (offer);
            proxy.Selection += offer => {
                Selection?.Proxy.Destroy ();
                Selection = Take (offer);
            };
            // Nothing accepts drops yet; offers still have to be released.
            proxy.Enter += (_, _, _, _, offer) => _drag = Take (offer);
            proxy.Leave += EndDrag;
            proxy.Drop += EndDrag;
        }

        public WlDataDevice Proxy { get; }

        public DataOffer? Selection { get; private set; }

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

        private void EndDrag ()
        {
            _drag?.Proxy.Destroy ();
            _drag = null;
        }
    }
}
