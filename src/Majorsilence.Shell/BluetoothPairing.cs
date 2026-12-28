using System.Globalization;
using Tmds.DBus.Protocol;

namespace Majorsilence.Shell
{
    /// <summary>What a device being paired wants of the person.</summary>
    internal enum PairingAsks
    {
        /// <summary>Nothing here: there is something to do on the device.</summary>
        Nothing,
        /// <summary>Whether what it shows is what is shown here.</summary>
        YesNo,
        /// <summary>A code, typed here.</summary>
        Code
    }

    internal sealed record PairingPrompt (string Text, PairingAsks Asks);

    /// <summary>A device near enough to be paired with.</summary>
    internal sealed record FoundDevice (string Path, string Name);

    /// <summary>Finding and pairing Bluetooth devices. <see cref="Changed"/> is raised on any thread.</summary>
    internal interface IBluetoothPairing
    {
        IReadOnlyList<FoundDevice> Found { get; }

        PairingPrompt? Prompt { get; }

        /// <summary>How it is going, in words; null when there is nothing to say.</summary>
        string? Status { get; }

        event Action? Changed;

        /// <summary>Starts or stops looking for devices. Stopping gives up anything being asked.</summary>
        void Search (bool on);

        void Pair (string path);

        /// <summary>Answers <see cref="Prompt"/>.</summary>
        void Answer (bool yes, string code = "");
    }

    /// <summary>
    /// Those, from BlueZ on the system bus, with the <c>org.bluez.Agent1</c> it puts its questions to while a
    /// device of ours is being paired.
    /// </summary>
    internal sealed class BluetoothPairing : IBluetoothPairing, IPathMethodHandler, IDisposable
    {
        private const string Service = "org.bluez", Manager = "/org/bluez";
        private const string Adapter = "org.bluez.Adapter1", Device = "org.bluez.Device1", Agent = "org.bluez.Agent1";
        private const string Rejected = "org.bluez.Error.Rejected";

        private static readonly TimeSpan Longest = TimeSpan.FromMinutes (1);

        private readonly DBusConnection _connection;
        private readonly Lock _gate = new ();
        private CancellationTokenSource? _search;
        private TaskCompletionSource<(bool Yes, string Code)>? _answer;
        private string _bluez = string.Empty;
        private string? _adapter, _pairing;

        private BluetoothPairing (DBusConnection connection) => _connection = connection;

        public string Path => "/com/majorsilence/bluetooth/agent";

        public bool HandlesChildPaths => false;

        public IReadOnlyList<FoundDevice> Found { get; private set; } = [];

        public PairingPrompt? Prompt { get; private set; }

        public string? Status { get; private set; }

        public event Action? Changed;

        /// <summary>Null where there is no BlueZ to ask.</summary>
        public static BluetoothPairing? TryStart (string? address)
        {
            if (string.IsNullOrEmpty (address))
                return null;

            var connection = new DBusConnection (address);
            try {
                var pairing = new BluetoothPairing (connection);
                Task.Run (async () => {
                    await connection.ConnectAsync ();
                    connection.AddMethodHandler (pairing);
                    pairing._bluez = await connection.CallMethodAsync (Owner (connection),
                        static (Message m, object? _) => m.GetBodyReader ().ReadString (), null);
                    await connection.CallMethodAsync (Register (connection, pairing.Path));
                }).WaitAsync (TimeSpan.FromSeconds (5)).GetAwaiter ().GetResult ();
                return pairing;
            } catch (Exception ex) when (ex is DBusExceptionBase or TimeoutException) {
                Console.Error.WriteLine ($"No Bluetooth pairing: {ex.Message}");
                connection.Dispose ();
                return null;
            }
        }

        public void Search (bool on)
        {
            CancellationTokenSource? old;
            lock (_gate) {
                old = _search;
                _search = on ? new CancellationTokenSource (Longest) : null;
                if (on)
                    _ = LookAsync (_search!.Token);
            }

            old?.Cancel ();
            if (!on) {
                Give (false, string.Empty);
                (Found, Status) = ([], null);
                Changed?.Invoke ();
            }
        }

        public void Pair (string path)
        {
            if (Found.FirstOrDefault (f => f.Path == path) is not { } device)
                return;

            lock (_gate) {
                if (_pairing is not null)
                    return;

                _pairing = path;
            }

            _ = PairAsync (device);
        }

