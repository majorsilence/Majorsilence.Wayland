using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// <c>zwp_primary_selection_device_manager_v1</c>: what is selected, pasted with the middle button. It is
    /// passed on as the clipboard is, and is separate from it.
    /// </summary>
    internal sealed class PrimarySelection
    {
        // A bound on what a client can make us keep.
        private const int MaxTypes = 256;

        private readonly Compositor _compositor;
        private readonly Dictionary<ZwpPrimarySelectionSourceV1, List<string>> _sources = new ();
        private readonly List<ZwpPrimarySelectionDeviceV1> _devices = new ();
        private WaylandClient? _focus;

        /// <summary>What there is to paste, if anything.</summary>
        public Offering? Selection { get; private set; }

        public event Action? Changed;

        public PrimarySelection (Compositor compositor)
        {
            _compositor = compositor;
            compositor.Server.CreateGlobal<ZwpPrimarySelectionDeviceManagerV1> (1, Bind);
        }

        /// <summary>Puts something else there to be pasted.</summary>
        public void Set (Offering? offering)
        {
            if (Selection is { } old && old.Source != offering?.Source)
                old.Cancel ();
            Selection = offering;
            Offer (_devices.Where (d => d.Client == _focus));
            Changed?.Invoke ();
        }

        /// <summary>Its source has gone: if it was what there was to paste, there is nothing now.</summary>
        public void Withdraw (object source)
        {
            if (Selection?.Source != source)
                return;

            Selection = null;
            Offer (_devices.Where (d => d.Client == _focus));
            Changed?.Invoke ();
        }

        /// <summary>The keyboard is going to <paramref name="client"/>, which is told what there is to paste.</summary>
        public void FocusChanged (WaylandClient? client)
        {
            if (client == _focus)
                return;

            _focus = client;
            Offer (_devices.Where (d => d.Client == client));
        }

        private void Bind (ZwpPrimarySelectionDeviceManagerV1 manager)
        {
            manager.CreateSource += source => {
                var types = new List<string> ();
                _sources[source] = types;
                source.Offer += type => {
                    if (types.Count < MaxTypes)
                        types.Add (type);
                };
                source.Destroyed += () => {
                    _sources.Remove (source);
                    Withdraw (source);
                };
            };
            manager.GetDevice += (device, _) => {
                _devices.Add (device);
                device.Destroyed += () => _devices.Remove (device);
                device.SetSelection += (source, _) => Select (device.Client, source);
                if (device.Client == _focus)
                    Offer ([device]);
            };
        }

        private void Select (WaylandClient client, ZwpPrimarySelectionSourceV1? source)
        {
            // Only the client being typed into may change what is pasted.
            if (client != _focus) {
                source?.Cancelled ();
                return;
            }

            Set (source is null ? null : new Offering (source, _sources[source], source.Send, source.Cancelled));
            _compositor.Server.Flush ();
        }

        private void Offer (IEnumerable<ZwpPrimarySelectionDeviceV1> devices)
        {
            foreach (var device in devices) {
                if (device.IsDestroyed || device.Client.IsDisconnected)
                    continue;

                if (Selection is not { } selection) {
                    device.Selection (null);
                    continue;
                }

                var offer = _compositor.Server.CreateResource<ZwpPrimarySelectionOfferV1> (device.Client, device.Version);
                offer.Receive += (type, fd) => Offering.Deliver (selection, Selection, type, fd);
                device.DataOffer (offer);
                foreach (var type in selection.Types)
                    offer.Offer (type);
                device.Selection (offer);
            }
        }
    }
}
