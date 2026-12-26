using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// <c>ext_data_control_manager_v1</c>: clipboard history and the like, which read and set both selections
    /// without a window. As in wlroots, any client of the compositor may.
    /// </summary>
    internal sealed class DataControl
    {
        // A bound on what a client can make us keep.
        private const int MaxTypes = 256;

        private readonly Compositor _compositor;
        private readonly Dictionary<ExtDataControlSourceV1, (List<string> Types, bool Used)> _sources = new ();
        private readonly List<ExtDataControlDeviceV1> _devices = new ();

        public DataControl (Compositor compositor)
        {
            _compositor = compositor;
            compositor.Server.CreateGlobal<ExtDataControlManagerV1> (1, Bind);
            compositor.Clipboard.Changed += () => Tell (_devices, primary: false);
            compositor.PrimarySelection.Changed += () => Tell (_devices, primary: true);
        }

        private void Bind (ExtDataControlManagerV1 manager)
        {
            manager.CreateDataSource += source => {
                _sources[source] = (new List<string> (), false);
                source.Offer += type => {
                    var (types, used) = _sources[source];
                    if (used)
                        source.PostError ((uint) ExtDataControlSourceV1Error.InvalidOffer, "The source is already in use.");
                    else if (types.Count < MaxTypes)
                        types.Add (type);
                };
                source.Destroyed += () => {
                    _sources.Remove (source);
                    _compositor.Clipboard.Withdraw (source);
                    _compositor.PrimarySelection.Withdraw (source);
                };
            };
            manager.GetDataDevice += (device, _) => {
                _devices.Add (device);
                device.Destroyed += () => _devices.Remove (device);
                device.SetSelection += source => Set (device, source, primary: false);
                device.SetPrimarySelection += source => Set (device, source, primary: true);
                Tell ([device], primary: false);
                Tell ([device], primary: true);
            };
        }

        private void Set (ExtDataControlDeviceV1 device, ExtDataControlSourceV1? source, bool primary)
        {
            Offering? offering = null;
            if (source is not null) {
                var (types, used) = _sources[source];
                if (used) {
                    device.PostError ((uint) ExtDataControlDeviceV1Error.UsedSource, "The source is already in use.");
                    return;
                }

                _sources[source] = (types, true);
                offering = new Offering (source, types, source.Send, source.Cancelled);
            }

            if (primary)
                _compositor.PrimarySelection.Set (offering);
            else
                _compositor.Clipboard.Set (offering);
            _compositor.Server.Flush ();
        }

        private void Tell (IEnumerable<ExtDataControlDeviceV1> devices, bool primary)
        {
            foreach (var device in devices) {
                if (device.IsDestroyed || device.Client.IsDisconnected)
                    continue;

                var selection = primary ? _compositor.PrimarySelection.Selection : _compositor.Clipboard.Selection;
                ExtDataControlOfferV1? offer = null;
                if (selection is not null) {
                    offer = _compositor.Server.CreateResource<ExtDataControlOfferV1> (device.Client, device.Version);
                    offer.Receive += (type, fd) => Offering.Deliver (selection,
                        primary ? _compositor.PrimarySelection.Selection : _compositor.Clipboard.Selection, type, fd);
                    device.DataOffer (offer);
                    foreach (var type in selection.Types)
                        offer.Offer (type);
                }

                if (primary)
                    device.PrimarySelection (offer);
                else
                    device.Selection (offer);
            }

            _compositor.Server.Flush ();
        }
    }
}