        public void Answer (bool yes, string code = "") => Give (yes, code);

        public void Dispose ()
        {
            Search (false);
            _connection.Dispose ();
        }

        public ValueTask HandleMethodAsync (MethodContext context)
        {
            var request = context.Request;
            if (request.InterfaceAsString != Agent)
                return default;

            if (request.SenderAsString != _bluez) {
                context.ReplyError (Rejected, "Only BlueZ may ask.");
                return default;
            }

            var member = request.MemberAsString;
            if (member is "Cancel" or "Release") {
                Give (false, string.Empty);
                Ask (null);
                Done (context);
                return default;
            }

            var reader = request.GetBodyReader ();
            // Only about the one being paired from here.
            if (reader.ReadObjectPathAsString () != _pairing) {
                context.ReplyError (Rejected, "Nothing is being paired with that.");
                return default;
            }

            switch (member) {
                case "DisplayPinCode":
                    Ask (new PairingPrompt ($"Type {reader.ReadString ()} on the device, then Enter.", PairingAsks.Nothing));
                    Done (context);
                    break;
                case "DisplayPasskey":
                    Ask (new PairingPrompt ($"Type {Digits (reader.ReadUInt32 ())} on the device, then Enter.", PairingAsks.Nothing));
                    Done (context);
                    break;
                case "RequestConfirmation":
                    Put (context, new PairingPrompt ($"Does the device show {Digits (reader.ReadUInt32 ())}?", PairingAsks.YesNo), null);
                    break;
                case "RequestPinCode":
                    Put (context, new PairingPrompt ("The device's code, then Enter:", PairingAsks.Code), "s");
                    break;
                case "RequestPasskey":
                    Put (context, new PairingPrompt ("The device's code, then Enter:", PairingAsks.Code), "u");
                    break;
                // Part of a pairing the person asked for.
                case "RequestAuthorization" or "AuthorizeService":
                    Done (context);
                    break;
            }

            return default;

            static string Digits (uint passkey) => passkey.ToString ("D6", CultureInfo.InvariantCulture);
        }

        private static void Done (MethodContext context)
        {
            using var reply = context.CreateReplyWriter (null);
            context.Reply (reply.CreateMessage ());
        }

        private void Ask (PairingPrompt? prompt)
        {
            Prompt = prompt;
            Changed?.Invoke ();
        }

        // Answered when the person has, so that BlueZ can call the question off meanwhile.
        private void Put (MethodContext context, PairingPrompt prompt, string? wanted)
        {
            var answer = new TaskCompletionSource<(bool Yes, string Code)> (TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_gate)
                _answer = answer;
            context.DisposesAsynchronously = true;
            Ask (prompt);
            _ = answer.Task.ContinueWith (answered => {
                using (context) {
                    var (yes, code) = answered.Result;
                    var number = 0u;
                    if (!yes || (wanted == "u" && !uint.TryParse (code, NumberStyles.None, CultureInfo.InvariantCulture, out number))) {
                        context.ReplyError (Rejected, "Not agreed to.");
                        return;
                    }

                    using var reply = context.CreateReplyWriter (wanted);
                    if (wanted == "s")
                        reply.WriteString (code);
                    else if (wanted == "u")
                        reply.WriteUInt32 (number);
                    context.Reply (reply.CreateMessage ());
                }
            }, TaskScheduler.Default);
        }

        private void Give (bool yes, string code)
        {
            TaskCompletionSource<(bool, string)>? answer;
            lock (_gate)
                (answer, _answer) = (_answer, null);
            if (answer is null)
                return;

            Ask (null);
            answer.TrySetResult ((yes, code));
        }

        private async Task PairAsync (FoundDevice device)
        {
            Status = $"Pairing with {device.Name}…";
            Changed?.Invoke ();
            try {
                await _connection.CallMethodAsync (Call (device.Path, Device, "Pair"));
                // So that it may connect by itself from now on.
                await _connection.CallMethodAsync (Trust (device.Path));
                Status = $"Paired with {device.Name}.";
                try {
                    await _connection.CallMethodAsync (Call (device.Path, Device, "Connect"));
                } catch (DBusExceptionBase ex) {
                    Console.Error.WriteLine ($"{device.Name} is paired but did not connect: {ex.Message}");
                }
            } catch (DBusExceptionBase ex) {
                Console.Error.WriteLine ($"Could not pair with {device.Name}: {ex.Message}");
                Status = $"Could not pair with {device.Name}.";
            } finally {
                lock (_gate)
                    _pairing = null;
                Give (false, string.Empty);
                Ask (null);
            }
        }

