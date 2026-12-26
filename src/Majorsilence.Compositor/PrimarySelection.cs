using System.Runtime.InteropServices;
using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// <c>zwp_primary_selection_device_manager_v1</c>: what is selected, pasted with the middle button. It is
    /// passed on as the clipboard is, and is separate from it.
    /// </summary>
    internal sealed partial class PrimarySelection
    {
        // A bound on what a client can make us keep.
        private const int MaxTypes = 256;

        private readonly Compositor _compositor;
        private readonly Dictionary<ZwpPrimarySelectionSourceV1, List<string>> _sources = new ();
        private readonly List<ZwpPrimarySelectionDeviceV1> _devices = new ();
        private ZwpPrimarySelectionSourceV1? _selection;
        private WaylandClient? _focus;

        public PrimarySelection (Compositor compositor)
        {
            _compositor = compositor;
            compositor.Server.CreateGlobal<ZwpPrimarySelectionDeviceManagerV1> (1, Bind);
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
                    if (_selection == source) {
                        _selection = null;
                        Offer (_devices.Where (d => d.Client == _focus));
                    }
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

            if (_selection != source)
                _selection?.Cancelled ();
            _selection = source;
            Offer (_devices.Where (d => d.Client == _focus));
            _compositor.Server.Flush ();
        }

        private void Offer (IEnumerable<ZwpPrimarySelectionDeviceV1> devices)
        {
            foreach (var device in devices) {
                if (device.IsDestroyed || device.Client.IsDisconnected)
                    continue;

                if (_selection is not { IsDestroyed: false } source) {
                    device.Selection (null);
                    continue;
                }

                var offer = _compositor.Server.CreateResource<ZwpPrimarySelectionOfferV1> (device.Client, device.Version);
                offer.Receive += (type, fd) => {
                    // libwayland sends a duplicate, so ours is closed either way.
                    if (_selection == source && !source.IsDestroyed)
                        source.Send (type, fd);
                    _ = Close (fd);
                };
                device.DataOffer (offer);
                foreach (var type in _sources[source])
                    offer.Offer (type);
                device.Selection (offer);
            }
        }

        [LibraryImport ("libc", EntryPoint = "close")]
        private static partial int Close (int descriptor);
    }
}
