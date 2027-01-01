using SkiaSharp;

namespace Majorsilence.Compositor.XWayland
{
    /// <summary>
    /// One X11 window, as far as the window manager follows it: what it has said of itself, the surface it draws
    /// on once that is known, and what stands for it on screen.
    /// </summary>
    internal sealed class XSurface (XWindowManager manager, uint id) : IWindowRole
    {
        public XWindowManager Manager { get; } = manager;

        public uint Id { get; } = id;

        /// <summary>Menus and tooltips, which place themselves and are left to it.</summary>
        public bool OverrideRedirect { get; set; }

        /// <summary>Where it last asked to be, or was put.</summary>
        public SKRectI Box { get; set; }

        public bool MapRequested { get; set; }

        /// <summary>Which surface it draws on, as both sides number it; 0 until it says.</summary>
        public ulong Serial { get; set; }

        public Surface? Surface { get; set; }

        /// <summary>The window it is, while it is on screen and one the compositor manages.</summary>
        public X11Window? Managed { get; set; }

        /// <summary>The menu or the like it is, while it is on screen and places itself.</summary>
        public X11Popup? Popup { get; set; }

        public string Title { get; set; } = string.Empty;

        public string Class { get; set; } = string.Empty;

        public uint TransientFor { get; set; }

        public bool DeletesWindow { get; set; }

        public bool TakesFocus { get; set; }

        /// <summary>False for one that draws its own title bar, or wants none.</summary>
        public bool WantsFrame { get; set; } = true;

        /// <summary>It says it is something other than an ordinary window: a dialog, a splash screen, a tool box.</summary>
        public bool IsDialog { get; set; }

        public SKSizeI Minimum { get; set; }

        public SKSizeI Maximum { get; set; }

        public ShellWindow? Window => Managed;

        public void Committed (bool attached) => Manager.Show (this);
    }
}
