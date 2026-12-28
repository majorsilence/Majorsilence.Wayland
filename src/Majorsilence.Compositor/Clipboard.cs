using System.Runtime.InteropServices;
using Majorsilence.Wayland.Server;
using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    /// <summary>
    /// <c>wl_data_device_manager</c>: the selection, passed from the client that has it to the one with the
    /// keyboard, and drag and drop.
    /// </summary>
    internal sealed partial class Clipboard
    {
        // A bound on what a client can make us keep.
        private const int MaxTypes = 256;

        private readonly Compositor _compositor;
        private readonly Dictionary<WlDataSource, DataSource> _sources = new ();
        private readonly List<WlDataDevice> _devices = new ();
        private WaylandClient? _focus;

        /// <summary>What there is to paste, if anything.</summary>
        public Offering? Selection { get; private set; }

        public event Action? Changed;

        public Clipboard (Compositor compositor)
        {
            _compositor = compositor;
            compositor.Server.CreateGlobal<WlDataDeviceManager> (3, Bind);
        }

        /// <summary>Puts something else there to be pasted.</summary>
        public void Set (Offering? offering)
        {
            if (Selection is { } old && old.Source != offering?.Source)
                old.Cancel ();
            Put (offering);
            Keep (offering);
            _compositor.Server.Flush ();
        }

        /// <summary>Its source has gone: if it was what there was to paste, what was kept of it takes its place.</summary>
        public void Withdraw (object source)
        {
            if (Selection?.Source != source)
                return;

            var remains = Remains ();
            Forget ();
            Put (remains);
        }

        private void Put (Offering? offering)
        {
            Selection = offering;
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

        private void Bind (WlDataDeviceManager manager)
        {
            manager.CreateDataSource += source => {
                var made = new DataSource ();
                _sources[source] = made;
                source.Offer += type => {
                    if (made.Types.Count < MaxTypes)
                        made.Types.Add (type);
                };
                source.SetActions += actions => {
                    if ((actions & ~AllActions) != 0)
                        source.PostError ((uint) WlDataSourceError.InvalidActionMask, "There is no such action.");
                    else
                        made.Actions = actions;
                };
                source.Destroyed += () => {
                    _sources.Remove (source);
                    SourceGone (source);
                    Withdraw (source);
                };
            };
            manager.GetDataDevice += (device, _) => {
                _devices.Add (device);
                device.Destroyed += () => _devices.Remove (device);
                device.SetSelection += (source, _) => Select (device.Client, source);
                device.StartDrag += (source, origin, icon, serial) => StartDrag (device, source, origin, icon, serial);
                if (device.Client == _focus)
                    Offer ([device]);
            };
        }

        private void Select (WaylandClient client, WlDataSource? source)
        {
            // Only the client being typed into may change what is pasted.
            if (client != _focus) {
                source?.Cancelled ();
                return;
            }

            Set (source is null ? null : new Offering (source, _sources[source].Types, source.Send, source.Cancelled));
            _compositor.Server.Flush ();
        }

        private void Offer (IEnumerable<WlDataDevice> devices)
        {
            foreach (var device in devices) {
                if (device.IsDestroyed || device.Client.IsDisconnected)
                    continue;

                if (Selection is not { } selection) {
                    device.Selection (null);
                    continue;
                }

                var offer = _compositor.Server.CreateResource<WlDataOffer> (device.Client, device.Version);
                offer.Receive += (type, fd) => Offering.Deliver (selection, Selection, type, fd);
                device.DataOffer (offer);
                foreach (var type in selection.Types)
                    offer.Offer (type);
                device.Selection (offer);
            }
        }

        [LibraryImport ("libc", EntryPoint = "close")]
        private static partial int Close (int descriptor);

        private sealed class DataSource
        {
            public List<string> Types { get; } = new ();

            public WlDataDeviceManagerDndAction Actions { get; set; }
        }
    }
}
