namespace Majorsilence.Shell.Files
{
    /// <summary>
    /// How the file window was left. In a file of its own beside the desktop's settings, which the panel keeps and
    /// would write over.
    /// </summary>
    internal sealed record FilesOptions
    {
        public FileLayout Layout { get; init; } = FileLayout.Icons;

        public FileOrder Order { get; init; } = FileOrder.Name;

        public bool Hidden { get; init; }

        public static string DefaultPath () => Path.Combine (Path.GetDirectoryName (Settings.DefaultPath ())!, "files");

        public static FilesOptions Load (string path)
        {
            var options = new FilesOptions ();
            try {
                foreach (var line in File.ReadLines (path)) {
                    if (line.Split ('=', 2, StringSplitOptions.TrimEntries) is not [var name, var value])
                        continue;
                    if (name == "view")
                        options = options with { Layout = value == "list" ? FileLayout.List : FileLayout.Icons };
                    else if (name == "order" && Enum.TryParse<FileOrder> (value, ignoreCase: true, out var order) && Enum.IsDefined (order))
                        options = options with { Order = order };
                    else if (name == "hidden")
                        options = options with { Hidden = value == "true" };
                }
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // The first time there is none.
            }

            return options;
        }

        public void Save (string path)
        {
            try {
                Directory.CreateDirectory (Path.GetDirectoryName (path)!);
                File.WriteAllLines (path, [
                    "view = " + (Layout == FileLayout.List ? "list" : "icons"), "order = " + Order.ToString ().ToLowerInvariant (), "hidden = " + (Hidden ? "true" : "false")
                ]);
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                Console.Error.WriteLine ($"{path} could not be written: {ex.Message}");
            }
        }
    }
}
