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
        private WlDataSource? _selection;
        private WaylandClient? _focus;

        public Clipboard (Compositor compositor)
        {
            _compositor = compositor;
            compositor.Server.CreateGlobal<WlDataDeviceManager> (3, Bind);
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
                    if (_selection == source) {
                        _selection = null;
                        Offer (_devices.Where (d => d.Client == _focus));
                    }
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

            if (_selection != source)
                _selection?.Cancelled ();
            _selection = source;
            Offer (_devices.Where (d => d.Client == _focus));
            _compositor.Server.Flush ();
        }

        private void Offer (IEnumerable<WlDataDevice> devices)
        {
            foreach (var device in devices) {
                if (device.IsDestroyed || device.Client.IsDisconnected)
                    continue;

                if (_selection is not { IsDestroyed: false } source) {
                    device.Selection (null);
                    continue;
                }

                var offer = _compositor.Server.CreateResource<WlDataOffer> (device.Client, device.Version);
                offer.Receive += (type, fd) => {
                    // libwayland sends a duplicate, so ours is closed either way.
                    if (_selection == source && !source.IsDestroyed)
                        source.Send (type, fd);
                    _ = Close (fd);
                };
                device.DataOffer (offer);
                foreach (var type in _sources[source].Types)
                    offer.Offer (type);
                device.Selection (offer);
            }
        }

        private sealed class DataSource
        {
            public List<string> Types { get; } = new ();

            public WlDataDeviceManagerDndAction Actions { get; set; }
        }

        [LibraryImport ("libc", EntryPoint = "close")]
        private static partial int Close (int descriptor);
    }
}
