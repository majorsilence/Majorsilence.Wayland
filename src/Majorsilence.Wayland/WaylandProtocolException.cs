namespace Majorsilence.Wayland
{
    /// <summary>The peer sent something invalid, or reported that we did.</summary>
    public sealed class WaylandProtocolException : Exception
    {
        /// <summary>Creates the exception with a description of the violation.</summary>
        public WaylandProtocolException (string message) : base (message) { }
    }
}
