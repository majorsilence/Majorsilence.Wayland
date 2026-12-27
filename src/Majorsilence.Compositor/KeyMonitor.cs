namespace Majorsilence.Compositor
{
    /// <summary>
    /// A key, as a screen reader is told of it: the modifiers in effect as XKB numbers them, and the key's
    /// number there too, which is the kernel's raised by eight.
    /// </summary>
    internal sealed record KeyReport (bool Released, uint State, uint Keysym, uint Unichar, ushort Keycode);

    /// <summary>
    /// What screen readers have asked of the keyboard: to hear every key, to have every key to themselves, or
    /// to have some of them. Asked on the bus's thread and consulted on the compositor's.
    /// </summary>
    internal sealed class KeyMonitor
    {
        // Pressed again this soon after being let go, a reader's own modifier goes to the application after all.
        private const long TwiceWithin = 600;

        private readonly object _lock = new ();
        private readonly Dictionary<string, Client> _clients = new (StringComparer.Ordinal);
        // Keys whose press was kept from the applications: so must their release be, and whoever heard of the
        // press is told of it, whatever has been let go in between.
        private readonly Dictionary<uint, List<string>> _taken = new ();
        private readonly Func<long> _now;
        private (uint Keysym, long At) _tapped;
        private uint _passing;

        public KeyMonitor (Func<long>? milliseconds = null) => _now = milliseconds ?? (() => Environment.TickCount64);

        /// <summary>Someone is to be told of a key.</summary>
        public event Action<string, KeyReport>? Reported;

        public bool Listening {
            get {
                lock (_lock)
                    return _clients.Count > 0 || _taken.Count > 0;
            }
        }

        // Where the pointer last was, and whether the next move is to be told of.
        private (int Process, double X, double Y) _pointer;
        private bool _awaitingMove;

        /// <summary>The pointer has moved since it was last asked after.</summary>
        public event Action? PointerMoved;

        /// <summary>
        /// The pointer is over a window of <paramref name="process"/>, 0 for none, at this place within it.
        /// </summary>
        public void Point (int process, double x, double y)
        {
            bool tell;
            lock (_lock) {
                if (_pointer == (process, x, y))
                    return;

                _pointer = (process, x, y);
                (tell, _awaitingMove) = (_awaitingMove, false);
            }

            if (tell)
                PointerMoved?.Invoke ();
        }

        /// <summary>Where the pointer is; its next move raises <see cref="PointerMoved"/>, once.</summary>
        public (int Process, double X, double Y) Locate ()
        {
            lock (_lock) {
                _awaitingMove = true;
                return _pointer;
            }
        }

        public void Watch (string client, bool watching) => Change (client, c => c.Watches = watching);

        public void Grab (string client, bool grabbing) => Change (client, c => c.Grabs = grabbing);

        /// <summary>
        /// Replaces the keys a client takes for itself: <paramref name="modifiers"/>, which are its own, along
        /// with whatever is pressed while one is down, and <paramref name="keystrokes"/>, each had with exactly
        /// those modifiers.
        /// </summary>
        public void Take (string client, IEnumerable<uint> modifiers, IEnumerable<(uint Keysym, uint State)> keystrokes)
            => Change (client, c => {
                c.Modifiers = modifiers.ToHashSet ();
                c.Keystrokes = keystrokes.ToHashSet ();
                c.Held.Clear ();
            });

        public void Remove (string client)
        {
            lock (_lock)
                _clients.Remove (client);
        }

        /// <summary>
        /// A key, by the kernel's number for it, has been pressed or let go. True if it is a screen reader's and
        /// no application is to have it. Nothing is told or taken on a locked screen: a password is nobody
        /// else's to hear.
        /// </summary>
        public bool Offer (uint code, bool pressed, uint keysym, uint unichar, uint state, bool locked)
        {
            var reports = new List<string> ();
            bool take;
            lock (_lock) {
                if (locked) {
                    foreach (var client in _clients.Values)
                        client.Held.Clear ();
                    return !pressed && _taken.Remove (code);
                }

                var twice = pressed && keysym == _tapped.Keysym && _now () - _tapped.At <= TwiceWithin;
                var mine = false;
                var everything = false;
                foreach (var (name, client) in _clients) {
                    var modifier = client.Modifiers.Contains (keysym);
                    var wanted = modifier || client.Held.Count > 0 || client.Keystrokes.Contains ((keysym, state));
                    if (client.Watches || client.Grabs || wanted)
                        reports.Add (name);
                    everything |= client.Grabs;
                    mine |= wanted && !(modifier && twice);
                    if (!pressed)
                        client.Held.Remove (code);
                    else if (modifier && !twice)
                        client.Held.Add (code);
                }

                if (pressed) {
                    take = everything || mine;
                    if (take)
                        _taken[code] = reports;
                    if (twice)
                        _passing = code;
                    // Any other key in between, and the next is not a second press.
                    _tapped = default;
                } else {
                    take = _taken.Remove (code, out var heard);
                    if (heard is not null)
                        reports = reports.Union (heard).Where (_clients.ContainsKey).ToList ();
                    // A tap of its own modifier that went to the reader is what a second one follows.
                    if (take && code != _passing && _clients.Values.Any (c => c.Modifiers.Contains (keysym)))
                        _tapped = (keysym, _now ());
                    if (code == _passing)
                        _passing = 0;
                }
            }

            var report = new KeyReport (!pressed, state, keysym, unichar, (ushort) (code + 8));
            foreach (var client in reports)
                Reported?.Invoke (client, report);
            return take;
        }

        private void Change (string name, Action<Client> change)
        {
            lock (_lock) {
                if (!_clients.TryGetValue (name, out var client))
                    _clients[name] = client = new Client ();
                change (client);
                if (!client.Watches && !client.Grabs && client.Modifiers.Count == 0 && client.Keystrokes.Count == 0)
                    _clients.Remove (name);
            }
        }

        private sealed class Client
        {
            public bool Watches, Grabs;
            public HashSet<uint> Modifiers = new ();
            public HashSet<(uint, uint)> Keystrokes = new ();
            // Its own modifiers that are down.
            public HashSet<uint> Held = new ();
        }
    }
}
