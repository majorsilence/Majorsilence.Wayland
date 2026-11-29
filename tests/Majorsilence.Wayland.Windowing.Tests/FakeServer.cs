using System.Buffers.Binary;
using System.Xml.Linq;
using Majorsilence.Wayland.Tests.Wire;
using Xunit;

namespace Majorsilence.Wayland.Windowing.Tests
{
    internal sealed record Request (string Interface, uint Id, string Name, object[] Args)
    {
        public override string ToString () => $"{Interface}@{Id}.{Name}({string.Join (", ", Args)})";
    }

    // A scripted compositor on its own thread: it answers what a client needs to get going and records
    // every request, and tests inject whatever events they like.
    internal sealed class FakeServer : IDisposable
    {
        private sealed record Argument (string Type, string? Interface);
        private sealed record Message (string Name, bool Destructor, Argument[] Args);
        private sealed record Definition (Message[] Requests, Message[] Events);

        private sealed class SurfaceState
        {
            public uint XdgSurface, Role, Positioner, Frame, Attached, Shown;
            public bool Configured;
        }

        // Objects the compositor creates are numbered from here, and their deletion is not announced.
        private const uint ServerIds = 0xff000000;

        private static readonly Dictionary<string, Definition> protocols = Load ();

        private readonly UnixSocket _socket;
        private readonly Thread _thread;
        private readonly Dictionary<uint, string> _objects = new () { [1] = "wl_display" };
        private readonly Dictionary<uint, SurfaceState> _surfaces = new ();
        private readonly Dictionary<uint, (int Width, int Height)> _positioners = new ();
        private readonly List<Request> _log = new ();
        private readonly Queue<int> _descriptors = new ();
        private readonly List<byte> _input = new ();
        private readonly List<int> _held = new ();
        private uint _serverId = ServerIds;
        // The descriptor that came with the request being answered.
        private int _received = -1;
        private readonly object _gate = new ();
        private readonly (string Name, uint Version)[] _globals;
        private volatile bool _stopping;
        private uint _serial = 100;
        private Exception? _failure;

        public FakeServer (params string[] extraGlobals)
        {
            var (near, far) = UnixSocket.CreatePair ();
            _socket = far;
            ClientDescriptor = near.Detach ();
            _globals = new[] { "wl_compositor", "wl_shm", "xdg_wm_base", "wl_seat", "wl_output" }
                .Concat (extraGlobals).Select (g => (g, g switch { "wl_data_device_manager" => 3u, "wl_compositor" => 6u, "wl_seat" => 9u, "wl_output" => 4u, "xdg_wm_base" => 6u, _ => 1u })).ToArray ();
            _thread = new Thread (Run) { IsBackground = true, Name = "fake compositor" };
            _thread.Start ();
        }

        public int ClientDescriptor { get; }

        public int OutputScale { get; init; } = 1;

        public uint SeatCapabilities { get; init; } = 7;

        // Answer each frame callback and release each replaced buffer at once, as an idle compositor would.
        public bool AutoFrame { get; set; } = true;

        public bool AutoRelease { get; set; } = true;

        // What another client's offers hold, by type, and whether it ever gets round to sending it.
        public Dictionary<string, byte[]> OfferData { get; } = new ();

        public bool StallTransfers { get; set; }

        // The decoration mode answered with, when the decoration manager is offered.
        public uint DecorationMode { get; set; } = 2;

        public List<Request> Log {
            get {
                lock (_gate) {
                    if (_failure is not null)
                        throw new InvalidOperationException ("The fake compositor failed.", _failure);
                    return _log.ToList ();
                }
            }
        }

        public List<Request> Requests (string iface, string name) => Log.Where (r => r.Interface == iface && r.Name == name).ToList ();

        public void Clear ()
        {
            lock (_gate)
                _log.Clear ();
        }

        /// <summary>The newest live object of an interface.</summary>
        public uint Object (string iface)
        {
            lock (_gate) {
                var found = _log.Count >= 0 ? _objects.Where (o => o.Value == iface).Select (o => o.Key).DefaultIfEmpty ().Max () : 0;
                return found != 0 ? found : throw new InvalidOperationException ($"No {iface} exists.");
            }
        }

        public uint NextSerial ()
        {
            lock (_gate)
                return ++_serial;
        }

        public void Send (string iface, string name, params object[] args) => SendTo (Object (iface), name, args);

        public void SendTo (uint id, string name, params object[] args)
        {
            lock (_gate)
                Emit (id, name, args);
        }

        // Another client takes the selection, offering these types of OfferData.
        public uint OfferSelection (params string[] types)
        {
            lock (_gate) {
                var device = Object ("wl_data_device");
                var offer = _serverId++;
                _objects[offer] = "wl_data_offer";
                Emit (device, "data_offer", offer);
                foreach (var type in types)
                    Emit (offer, "offer", type);
                Emit (device, "selection", offer);
                return offer;
            }
        }