        // Has the adapter look about, and reads what it has seen until told to stop.
        private async Task LookAsync (CancellationToken stop)
        {
            try {
                (_adapter, _) = await ReadAsync ();
                if (_adapter is null)
                    return;

                await _connection.CallMethodAsync (Call (_adapter, Adapter, "StartDiscovery"));
                Status = "Looking for devices…";
                Changed?.Invoke ();
                try {
                    while (!stop.IsCancellationRequested) {
                        var (_, found) = await ReadAsync ();
                        if (!stop.IsCancellationRequested && !found.SequenceEqual (Found)) {
                            Found = found;
                            Changed?.Invoke ();
                        }

                        await Task.Delay (TimeSpan.FromSeconds (1), stop).ContinueWith (static _ => { }, TaskScheduler.Default);
                    }
                } finally {
                    await _connection.CallMethodAsync (Call (_adapter, Adapter, "StopDiscovery"));
                }
            } catch (DBusExceptionBase ex) {
                Console.Error.WriteLine ($"Looking for Bluetooth devices: {ex.Message}");
            }
        }

        private async Task<(string? Adapter, FoundDevice[] Found)> ReadAsync ()
        {
            MessageBuffer All ()
            {
                using var writer = _connection.GetMessageWriter ();
                writer.WriteMethodCallHeader (Service, "/", "org.freedesktop.DBus.ObjectManager", "GetManagedObjects");
                return writer.CreateMessage ();
            }

            return await _connection.CallMethodAsync (All (), static (Message m, object? _) => Read (m), null);
        }

        // The adapter, and the devices with a name that are not yet paired.
        private static (string? Adapter, FoundDevice[] Found) Read (Message message)
        {
            string? adapter = null;
            var found = new List<FoundDevice> ();
            var reader = message.GetBodyReader ();
            var all = reader.ReadDictionaryStart ();
            while (reader.HasNext (all)) {
                reader.AlignStruct ();
                var path = reader.ReadObjectPathAsString ();
                var interfaces = reader.ReadDictionaryStart ();
                while (reader.HasNext (interfaces)) {
                    reader.AlignStruct ();
                    var name = reader.ReadString ();
                    var values = reader.ReadDictionaryOfStringToVariantValue ();
                    if (name == Adapter)
                        adapter ??= path;
                    else if (name == Device && values.TryGetValue ("Name", out var called)
                        && !(values.TryGetValue ("Paired", out var paired) && paired.GetBool ()))
                        found.Add (new FoundDevice (path, NotificationService.Plain (called.GetString (), 60)));
                }
            }

            return (adapter, found.OrderBy (f => f.Name, StringComparer.CurrentCulture).ThenBy (f => f.Path, StringComparer.Ordinal).ToArray ());
        }

        private MessageBuffer Call (string path, string what, string member)
        {
            using var writer = _connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Service, path, what, member);
            return writer.CreateMessage ();
        }

        private MessageBuffer Trust (string path)
        {
            using var writer = _connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Service, path, "org.freedesktop.DBus.Properties", "Set", "ssv");
            writer.WriteString (Device);
            writer.WriteString ("Trusted");
            writer.WriteVariantBool (true);
            return writer.CreateMessage ();
        }

        private static MessageBuffer Owner (DBusConnection connection)
        {
            using var writer = connection.GetMessageWriter ();
            writer.WriteMethodCallHeader ("org.freedesktop.DBus", "/org/freedesktop/DBus", "org.freedesktop.DBus", "GetNameOwner", "s");
            writer.WriteString (Service);
            return writer.CreateMessage ();
        }

        private static MessageBuffer Register (DBusConnection connection, string path)
        {
            using var writer = connection.GetMessageWriter ();
            writer.WriteMethodCallHeader (Service, Manager, "org.bluez.AgentManager1", "RegisterAgent", "os");
            writer.WriteObjectPath (path);
            writer.WriteString ("KeyboardDisplay");
            return writer.CreateMessage ();
        }
    }
}
