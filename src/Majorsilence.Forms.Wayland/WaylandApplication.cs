using Majorsilence.Forms.Backends;

namespace Majorsilence.Forms.Wayland
{
    /// <summary>
    /// Selects the Wayland backend: call <see cref="Use"/> before creating any window, then run the
    /// application as usual (<c>Application.Run (new MainForm ())</c>).
    /// </summary>
    public static class WaylandApplication
    {
        /// <summary>Installs <see cref="WaylandPlatformBackend"/> as the platform backend (idempotent).</summary>
        public static void Use ()
        {
            // ConfiguredBackend, not Backend: the Backend getter resolves (and throws for) a default backend,
            // which is exactly the case this method exists to handle.
            if (Platform.ConfiguredBackend is not WaylandPlatformBackend)
                Platform.Backend = new WaylandPlatformBackend ();
        }
    }
}
