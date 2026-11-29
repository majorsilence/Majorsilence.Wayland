using System.Runtime.InteropServices;

namespace Majorsilence.Wayland
{
    /// <summary>One request or event in a <see cref="WaylandInterface"/>.</summary>
    /// <param name="Name">The protocol name.</param>
    /// <param name="Signature">libwayland's signature string, such as <c>"2no?s"</c>.</param>
    /// <param name="Types">The interface of each argument that is an object, otherwise null.</param>
    public sealed record WaylandMessageDescriptor (string Name, string Signature, params WaylandInterface?[] Types);

    /// <summary>
    /// The description of a protocol interface that libwayland needs, the equivalent of what
    /// <c>wayland-scanner</c> emits as C. Generated code creates one per interface, and it lives as long as
    /// the process.
    /// </summary>
    public sealed unsafe class WaylandInterface
    {
        // Interfaces refer to each other, across assemblies and in cycles, so they are built together.
        private static readonly Lock gate = new ();

        private readonly Func<WaylandMessageDescriptor[]> _requests;
        private readonly Func<WaylandMessageDescriptor[]> _events;
        private readonly LibWayland.Interface* _native;
        private bool _built;

        /// <summary>Describes an interface. The messages are only asked for once it is first used.</summary>
        public WaylandInterface (string name, int version, Func<WaylandMessageDescriptor[]> requests, Func<WaylandMessageDescriptor[]> events)
        {
            ArgumentNullException.ThrowIfNull (name);
            Name = name;
            _requests = requests ?? throw new ArgumentNullException (nameof (requests));
            _events = events ?? throw new ArgumentNullException (nameof (events));
            _native = (LibWayland.Interface*) NativeMemory.AllocZeroed ((nuint) sizeof (LibWayland.Interface));
            _native->Name = Utf8 (name);
            _native->Version = version;
        }

        /// <summary>The protocol name.</summary>
        public string Name { get; }

        internal LibWayland.Interface* Pointer {
            get {
                lock (gate)
                    Build ();
                return _native;
            }
        }

        private void Build ()
        {
            if (_built)
                return;

            _built = true;   // before recursing, to end cycles
            var requests = _requests ();
            var events = _events ();
            _native->Methods = Messages (requests);
            _native->MethodCount = requests.Length;
            _native->Events = Messages (events);
            _native->EventCount = events.Length;
        }

        private static LibWayland.Message* Messages (WaylandMessageDescriptor[] messages)
        {
            var result = (LibWayland.Message*) NativeMemory.AllocZeroed ((nuint) Math.Max (1, messages.Length), (nuint) sizeof (LibWayland.Message));
            for (var i = 0; i < messages.Length; i++) {
                var types = messages[i].Types;
                var native = (LibWayland.Interface**) NativeMemory.AllocZeroed ((nuint) Math.Max (1, types.Length), (nuint) sizeof (nint));
                for (var t = 0; t < types.Length; t++) {
                    if (types[t] is { } type) {
                        // libwayland reads the events of an interface an event creates, so build it too.
                        type.Build ();
                        native[t] = type._native;
                    }
                }

                result[i].Name = Utf8 (messages[i].Name);
                result[i].Signature = Utf8 (messages[i].Signature);
                result[i].Types = native;
            }

            return result;
        }

        private static byte* Utf8 (string value) => (byte*) Marshal.StringToCoTaskMemUTF8 (value);
    }
}
