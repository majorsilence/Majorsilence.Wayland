using Majorsilence.Wayland.Server.Protocols;

namespace Majorsilence.Compositor
{
    // Windows that belong to other windows: a dialog stays above what it came from (xdg_toplevel.set_parent
    // and xdg-dialog), even when the two are different applications, as with the file chooser of a sandboxed
    // one (xdg-foreign).
    internal sealed partial class Compositor
    {
        private readonly Dictionary<string, (ZxdgExportedV2 Exported, Surface Surface)> _exports = new ();
        private readonly List<(ZxdgImportedV2 Imported, string Handle, List<Toplevel> Children)> _imports = new ();

        private void CreateDialogGlobals ()
        {
            Server.CreateGlobal<XdgWmDialogV1> (1, manager => manager.GetXdgDialog += (dialog, toplevel) => {
                if (_windows.GetValueOrDefault (toplevel) is not { } window)
                    return;

                if (window.Dialog is not null) {
                    manager.PostError ((uint) XdgWmDialogV1Error.AlreadyUsed, "The window already has a dialog object.");
                    return;
                }

                window.Dialog = dialog;
                dialog.SetModal += () => window.Modal = true;
                dialog.UnsetModal += () => window.Modal = false;
                dialog.Destroyed += () => (window.Dialog, window.Modal) = (null, false);
            });
            Server.CreateGlobal<ZxdgExporterV2> (1, exporter => exporter.ExportToplevel += (exported, resource) => {
                if (Find (resource) is not { Role: IWindowRole { Window: Toplevel } } surface) {
                    exporter.PostError ((uint) ZxdgExporterV2Error.InvalidSurface, "Only a window can be exported.");
                    return;
                }

                // Unguessable: whoever is told it may put a window over this one.
                var handle = Guid.NewGuid ().ToString ("N");
                _exports[handle] = (exported, surface);
                exported.Destroyed += () => {
                    _exports.Remove (handle);
                    foreach (var import in _imports.Where (i => i.Handle == handle))
                        import.Imported.DestroyedEvent ();
                };
                exported.HandleEvent (handle);
            });
            Server.CreateGlobal<ZxdgImporterV2> (1, importer => importer.ImportToplevel += (imported, handle) => {
                var children = new List<Toplevel> ();
                _imports.Add ((imported, handle, children));
                imported.Destroyed += () => {
                    _imports.RemoveAll (i => i.Imported == imported);
                    foreach (var child in children)
                        child.Parent = null;
                };
                imported.SetParentOf += resource => {
                    if (Find (resource) is not { Role: IWindowRole { Window: Toplevel child } }) {
                        imported.PostError ((uint) ZxdgImportedV2Error.InvalidSurface, "Only a window can have a parent.");
                    } else if (_exports.GetValueOrDefault (handle) is { Surface.Role: IWindowRole { Window: Toplevel parent } }) {
                        children.Add (child);
                        child.Parent = parent;
                    }
                };
                if (!_exports.ContainsKey (handle))
                    imported.DestroyedEvent ();
            });
        }

        // What should really have the keyboard when a window is chosen: the dialog it is waiting on, if any.
        private Toplevel Blocking (Toplevel window)
        {
            while (Toplevels.LastOrDefault (t => t.Parent == window && t.Modal) is { } dialog)
                window = dialog;
            return window;
        }

        /// <summary>
        /// The windows on screen as they lie, bottom first: in the order last used, but each with its dialogs
        /// directly above it, whichever of them has the keyboard.
        /// </summary>
        private IEnumerable<Toplevel> Stacked ()
        {
            IEnumerable<Toplevel> With (Toplevel window)
                => Toplevels.Where (t => t.Parent == window).SelectMany (With).Prepend (window);

            // Tiles lie under what floats, or a click on one would hide the rest.
            return Toplevels.Where (t => t.Parent is not { } parent || !Toplevels.Contains (parent))
                .OrderBy (t => LiesUnder (t) ? 0 : 1).SelectMany (With);
        }

        // What a window belongs to comes up with it.
        private void RaiseParents (Toplevel window)
        {
            if (window.Parent is not { } parent || !Toplevels.Contains (parent))
                return;

            RaiseParents (parent);
            Toplevels.Remove (parent);
            Toplevels.Add (parent);
        }
    }
}
