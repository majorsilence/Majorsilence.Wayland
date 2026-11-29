namespace Majorsilence.Wayland
{
    /// <summary>
    /// What a proxy class says about itself, so that <c>wl_registry.bind</c> can create one without
    /// reflection.
    /// </summary>
    public interface IWaylandProxy<TSelf> where TSelf : WaylandProxy, IWaylandProxy<TSelf>
    {
        /// <summary>The protocol name of the interface.</summary>
        static abstract string InterfaceName { get; }

        /// <summary>The highest version these bindings were generated from.</summary>
        static abstract uint InterfaceVersion { get; }

        /// <summary>The description libwayland needs.</summary>
        static abstract WaylandInterface Descriptor { get; }

        /// <summary>Wraps a <c>wl_proxy</c> that libwayland created.</summary>
        static abstract TSelf Create (WaylandConnection connection, nint handle, uint version);
    }
}
