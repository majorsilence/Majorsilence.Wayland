namespace Majorsilence.Shell
{
    /// <summary>
    /// What is chosen for each monitor by its connector, written as "DVI-D-1 125, HDMI-A-1 100". Monitors that are
    /// not plugged in keep theirs.
    /// </summary>
    internal static class PerScreen
    {
        /// <summary>What is chosen for one; null if nothing is.</summary>
        public static string? Of (string? all, string name)
            => Entries (all).Where (e => e.Name == name).Select (e => e.Value).LastOrDefault ();

        /// <summary>The same with another choice for one.</summary>
        public static string With (string? all, string name, string value)
            => Written (Entries (all).Where (e => e.Name != name).Append ((name, value)));

        /// <summary>Those that make sense; null if none do.</summary>
        public static string? Valid (string all, Func<string, bool> valid)
            => Written (Entries (all).Where (e => valid (e.Value))) is { Length: > 0 } written ? written : null;

        private static string Written (IEnumerable<(string Name, string Value)> entries)
            => string.Join (", ", entries.Select (e => $"{e.Name} {e.Value}"));

        private static IEnumerable<(string Name, string Value)> Entries (string? all)
        {
            foreach (var entry in all?.Split (',') ?? [])
                if (entry.Split (' ', StringSplitOptions.RemoveEmptyEntries) is [var name, var value])
                    yield return (name, value);
        }
    }
}
