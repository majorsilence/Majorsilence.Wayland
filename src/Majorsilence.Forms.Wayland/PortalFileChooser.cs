using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using Majorsilence.Forms.Backends;
using Tmds.DBus.Protocol;
// Majorsilence.Forms has types of these names too.
using DBusMessage = Tmds.DBus.Protocol.Message;
using DBusNotification = Tmds.DBus.Protocol.Notification<string[]>;

namespace Majorsilence.Forms.Wayland
{
    internal sealed record PortalRequest
    {
        public bool Save { get; init; }
        public bool Directory { get; init; }
        public bool Multiple { get; init; }
        public string? Title { get; init; }
        public string? Folder { get; init; }
        public string? FileName { get; init; }
        public IReadOnlyList<FileDialogFilter> Filters { get; init; } = [];
        // 1-based, as FileDialog.FilterIndex.
        public int FilterIndex { get; init; } = 1;
    }

    // org.freedesktop.portal.FileChooser: the file dialog of whatever desktop is running.
    internal static class PortalFileChooser
    {
        private const string Service = "org.freedesktop.portal.Desktop";
        private const string ObjectName = "/org/freedesktop/portal/desktop";

        // The paths chosen; none if the user cancelled or there is no portal to ask.
        public static async Task<string[]> ChooseAsync (string? address, string parentWindow, PortalRequest request)
        {
            if (string.IsNullOrEmpty (address)) {
                Trace.TraceWarning ("No D-Bus session bus, so no file dialog.");
                return [];
            }

            try {
                using var connection = new DBusConnection (address);
                await connection.ConnectAsync ().ConfigureAwait (false);

                var answer = new TaskCompletionSource<string[]> (TaskCreationOptions.RunContinuationsAsynchronously);
                var token = "majorsilence_" + Guid.NewGuid ().ToString ("N");
                // The portal answers with a signal from an object named after us and the token. Listening
                // before asking means a quick answer cannot be missed.
                var expected = $"{ObjectName}/request/{connection.UniqueName!.TrimStart (':').Replace ('.', '_')}/{token}";
                using var watch = await Watch (connection, expected, answer).ConfigureAwait (false);

                var handle = await connection.CallMethodAsync (
                    Call (connection, parentWindow, token, request),
                    static (DBusMessage message, object? _) => message.GetBodyReader ().ReadObjectPathAsString (),
                    null).ConfigureAwait (false);

                // Portals older than the token scheme choose the name themselves.
                using var other = handle != expected ? await Watch (connection, handle, answer).ConfigureAwait (false) : null;
                return await answer.Task.ConfigureAwait (false);
            } catch (Exception ex) when (ex is DBusExceptionBase or IOException or SocketException) {
Trace.TraceWarning ("The file dialog portal failed: " + ex.Message);
                return [];
            }
        }

        private static ValueTask<IDisposable> Watch (DBusConnection connection, string path, TaskCompletionSource<string[]> answer)
            => connection.WatchSignalAsync (
                Service, path, "org.freedesktop.portal.Request", "Response",
                static (DBusMessage message, object? _) => ReadResponse (message),
                (DBusNotification notification) => {
                    if (notification.HasValue)
                        answer.TrySetResult (notification.Value);
                    else if (notification.IsCompletion)
                        answer.TrySetResult ([]);   // the bus or the portal went away
                },
                ObserverFlags.EmitAll, emitOnCapturedContext: false);

        private static string[] ReadResponse (DBusMessage message)
        {
            var reader = message.GetBodyReader ();
            // 0 is success; 1 and 2 are the ways of not choosing.
            if (reader.ReadUInt32 () != 0)
                return [];

            var results = reader.ReadDictionaryOfStringToVariantValue ();
            if (!results.TryGetValue ("uris", out var uris))
                return [];

            // Sandboxed or remote files without a local path cannot be handed to the application.
            return uris.GetArray<string> ()
                .Select (u => Uri.TryCreate (u, UriKind.Absolute, out var uri) && uri.IsFile ? uri.LocalPath : null)
                .OfType<string> ()
                .ToArray ();
        }

        private static MessageBuffer Call (DBusConnection connection, string parentWindow, string token, PortalRequest request)
        {
            // Not "using": a using variable cannot be passed by reference, and the writer is a struct that has to be.
            var writer = connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Service, ObjectName, "org.freedesktop.portal.FileChooser",
                request.Save ? "SaveFile" : "OpenFile", "ssa{sv}");
            writer.WriteString (parentWindow);
            writer.WriteString (request.Title is { Length: > 0 } title ? title
                : request.Save ? "Save As" : request.Directory ? "Select Folder" : "Open");

            var options = writer.WriteDictionaryStart ();
            Key (ref writer, "handle_token");
            writer.WriteVariantString (token);
            Key (ref writer, "modal");
            writer.WriteVariantBool (true);

            if (!request.Save) {
                Key (ref writer, "multiple");
                writer.WriteVariantBool (request.Multiple);
                Key (ref writer, "directory");
                writer.WriteVariantBool (request.Directory);
            } else if (!string.IsNullOrEmpty (request.FileName)) {
                Key (ref writer, "current_name");
                writer.WriteVariantString (request.FileName);
            }

            if (!string.IsNullOrEmpty (request.Folder)) {
                // Bytes with a terminating zero, as paths need not be UTF-8.
                Key (ref writer, "current_folder");
                writer.WriteSignature ("ay");
                writer.WriteArray (Encoding.UTF8.GetBytes (request.Folder + '\0'));
            }

            var filters = request.Filters.Where (f => f.Patterns.Count > 0).ToList ();
            if (filters.Count > 0) {
                Key (ref writer, "filters");
                writer.WriteSignature ("a(sa(us))");
                var list = writer.WriteArrayStart (DBusType.Struct);
                foreach (var filter in filters)
                    Filter (ref writer, filter);
                writer.WriteArrayEnd (list);

                if (request.FilterIndex >= 1 && request.FilterIndex <= filters.Count) {
                    Key (ref writer, "current_filter");
                    writer.WriteSignature ("(sa(us))");
                    Filter (ref writer, filters[request.FilterIndex - 1]);
                }
            }

            writer.WriteDictionaryEnd (options);
            var message = writer.CreateMessage ();
            writer.Dispose ();
            return message;
        }

        private static void Key (ref MessageWriter writer, string key)
        {
            writer.WriteDictionaryEntryStart ();
            writer.WriteString (key);
        }

        private static void Filter (ref MessageWriter writer, FileDialogFilter filter)
        {
            writer.WriteStructureStart ();
            writer.WriteString (filter.Name);
            var patterns = writer.WriteArrayStart (DBusType.Struct);
            foreach (var pattern in filter.Patterns) {
                writer.WriteStructureStart ();
                writer.WriteUInt32 (0);   // a glob, not a MIME type
                writer.WriteString (Glob (pattern));
            }

            writer.WriteArrayEnd (patterns);
        }

        // Windows patterns ignore case and take *.* to mean every file; globs do neither.
        internal static string Glob (string pattern)
        {
            if (pattern == "*.*")
                return "*";

            var glob = new StringBuilder (pattern.Length);
            foreach (var c in pattern) {
                var (lower, upper) = (char.ToLowerInvariant (c), char.ToUpperInvariant (c));
                if (lower != upper)
                    glob.Append ('[').Append (lower).Append (upper).Append (']');
                else
                    glob.Append (c);
            }

            return glob.ToString ();
        }
    }
}
