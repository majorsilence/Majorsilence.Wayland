namespace Majorsilence.Compositor.Hardware
{
    /// <summary>A graphics card, and what is plugged into it.</summary>
    internal sealed unsafe class DrmCard : IDisposable
    {
        private readonly ISession _session;
        private readonly int _card;

        private DrmCard (ISession session, int card, string path)
        {
            _session = session;
            _card = card;
            Path = path;
        }

        /// <summary>Its device node, such as <c>/dev/dri/card0</c>.</summary>
        public string Path { get; }

        /// <summary>Readable when <see cref="Dispatch"/> has something to do.</summary>
        public int Descriptor => _card;

        /// <summary>The first card with a monitor connected.</summary>
        public static DrmCard Open (ISession session)
        {
            var cards = Directory.Exists ("/dev/dri") ? Directory.GetFiles ("/dev/dri", "card*") : [];
            Array.Sort (cards, StringComparer.Ordinal);
            foreach (var path in cards) {
                var card = session.Open (path);
                if (card < 0)
                    continue;
                if (Monitors (card).Count > 0)
                    return new DrmCard (session, card, path);

                session.Close (card);
            }

            throw new IOException (cards.Length == 0 ? "There is no graphics card in /dev/dri." : "No graphics card with a connected monitor could be opened.");
        }

        /// <summary>Reads what the card has to say, and passes it on to whichever of its displays it is about.</summary>
        public void Dispatch (IReadOnlyList<DrmDisplay> displays)
        {
            var events = stackalloc byte[1024];
            var length = (int) Native.Read (_card, events, 1024);
            for (var offset = 0; offset + 8 <= length;) {
                var type = *(uint*) (events + offset);
                var size = (int) *(uint*) (events + offset + 4);
                if (size < 8)
                    break;

                // struct drm_event_vblank: after the header, which controller, as we said with the flip; then when,
                // and which frame.
                if (type == Drm.FlipComplete && size >= 28) {
                    var crtc = *(ulong*) (events + offset + 8);
                    displays.FirstOrDefault (d => d.Crtc == crtc)?.Flipped (
                        *(uint*) (events + offset + 16), *(uint*) (events + offset + 20), *(uint*) (events + offset + 24));
                }

                offset += size;
            }
        }

        public void Dispose () => _session.Close (_card);

        /// <summary>
        /// Every connected monitor there is a controller for, in the order they are to lie from left to right:
        /// external ones first, as the built-in one may be shut away under a lid.
        /// </summary>
        public List<DrmDisplay.Monitor> Scan () => Monitors (_card);

        private static List<DrmDisplay.Monitor> Monitors (int card)
        {
            var monitors = new List<DrmDisplay.Monitor> ();
            var wanted = new List<(uint Current, IReadOnlyList<uint> Possible)> ();
            var resources = new Drm.CardResources ();
            if (!Native.TryControl (card, Drm.GetResources, &resources))
                return monitors;

            var crtcs = new uint[resources.CrtcCount];
            var connectors = new uint[resources.ConnectorCount];
            fixed (uint* crtcList = crtcs, connectorList = connectors) {
                resources = new Drm.CardResources {
                    Crtcs = (ulong) crtcList,
                    CrtcCount = (uint) crtcs.Length,
                    Connectors = (ulong) connectorList,
                    ConnectorCount = (uint) connectors.Length
                };
                if (!Native.TryControl (card, Drm.GetResources, &resources))
                    return monitors;
            }

            foreach (var id in connectors) {
                // With no room for modes, the kernel looks at the monitor afresh and says how many there are.
                var connector = new Drm.Connector { Id = id };
                if (!Native.TryControl (card, Drm.GetConnector, &connector) || connector.Connection != Drm.Connected || connector.ModeCount == 0)
                    continue;

                var modes = new Drm.Mode[connector.ModeCount];
                var encoders = new uint[connector.EncoderCount];
                fixed (Drm.Mode* modeList = modes)
                fixed (uint* encoderList = encoders) {
                    connector = new Drm.Connector {
                        Id = id,
                        Modes = (ulong) modeList,
                        ModeCount = (uint) modes.Length,
                        Encoders = (ulong) encoderList,
                        EncoderCount = (uint) encoders.Length
                    };
                    if (!Native.TryControl (card, Drm.GetConnector, &connector))
                        continue;
                }

                var mode = modes.FirstOrDefault (m => (m.Type & Drm.PreferredMode) != 0, modes[0]);
                // LVDS, eDP and DSI are how a laptop's or tablet's own screen is wired.
                var built_in = connector.Type is 7 or 14 or 16;
                monitors.Add (new DrmDisplay.Monitor (id, 0, mode, ConnectorName (connector.Type, connector.TypeId), built_in) { Modes = modes });
                wanted.Add (Controllers (card, connector.EncoderId, encoders, crtcs));
            }

            // More monitors than controllers leaves the last without.
            var given = Share (wanted);
            return monitors.Select ((m, i) => m with { Crtc = given[i] }).Where (m => m.Crtc != 0).OrderBy (m => m.BuiltIn).ToList ();
        }

        // The controller already driving a connector, or 0, and all that can.
        private static (uint Current, IReadOnlyList<uint> Possible) Controllers (int card, uint current, uint[] encoders, uint[] crtcs)
        {
            var encoder = new Drm.Encoder { Id = current };
            var driving = current != 0 && Native.TryControl (card, Drm.GetEncoder, &encoder) ? encoder.CrtcId : 0;
            var possible = new List<uint> ();
            foreach (var id in encoders) {
                encoder = new Drm.Encoder { Id = id };
                if (!Native.TryControl (card, Drm.GetEncoder, &encoder))
                    continue;

                for (var i = 0; i < crtcs.Length; i++)
                    if ((encoder.PossibleCrtcs & (1u << i)) != 0 && !possible.Contains (crtcs[i]))
                        possible.Add (crtcs[i]);
            }

            return (driving, possible);
        }

        /// <summary>
        /// Gives each monitor a controller of its own: the one it has where that can be, and as many of them one as
        /// can have one. 0 for one that is left without.
        /// </summary>
        internal static uint[] Share (IReadOnlyList<(uint Current, IReadOnlyList<uint> Possible)> monitors)
        {
            var owner = new Dictionary<uint, int> ();
            for (var i = 0; i < monitors.Count; i++)
                if (monitors[i].Current != 0)
                    owner.TryAdd (monitors[i].Current, i);
            for (var i = 0; i < monitors.Count; i++)
                if (!owner.ContainsValue (i))
                    Find (i, new HashSet<uint> ());

            var given = new uint[monitors.Count];
            foreach (var (crtc, monitor) in owner)
                given[monitor] = crtc;
            return given;

            // A free one, or else one whose monitor can do with another.
            bool Find (int monitor, HashSet<uint> tried)
            {
                foreach (var crtc in monitors[monitor].Possible.OrderBy (owner.ContainsKey).ToArray ()) {
                    if (!tried.Add (crtc) || (owner.TryGetValue (crtc, out var other) && !Find (other, tried)))
                        continue;

                    owner[crtc] = monitor;
                    return true;
                }

                return false;
            }
        }

        private static string ConnectorName (uint type, uint number)
        {
            string[] names = [
                "Unknown", "VGA", "DVI-I", "DVI-D", "DVI-A", "Composite", "SVIDEO", "LVDS", "Component", "DIN", "DP",
                "HDMI-A", "HDMI-B", "TV", "eDP", "Virtual", "DSI", "DPI", "Writeback", "SPI", "USB"
            ];
            return $"{names[type < names.Length ? type : 0]}-{number}";
        }
    }
}