        // Another client's drag, ready to enter a surface: offers these types and allows these actions.
        public uint OfferDrag (uint actions, params string[] types)
        {
            lock (_gate) {
                var device = Object ("wl_data_device");
                var offer = _serverId++;
                _objects[offer] = "wl_data_offer";
                Emit (device, "data_offer", offer);
                foreach (var type in types)
                    Emit (offer, "offer", type);
                Emit (offer, "source_actions", actions);
                return offer;
            }
        }

        // Another client pastes: asks a data source of ours for a type. Returns the end to read.
        public unsafe int RequestData (uint source, string type)
        {
            var pipe = stackalloc int[2];
            if (Native.Pipe (pipe, 0x80000) != 0)   // O_CLOEXEC
                throw Native.Error ("pipe2");

            SendTo (source, "send", type, pipe[1]);
            Native.Close (pipe[1]);
            return pipe[0];
        }

        public void Dispose ()
        {
            _stopping = true;
            _thread.Join (2000);
            _socket.Dispose ();
            while (_descriptors.TryDequeue (out var fd))
                Native.Close (fd);
            foreach (var fd in _held)
                Native.Close (fd);
        }

        private void Emit (uint id, string name, params object[] args)
        {
            var definition = protocols[_objects[id]];
            var opcode = Array.FindIndex (definition.Events, e => e.Name == name);
            Assert.True (opcode >= 0, $"{_objects[id]} has no event {name}.");

            var message = definition.Events[opcode];
            var writer = new WaylandMessageWriter ().Begin (id, (ushort) opcode);
            for (var i = 0; i < message.Args.Length; i++) {
                var value = args[i];
                switch (message.Args[i].Type) {
                    case "int": writer.Int (Convert.ToInt32 (value)); break;
                    case "fixed": writer.Fixed (Convert.ToDouble (value)); break;
                    case "string": writer.String ((string) value); break;
                    case "array": writer.Array ((byte[]) value); break;
                    case "fd": writer.Descriptor ((int) value); break;
                    default: writer.UInt (Convert.ToUInt32 (value)); break;
                }
            }

            var bytes = writer.Complete ();
            _socket.Send (bytes, writer.Descriptors);
        }

        private void Run ()
        {
            var buffer = new byte[16 * 1024];
            try {
                while (!_stopping) {
                    if (!_socket.WaitForData (20))
                        continue;

                    var read = _socket.Receive (buffer, _descriptors);
                    if (read == 0)
                        return;

                    lock (_gate) {
                        _input.AddRange (buffer.AsSpan (0, read));
                        Process ();
                    }
                }
            } catch (Exception ex) {
                // A client that has gone away is the normal end of a test.
                if (!_stopping && ex is not IOException)
                    lock (_gate)
                        _failure = ex;
            }
        }

        private void Process ()
        {
            while (_input.Count >= 8) {
                var header = _input.GetRange (0, 8).ToArray ();
                var id = BinaryPrimitives.ReadUInt32LittleEndian (header);
                var word = BinaryPrimitives.ReadUInt32LittleEndian (header.AsSpan (4));
                var size = (int) (word >> 16);
                if (_input.Count < size)
                    return;

                var body = _input.GetRange (8, size - 8).ToArray ();
                _input.RemoveRange (0, size);

                var iface = _objects[id];
                var message = protocols[iface].Requests[(ushort) word];
                var request = new Request (iface, id, message.Name, Decode (message, body));
                _log.Add (request);
                Respond (request, message);
                if (_received >= 0)
                    Native.Close (_received);
                _received = -1;
            }
        }

        private object[] Decode (Message message, byte[] body)
        {
            var reader = new WaylandMessageReader (body);
            var values = new List<object> ();
            foreach (var argument in message.Args) {
                switch (argument.Type) {
                    case "int": values.Add (reader.Int ()); break;
                    case "fixed": values.Add (reader.Fixed ()); break;
                    case "string": values.Add (reader.String () ?? ""); break;
                    case "array": values.Add (reader.Array ().ToArray ()); break;
                    case "fd":
                        _received = _descriptors.Dequeue ();
                        values.Add ("fd");
                        break;
                    case "new_id" when argument.Interface is null: {
                        var name = reader.String ()!;
                        var version = reader.UInt ();
                        var id = reader.UInt ();
                        _objects[id] = name;
                        values.AddRange ([name, version, id]);
                        break;
                    }
                    case "new_id": {
                        var id = reader.UInt ();
                        _objects[id] = argument.Interface!;
                        values.Add (id);
                        break;
                    }
                    default: values.Add (reader.UInt ()); break;
                }
            }

            return values.ToArray ();
        }

