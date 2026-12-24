namespace Majorsilence.Wayland.Server
{
    /// <summary>
    /// What a resource class says about itself, so that the server can create one without reflection.
    /// </summary>
    public interface IWaylandResource<TSelf> where TSelf : WaylandResource, IWaylandResource<TSelf>
    {
        /// <summary>The protocol name of the interface.</summary>
        static abstract string InterfaceName { get; }

        /// <summary>The highest version these bindings were generated from.</summary>
        static abstract uint InterfaceVersion { get; }

        /// <summary>The description libwayland needs.</summary>
        static abstract WaylandInterface Descriptor { get; }

        /// <summary>Wraps a <c>wl_resource</c> that libwayland created.</summary>
        static abstract TSelf Create (WaylandServer server, WaylandClient client, nint handle, uint version);
    }
}
