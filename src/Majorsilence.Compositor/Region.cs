using SkiaSharp;

namespace Majorsilence.Compositor
{
    /// <summary>A <c>wl_region</c>: rectangles added and taken away, in order.</summary>
    internal sealed class Region
    {
        // Enough for any real shape, and a bound on what a client can make us keep.
        private const int MaxOperations = 1024;

        private readonly List<(SKRectI Area, bool Add)> _operations = new ();

        public bool Change (int x, int y, int width, int height, bool add)
        {
            if (_operations.Count == MaxOperations)
                return false;

            _operations.Add ((SKRectI.Create (x, y, width, height), add));
            return true;
        }

        public Region Copy ()
        {
            var copy = new Region ();
            copy._operations.AddRange (_operations);
            return copy;
        }

        public bool Contains (int x, int y)
        {
            for (var i = _operations.Count - 1; i >= 0; i--)
                if (_operations[i].Area.Contains (x, y))
                    return _operations[i].Add;
            return false;
        }
    }
}
