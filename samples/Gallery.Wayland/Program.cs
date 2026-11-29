using Majorsilence.Forms;
using Majorsilence.Forms.Wayland;

// dotnet run --project samples/Gallery.Wayland
Directory.SetCurrentDirectory (AppContext.BaseDirectory);
WaylandApplication.Use ();
// The gallery sets no size of its own, which would leave it at the 300x300 default.
Application.Run (new ControlGallery.MainForm { ClientSize = new System.Drawing.Size (1100, 760) });