        private void Respond (Request request, Message message)
        {
            var args = request.Args;
            switch (request.Interface, request.Name) {
                case ("wl_display", "sync"): {
                    var callback = (uint) args[0];
                    Emit (callback, "done", 0u);
                    Delete (callback);
                    break;
                }
                case ("wl_display", "get_registry"):
                    for (var i = 0; i < _globals.Length; i++)
                        Emit ((uint) args[0], "global", (uint) i + 1, _globals[i].Name, _globals[i].Version);
                    break;
                case ("wl_registry", "bind"): {
                    var id = (uint) args[3];
                    if ((string) args[1] == "wl_seat")
                        Emit (id, "capabilities", SeatCapabilities);
                    if ((string) args[1] == "wl_output") {
                        Emit (id, "geometry", 0, 0, 300, 200, 0, "make", "model", 0);
                        Emit (id, "mode", 1u, 1920, 1080, 60000);
                        Emit (id, "scale", OutputScale);
                        Emit (id, "name", "FAKE-1");
                        Emit (id, "done");
                    }

                    break;
                }
                case ("wl_compositor", "create_surface"):
                    _surfaces[(uint) args[0]] = new SurfaceState ();
                    break;
                case ("xdg_wm_base", "get_xdg_surface"):
                    _surfaces[(uint) args[1]].XdgSurface = (uint) args[0];
                    break;
                case ("xdg_surface", "get_toplevel"):
                    Surface (request.Id).Role = (uint) args[0];
                    break;
                case ("xdg_surface", "get_popup"):
                    Surface (request.Id).Role = (uint) args[0];
                    Surface (request.Id).Positioner = (uint) args[2];
                    break;
                case ("xdg_positioner", "set_size"):
                    _positioners[request.Id] = ((int) args[0], (int) args[1]);
                    break;
                case ("zxdg_decoration_manager_v1", "get_toplevel_decoration"):
                    Emit ((uint) args[0], "configure", DecorationMode);
                    break;
                case ("wl_surface", "attach"):
                    if (_surfaces.TryGetValue (request.Id, out var attaching))
                        attaching.Attached = (uint) args[0];
                    break;
                case ("wl_surface", "frame"):
                    if (_surfaces.TryGetValue (request.Id, out var framing))
                        framing.Frame = (uint) args[0];
                    break;
                case ("wl_surface", "commit"):
                    Commit (request.Id);
                    break;
                case ("xdg_activation_token_v1", "commit"):
                    Emit (request.Id, "done", "granted-token");
                    break;
                case ("zxdg_exporter_v2", "export_toplevel"):
                    Emit ((uint) args[0], "handle", "exported-handle");
                    break;
                case ("wl_data_offer", "set_actions"):
                    // The compositor settles on what the destination prefers.
                    Emit (request.Id, "action", (uint) args[1]);
                    break;
                case ("wl_data_offer", "receive"):
                    Transfer ((string) args[0]);
                    break;
            }

            if (message.Destructor && _objects.ContainsKey (request.Id)) {
                _surfaces.Remove (request.Id);
                Delete (request.Id);
            }
        }

        private unsafe void Transfer (string type)
        {
            if (StallTransfers) {
                _held.Add (_received);
                _received = -1;
                return;
            }

            var data = OfferData.GetValueOrDefault (type, []);
            fixed (byte* pointer = data) {
                for (var sent = 0; sent < data.Length;) {
                    var written = Native.Write (_received, pointer + sent, (nuint) (data.Length - sent));
                    if (written <= 0)
                        return;
                    sent += (int) written;
                }
            }
        }

        private void Commit (uint id)
        {
            if (!_surfaces.TryGetValue (id, out var surface))
                return;

            if (surface.Role != 0 && !surface.Configured) {
                surface.Configured = true;
                if (_objects[surface.Role] == "xdg_toplevel") {
                    Emit (surface.Role, "configure", 0, 0, Array.Empty<byte> ());
                } else {
                    var (width, height) = _positioners[surface.Positioner];
                    Emit (surface.Role, "configure", 10, 20, width, height);
                }

                Emit (surface.XdgSurface, "configure", ++_serial);
                return;
            }

            if (surface.Attached == 0)
                return;

            if (AutoRelease && surface.Shown != 0 && surface.Shown != surface.Attached && _objects.ContainsKey (surface.Shown))
                Emit (surface.Shown, "release");
            surface.Shown = surface.Attached;
            surface.Attached = 0;

            if (AutoFrame && surface.Frame != 0) {
                Emit (surface.Frame, "done", 0u);
                Delete (surface.Frame);
                surface.Frame = 0;
            }
        }

        private SurfaceState Surface (uint xdgSurface) => _surfaces.Values.Single (s => s.XdgSurface == xdgSurface);

        private void Delete (uint id)
        {
            _objects.Remove (id);
            if (id < ServerIds)
                Emit (1, "delete_id", id);
        }

        private static Dictionary<string, Definition> Load ()
        {
            var result = new Dictionary<string, Definition> ();
            foreach (var file in Directory.GetFiles (Path.Combine (AppContext.BaseDirectory, "protocols"), "*.xml")) {
                foreach (var iface in XDocument.Load (file).Root!.Elements ("interface")) {
                    result[(string) iface.Attribute ("name")!] = new Definition (Messages (iface, "request"), Messages (iface, "event"));
                }
            }

            return result;

            static Message[] Messages (XElement iface, string kind) => iface.Elements (kind).Select (m => new Message (
                (string) m.Attribute ("name")!,
                (string?) m.Attribute ("type") == "destructor",
                m.Elements ("arg").Select (a => new Argument ((string) a.Attribute ("type")!, (string?) a.Attribute ("interface"))).ToArray ())).ToArray ();
        }
    }
}
