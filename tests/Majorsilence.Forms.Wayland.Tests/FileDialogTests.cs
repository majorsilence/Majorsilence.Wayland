using Majorsilence.Wayland.Windowing.Tests;
using Tmds.DBus.Protocol;
using Xunit;
using MF = Majorsilence.Forms;

namespace Majorsilence.Forms.Wayland.Tests
{
    // The public dialogs, through the backend, to a fake portal on a private bus.
    public sealed class FileDialogTests : IDisposable
    {
        private readonly string _folder = Directory.CreateTempSubdirectory ("wayland-dialogs-").FullName;
        private readonly Harness _harness = new (new FakeServer ("zxdg_exporter_v2"));
        private readonly FakePortal _portal = new ();
        private readonly MF.Form _form;

        public FileDialogTests ()
        {
            _harness.Backend.PortalBusAddress = _portal.Address;
            _form = _harness.Show (new MF.Form ());
        }

        public void Dispose ()
        {
            _harness.Dispose ();
            _portal.Dispose ();
            Directory.Delete (_folder, recursive: true);
        }

        private string Existing (string name)
        {
            var path = Path.Combine (_folder, name);
            File.WriteAllText (path, "x");
            return path;
        }

        private static string Uri (string path) => new System.Uri (path).AbsoluteUri;

        private void PumpUntil (Func<bool> condition)
        {
            var deadline = Environment.TickCount64 + 5000;
            while (!condition ()) {
                Assert.True (Environment.TickCount64 < deadline, "Condition not met in time.");
                _harness.Pump ();
                Thread.Sleep (5);
            }
        }

        private MF.DialogResult Wait (Task<MF.DialogResult> dialog)
        {
            PumpUntil (() => dialog.IsCompleted);
            return dialog.GetAwaiter ().GetResult ();
        }

        [Fact]
        public void Opening_returns_the_chosen_files ()
        {
            string[] files = [Existing ("with space #1 50%.txt"), Existing ("ünïcode?.txt")];
            _portal.Answer = (0, files.Select (Uri).ToArray ());
            using var dialog = new MF.OpenFileDialog {
                Title = "Pick", Multiselect = true, InitialDirectory = _folder,
                Filter = "Text|*.txt;*.Md|Everything|*.*", FilterIndex = 2
            };

            Assert.Equal (MF.DialogResult.OK, Wait (dialog.ShowDialogAsync (_form)));

            Assert.Equal (files, dialog.FileNames);
            var call = Assert.Single (_portal.Calls);
            Assert.Equal (("OpenFile", "wayland:exported-handle", "Pick"), (call.Method, call.Parent, call.Title));
            Assert.True (call.Options["modal"].GetBool ());
            Assert.True (call.Options["multiple"].GetBool ());
            Assert.False (call.Options["directory"].GetBool ());
            Assert.Equal (_folder + '\0', System.Text.Encoding.UTF8.GetString (call.Options["current_folder"].GetArray<byte> ()));

            var filters = call.Options["filters"];
            Assert.Equal (2, filters.Count);
            Assert.Equal ("Text", filters.GetItem (0).GetItem (0).GetString ());
            Assert.Equal (new[] { "*.[tT][xX][tT]", "*.[mM][dD]" }, Globs (filters.GetItem (0)));
            Assert.Equal (new[] { "*" }, Globs (filters.GetItem (1)));
            Assert.Equal ("Everything", call.Options["current_filter"].GetItem (0).GetString ());

            static string[] Globs (VariantValue filter)
            {
                var patterns = filter.GetItem (1);
                return Enumerable.Range (0, patterns.Count).Select (i => patterns.GetItem (i).GetItem (1).GetString ()).ToArray ();
            }
        }

        [Fact]
        public void The_window_takes_no_input_while_the_dialog_is_open ()
        {
            _portal.Answer = null;
            using var dialog = new MF.OpenFileDialog ();
            var host = (WaylandWindowHost) _form.PresentationWindow.Backend;

            var shown = dialog.ShowDialogAsync (_form);
            PumpUntil (() => _portal.Calls.Count == 1);

            Assert.False (host.Enabled);
            Assert.False (shown.IsCompleted);
            Assert.Empty (_harness.Server.Requests ("zxdg_exported_v2", "destroy"));
        }

        [Fact]
        public void Cancelling_leaves_nothing_chosen_and_the_window_usable ()
        {
            // Whatever else a refusal carries, the code is what counts.
            _portal.Answer = (1, [Uri (Existing ("not chosen.txt"))]);
            using var dialog = new MF.OpenFileDialog ();

            Assert.Equal (MF.DialogResult.Cancel, Wait (dialog.ShowDialogAsync (_form)));

            Assert.Empty (dialog.FileNames);
            Assert.True (((WaylandWindowHost) _form.PresentationWindow.Backend).Enabled);
            _harness.Pump ();
            Assert.Single (_harness.Server.Requests ("zxdg_exported_v2", "destroy"));
        }

        [Fact]
        public void Saving_suggests_the_name_and_returns_the_path ()
        {
            var target = Path.Combine (_folder, "report.pdf");
            _portal.Answer = (0, [Uri (target)]);
            using var dialog = new MF.SaveFileDialog { FileName = Path.Combine (_folder, "draft.pdf") };

            Assert.Equal (MF.DialogResult.OK, Wait (dialog.ShowDialogAsync (_form)));

            Assert.Equal (target, dialog.FileName);
            var call = Assert.Single (_portal.Calls);
            Assert.Equal ("SaveFile", call.Method);
            Assert.Equal ("draft.pdf", call.Options["current_name"].GetString ());
            Assert.Equal (_folder + '\0', System.Text.Encoding.UTF8.GetString (call.Options["current_folder"].GetArray<byte> ()));
            Assert.False (call.Options.ContainsKey ("filters"));
        }

        [Fact]
        public void Choosing_a_folder_asks_for_a_directory ()
        {
            _portal.Answer = (0, [Uri (_folder)]);
            using var dialog = new MF.FolderBrowserDialog ();

            Assert.Equal (MF.DialogResult.OK, Wait (dialog.ShowDialogAsync (_form)));

            Assert.Equal (_folder, dialog.SelectedPath);
            Assert.True (Assert.Single (_portal.Calls).Options["directory"].GetBool ());
        }

        [Fact]
        public void A_portal_that_names_the_request_itself_is_still_heard ()
        {
            var file = Existing ("old.txt");
            _portal.OwnHandles = true;
            _portal.Answer = (0, [Uri (file)]);
            using var dialog = new MF.OpenFileDialog ();

            Assert.Equal (MF.DialogResult.OK, Wait (dialog.ShowDialogAsync (_form)));

            Assert.Equal (file, dialog.FileName);
        }

        [Fact]
        public void Without_a_portal_the_dialog_is_cancelled ()
        {
            using var bare = new FakePortal (serve: false);
            _harness.Backend.PortalBusAddress = bare.Address;
            using var dialog = new MF.OpenFileDialog ();

            Assert.Equal (MF.DialogResult.Cancel, Wait (dialog.ShowDialogAsync (_form)));
        }

        [Fact]
        public void Without_a_session_bus_the_dialog_is_cancelled ()
        {
            _harness.Backend.PortalBusAddress = null;
            using var dialog = new MF.SaveFileDialog ();

            Assert.Equal (MF.DialogResult.Cancel, Wait (dialog.ShowDialogAsync (_form)));
        }
    }
}
