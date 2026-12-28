using System.Globalization;
using System.Runtime.CompilerServices;
using Majorsilence.Forms.Automation;
using Majorsilence.Forms.Backends;
using Tmds.DBus.Protocol;
using Received = Tmds.DBus.Protocol.Message;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Majorsilence.Forms.Wayland
{
    /// <summary>
    /// Describes this program's windows to screen readers such as Orca, over AT-SPI. The controls are drawn by the
    /// toolkit, so without this a reader finds nothing to read. It does nothing until accessibility is switched on
    /// for the session, which a screen reader does when it starts.
    /// </summary>
    /// <remarks>
    /// What is typed into a window with a password box is never described, not even as the box's name.
    /// </remarks>
    public sealed class AccessibilityBridge : IPathMethodHandler, IDisposable
    {
        private const string Prefix = "/org/a11y/atspi/accessible";
        private const string RootPath = Prefix + "/root", NullPath = "/org/a11y/atspi/null";
        private const string Accessible = "org.a11y.atspi.Accessible", Component = "org.a11y.atspi.Component";
        private const string ActionName = "org.a11y.atspi.Action", ApplicationName = "org.a11y.atspi.Application";
        private const string Properties = "org.freedesktop.DBus.Properties";

        // What AT-SPI calls the kinds of thing, by number.
        private enum Role
        {
            CheckBox = 7, ComboBox = 11, Frame = 23, Label = 29, List = 31, ListItem = 32, MenuItem = 35, PageTabList = 38,
            Panel = 39, PasswordText = 40, ProgressBar = 42, Button = 43, RadioButton = 44, ScrollBar = 48, Separator = 50,
            Slider = 51, Table = 55, TableCell = 56, Unknown = 67, Application = 75, Entry = 79
        }

        private sealed class Number
        {
            public int Value;
        }

        // Something described: the application, one of its windows, or something within one.
        private sealed record Node (string Path, Form? Form, AutomationElement? Element, bool Secret);

        private readonly string _session;
        private readonly string _name;
        private readonly IPlatformBackend _screen;
        private readonly ConditionalWeakTable<Form, Number> _numbers = new ();
        private int _lastNumber;
        private DBusConnection? _watching;
        private DBusConnection? _connection;
        private Majorsilence.Forms.Timer? _timer;
        // Who the registry says we hang from.
        private (string Name, string Path) _parent = (string.Empty, NullPath);
        private int _id;
        private bool _wanted, _disposed;
        private Form? _active;
        private (string Path, string Name)? _focused;
        private string? _chosen;

        private AccessibilityBridge (string session, string name)
        {
            _session = session;
            _name = name;
            _screen = Platform.Backend;
        }

        /// <inheritdoc/>
        public string Path => Prefix;

        /// <inheritdoc/>
        public bool HandlesChildPaths => true;

        /// <summary>True once a screen reader can find the windows.</summary>
        public bool Connected => _connection is not null;

        /// <summary>
        /// Watches the session bus at <paramref name="sessionBus"/> for accessibility being switched on. Call on
        /// the thread the windows belong to. Null where there is no bus to watch.
        /// </summary>
        /// <param name="sessionBus">The session bus's address.</param>
        /// <param name="name">What this program is called, to a screen reader.</param>
        public static AccessibilityBridge? Start (string? sessionBus, string name)
        {
            if (string.IsNullOrEmpty (sessionBus))
                return null;

            var bridge = new AccessibilityBridge (sessionBus, name);
            _ = bridge.WatchAsync ();
            // Looked at, not listened for: it takes in windows of every kind, and costs nothing while no one reads.
            bridge._timer = new Majorsilence.Forms.Timer { Interval = 200 };
            bridge._timer.Tick += (_, _) => bridge.Look ();
            bridge._timer.Start ();
            return bridge;
        }

        /// <inheritdoc/>
        public void Dispose ()
        {
            _disposed = true;
            _timer?.Dispose ();
            _watching?.Dispose ();
            _connection?.Dispose ();
            _connection = null;
        }

        /// <inheritdoc/>
        public ValueTask HandleMethodAsync (MethodContext context)
        {
            // The windows are the screen's thread's to look at.
            context.DisposesAsynchronously = true;
            _screen.Post (() => {
                using (context)
                    try {
                        Answer (context);
                    } catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or DBusExceptionBase) {
                        if (!context.ReplySent)
                            context.ReplyError ("org.freedesktop.DBus.Error.Failed", ex.Message);
                    }
            });
            return default;
        }

        private async Task WatchAsync ()
        {
            try {
                var connection = new DBusConnection (_session);
                _watching = connection;
                await connection.ConnectAsync ();
                await connection.AddMatchAsync (
                    new MatchRule { Type = MessageType.Signal, Interface = Properties, Member = "PropertiesChanged", Path = "/org/a11y/bus" },
                    static (Received m, object? _) => 0,
                    heard => {
                        if (heard.HasValue)
                            _ = CheckAsync ();
                    }, emitOnCapturedContext: false, ObserverFlags.None);
                await CheckAsync ();
            } catch (DBusExceptionBase ex) {
                Console.Error.WriteLine ($"Screen readers will not hear of these windows: {ex.Message}");
            }
        }

        // Connects when accessibility is switched on, and leaves when it is switched off.
        private async Task CheckAsync ()
        {
            if (_watching is not { } session)
                return;

            try {
                MessageBuffer Ask ()
                {
                    using var writer = session.GetMessageWriter ();
                    writer.WriteMethodCallHeader ("org.a11y.Bus", "/org/a11y/bus", Properties, "Get", "ss");
                    writer.WriteString ("org.a11y.Status");
                    writer.WriteString ("IsEnabled");
                    return writer.CreateMessage ();
                }

                var wanted = await session.CallMethodAsync (Ask (), static (Received m, object? _) => m.GetBodyReader ().ReadVariantValue ().GetBool (), null);
                if (wanted == _wanted || _disposed)
                    return;

                _wanted = wanted;
                if (!wanted) {
                    _screen.Post (() => {
                        _connection?.Dispose ();
                        (_connection, _active, _focused) = (null, null, null);
                    });
                    return;
                }

                MessageBuffer Address ()
                {
                    using var writer = session.GetMessageWriter ();
                    writer.WriteMethodCallHeader ("org.a11y.Bus", "/org/a11y/bus", "org.a11y.Bus", "GetAddress");
                    return writer.CreateMessage ();
                }

                var address = await session.CallMethodAsync (Address (), static (Received m, object? _) => m.GetBodyReader ().ReadString (), null);
                var connection = new DBusConnection (address);
                await connection.ConnectAsync ();
                connection.AddMethodHandler (this);

                MessageBuffer Embed ()
                {
                    using var writer = connection.GetMessageWriter ();
                    writer.WriteMethodCallHeader ("org.a11y.atspi.Registry", RootPath, "org.a11y.atspi.Socket", "Embed", "(so)");
                    writer.WriteStructureStart ();
                    writer.WriteString (connection.UniqueName!);
                    writer.WriteObjectPath (RootPath);
                    return writer.CreateMessage ();
                }

                var parent = await connection.CallMethodAsync (Embed (), static (Received m, object? _) => {
                    var reader = m.GetBodyReader ();
                    reader.AlignStruct ();
                    return (reader.ReadString (), reader.ReadObjectPathAsString ());
                }, null);
                _screen.Post (() => {
                    if (_disposed || !_wanted)
                        connection.Dispose ();
                    else
                        (_parent, _connection) = (parent, connection);
                });
            } catch (DBusExceptionBase ex) {
                Console.Error.WriteLine ($"Screen readers will not hear of these windows: {ex.Message}");
                _wanted = false;
            }
        }

        // What is in use and what has the focus, told of when either changes.
        private void Look ()
        {
            if (_connection is null)
                return;

            var active = Form.ActiveForm is { Visible: true, IsDisposed: false } form ? form : null;
            if (active != _active) {
                if (_active is not null) {
                    var before = PathOf (_active);
                    Emit (before, "Window", "Deactivate", string.Empty, 0, _active.Text);
                    Emit (before, "Object", "StateChanged", "active", 0);
                }

                _active = active;
                _focused = null;
                _chosen = null;
                if (active is not null) {
                    var now = PathOf (active);
                    Emit (RootPath, "Object", "ChildrenChanged", "add", Math.Max (0, Windows ().IndexOf (active)), child: now);
                    Emit (now, "Window", "Activate", string.Empty, 0, active.Text);
                    Emit (now, "Object", "StateChanged", "active", 1);
                }
            }

            if (_active is null)
                return;

            var window = Window (_active);
            // The choice in a list is often moved from elsewhere, as from a box that is searched in, and the
            // focus never goes to it: it is announced.
            if (window.Element!.Descendants ().FirstOrDefault (e => e.Role == "list")?.Value is { Length: > 0 } chosen && chosen != _chosen) {
                if (_chosen is not null)
                    Emit (window.Path, "Object", "Announcement", string.Empty, 1, chosen);
                _chosen = chosen;
            }

            var found = Focus (window);
            var focus = found is null ? ((string, string)?) null : (found.Path, Name (found));
            if (focus == _focused)
                return;

            if (_focused is { } old && old.Path != focus?.Item1)
                Emit (old.Path, "Object", "StateChanged", "focused", 0);
            if (focus is var (path, name)) {
                if (_focused?.Path == path)
                    Emit (path, "Object", "PropertyChange", "accessible-name", 0, name);
                else
                    Emit (path, "Object", "StateChanged", "focused", 1);
            }

            _focused = focus;
        }

        private void Emit (string path, string kind, string member, string minor, int detail, string? text = null, string? child = null)
        {
            if (_connection is not { } connection)
                return;

            var writer = connection.GetMessageWriter ();
            writer.WriteSignalHeader (null, path, "org.a11y.atspi.Event." + kind, member, "siiva{sv}");
            writer.WriteString (minor);
            writer.WriteInt32 (detail);
            writer.WriteInt32 (0);
            if (child is not null) {
                writer.WriteSignature ("(so)");
                Reference (ref writer, child);
            } else if (text is not null)
                writer.WriteVariantString (text);
            else
                writer.WriteVariantInt32 (0);
            writer.WriteDictionaryEnd (writer.WriteDictionaryStart ());
            connection.TrySendMessage (writer.CreateMessage ());
        }

        private static List<Form> Windows ()
            => Application.OpenForms.Cast<Form> ().Where (f => f.Visible && !f.IsDisposed).ToList ();

        private string PathOf (Form form)
        {
            var number = _numbers.GetValue (form, _ => new Number { Value = ++_lastNumber });
            return string.Create (CultureInfo.InvariantCulture, $"{Prefix}/{number.Value}");
        }

        private Node Window (Form form) => new (PathOf (form), form, AutomationProvider.BuildTree (form), HasSecret (form));

        private static bool HasSecret (Control.ControlCollection controls)
            => controls.Cast<Control> ().Any (c => c is TextBox { PasswordCharacter: not null and not '\0' } or TextBox { UseSystemPasswordChar: true }
                || HasSecret (c.Controls));

        private static bool HasSecret (Form form) => HasSecret (form.Controls);

        // What is hidden, as a page not being looked at, is not there to be read.
        private static List<AutomationElement> Shown (AutomationElement element) => element.Children.Where (c => c.Visible).ToList ();

        private static Node Child (Node parent, int index)
            => parent with { Path = string.Create (CultureInfo.InvariantCulture, $"{parent.Path}/{index}"), Element = Shown (parent.Element!)[index] };

        private Node? Find (string path)
        {
            if (path == RootPath)
                return new Node (RootPath, null, null, false);
            if (!path.StartsWith (Prefix + "/", StringComparison.Ordinal))
                return null;

            var parts = path[(Prefix.Length + 1)..].Split ('/');
            var node = Windows ().Where (f => PathOf (f) == $"{Prefix}/{parts[0]}").Select (Window).FirstOrDefault ();
            foreach (var part in parts.Skip (1)) {
                if (node is not { Element: { } within } || !int.TryParse (part, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                    || index >= Shown (within).Count)
                    return null;
                node = Child (node, index);
            }

            return node;
        }

        // The innermost that says it has the focus.
        private static Node? Focus (Node node)
        {
            for (var i = 0; i < Shown (node.Element!).Count; i++)
                if (Focus (Child (node, i)) is { } within)
                    return within;
            return node.Element!.Focused ? node : null;
        }

        private int ChildCount (Node node) => node.Element is { } element ? Shown (element).Count : Windows ().Count;

        private Node? ChildAt (Node node, int index)
        {
            if (index < 0 || index >= ChildCount (node))
                return null;
            return node.Element is null ? Window (Windows ()[index]) : Child (node, index);
        }

        private int IndexInParent (Node node)
        {
            if (node.Element is null)
                return -1;

            var last = node.Path[(node.Path.LastIndexOf ('/') + 1)..];
            return IsWindow (node) ? Windows ().IndexOf (node.Form!) : int.Parse (last, CultureInfo.InvariantCulture);
        }

        private bool IsWindow (Node node) => node.Form is not null && node.Path == PathOf (node.Form);

        private string ParentPath (Node node) => IsWindow (node) ? RootPath : node.Path[..node.Path.LastIndexOf ('/')];

        private Role RoleOf (Node node)
        {
            if (node.Element is not { } element)
                return Role.Application;
            if (IsWindow (node))
                return Role.Frame;

            return element.Role switch {
                "button" or "pushbutton" => Role.Button,
                "checkbox" or "checkbutton" => Role.CheckBox,
                "radio" or "radiobutton" => Role.RadioButton,
                "textbox" or "text" => node.Secret ? Role.PasswordText : Role.Entry,
                "combobox" => Role.ComboBox,
                "list" => Role.List,
                "listitem" => Role.ListItem,
                "label" or "statictext" => Role.Label,
                "tablist" or "pagetablist" => Role.PageTabList,
                "progressbar" => Role.ProgressBar,
                "scrollbar" => Role.ScrollBar,
                "slider" => Role.Slider,
                "separator" => Role.Separator,
                "menuitem" => Role.MenuItem,
                "table" or "datagridview" => Role.Table,
                "cell" => Role.TableCell,
                "group" or "grouping" or "pane" => Role.Panel,
                _ => Role.Unknown
            };
        }

        private static string RoleName (Role role) => role switch {
            Role.CheckBox => "check box", Role.ComboBox => "combo box", Role.Frame => "frame", Role.Label => "label",
            Role.List => "list", Role.ListItem => "list item", Role.MenuItem => "menu item", Role.PageTabList => "page tab list",
            Role.Panel => "panel", Role.PasswordText => "password text", Role.ProgressBar => "progress bar", Role.Button => "push button",
            Role.RadioButton => "radio button", Role.ScrollBar => "scroll bar", Role.Separator => "separator", Role.Slider => "slider",
            Role.Table => "table", Role.TableCell => "table cell", Role.Application => "application", Role.Entry => "entry",
            _ => "unknown"
        };

        private string Name (Node node)
        {
            if (node.Element is not { } element)
                return _name;

            // A box's name, where it was given none, is what is in it.
            if (node.Secret && RoleOf (node) == Role.PasswordText)
                return "Password";
            // A control's own name in the program is not for reading out.
            return element.Name == element.AutomationId && !IsWindow (node) ? string.Empty : element.Name;
        }

        private static bool Clickable (Role role)
            => role is Role.Button or Role.CheckBox or Role.RadioButton or Role.ListItem or Role.MenuItem or Role.ComboBox;

        private uint[] States (Node node)
        {
            // Where each state is, among the bits.
            const int active = 1, checkedState = 4, editable = 7, enabled = 8, focusable = 11, focused = 12, sensitive = 24,
                showing = 25, visible = 30, checkable = 41;
            var states = new uint[2];
            void Set (int state) => states[state / 32] |= 1u << (state % 32);

            Set (showing);
            Set (visible);
            var element = node.Element;
            if (element?.Enabled != false) {
                Set (enabled);
                Set (sensitive);
            }

            if (element is null)
                return states;

            var role = RoleOf (node);
            if (IsWindow (node) && node.Form == Form.ActiveForm)
                Set (active);
            if (Clickable (role) || role is Role.Entry or Role.PasswordText)
                Set (focusable);
            if (element.Focused)
                Set (focused);
            if (role is Role.Entry or Role.PasswordText)
                Set (editable);
            if (role is Role.CheckBox or Role.RadioButton) {
                Set (checkable);
                if (element.Value == "true")
                    Set (checkedState);
            }

            return states;
        }

        private static List<string> Interfaces (Node node, Role role)
        {
            var list = new List<string> { Accessible };
            if (node.Element is null)
                list.Add (ApplicationName);
            else {
                list.Add (Component);
                if (Clickable (role))
                    list.Add (ActionName);
            }

            return list;
        }

        private void Reference (ref MessageWriter writer, string path)
        {
            writer.WriteStructureStart ();
            writer.WriteString (path == NullPath ? string.Empty : _connection?.UniqueName ?? string.Empty);
            writer.WriteObjectPath (path);
        }

        private void Answer (MethodContext context)
        {
            var request = context.Request;
            var (on, member) = (request.InterfaceAsString, request.MemberAsString);
            if (_connection is null || Find (request.PathAsString!) is not { } node) {
                context.ReplyError ("org.freedesktop.DBus.Error.UnknownObject", "There is nothing there now.");
                return;
            }

            var reader = request.GetBodyReader ();
            switch (on) {
                case Properties when member == "Get": {
                    var (from, name) = (reader.ReadString (), reader.ReadString ());
                    if (!Has (node, from, name))
                        break;
                    var reply = context.CreateReplyWriter ("v");
                    Property (ref reply, node, from, name);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case Properties when member == "GetAll": {
                    var from = reader.ReadString ();
                    var reply = context.CreateReplyWriter ("a{sv}");
                    var all = reply.WriteDictionaryStart ();
                    foreach (var name in Names (from))
                        if (Has (node, from, name)) {
                            reply.WriteDictionaryEntryStart ();
                            reply.WriteString (name);
                            Property (ref reply, node, from, name);
                        }

                    reply.WriteDictionaryEnd (all);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case Properties when member == "Set": {
                    if (reader.ReadString () == ApplicationName && reader.ReadString () == "Id")
                        _id = reader.ReadVariantValue ().GetInt32 ();
                    var reply = context.CreateReplyWriter (null);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case Accessible:
                    AnswerAccessible (context, node, member!);
                    break;
                case Component when node.Element is not null:
                    AnswerComponent (context, node, member!);
                    break;
                case ActionName when Clickable (RoleOf (node)):
                    AnswerAction (context, node, member!);
                    break;
                case ApplicationName when member is "GetLocale" or "GetApplicationBusAddress": {
                    var reply = context.CreateReplyWriter ("s");
                    reply.WriteString (member == "GetLocale" ? CultureInfo.CurrentUICulture.Name : string.Empty);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
            }

            if (!context.ReplySent && !context.NoReplyExpected)
                context.ReplyUnknownMethodError ();
        }

        private static string[] Names (string on) => on switch {
            Accessible => ["version", "Name", "Description", "Parent", "ChildCount", "Locale", "AccessibleId", "HelpText"],
            ApplicationName => ["ToolkitName", "Version", "ToolkitVersion", "AtspiVersion", "InterfaceVersion", "Id"],
            ActionName => ["version", "NActions"],
            Component => ["version"],
            _ => []
        };

        private bool Has (Node node, string on, string name)
            => Names (on).Contains (name) && Interfaces (node, RoleOf (node)).Contains (on);

        private void Property (ref MessageWriter writer, Node node, string on, string name)
        {
            switch (name) {
                case "version" or "InterfaceVersion":
                    writer.WriteVariantUInt32 (1);
                    break;
                case "Name":
                    writer.WriteVariantString (Name (node));
                    break;
                case "Description" or "HelpText":
                    writer.WriteVariantString (node.Element?.HelpText ?? string.Empty);
                    break;
                case "Parent":
                    writer.WriteSignature ("(so)");
                    if (node.Element is not null)
                        Reference (ref writer, ParentPath (node));
                    else {
                        writer.WriteStructureStart ();
                        writer.WriteString (_parent.Name);
                        writer.WriteObjectPath (_parent.Path);
                    }

                    break;
                case "ChildCount":
                    writer.WriteVariantInt32 (ChildCount (node));
                    break;
                case "Locale":
                    writer.WriteVariantString (CultureInfo.CurrentUICulture.Name);
                    break;
                case "AccessibleId":
                    writer.WriteVariantString (node.Element?.AutomationId ?? string.Empty);
                    break;
                case "ToolkitName":
                    writer.WriteVariantString ("Majorsilence.Forms");
                    break;
                case "Version" or "ToolkitVersion":
                    writer.WriteVariantString (typeof (Form).Assembly.GetName ().Version?.ToString () ?? "0");
                    break;
                case "AtspiVersion":
                    writer.WriteVariantString ("2.1");
                    break;
                case "Id":
                    writer.WriteVariantInt32 (_id);
                    break;
                case "NActions":
                    writer.WriteVariantInt32 (1);
                    break;
            }
        }

        private void AnswerAccessible (MethodContext context, Node node, string member)
        {
            var role = RoleOf (node);
            switch (member) {
                case "GetChildAtIndex": {
                    var child = ChildAt (node, context.Request.GetBodyReader ().ReadInt32 ());
                    var reply = context.CreateReplyWriter ("(so)");
                    Reference (ref reply, child?.Path ?? NullPath);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetChildren": {
                    var reply = context.CreateReplyWriter ("a(so)");
                    var all = reply.WriteArrayStart (DBusType.Struct);
                    for (var i = 0; i < ChildCount (node); i++)
                        Reference (ref reply, ChildAt (node, i)!.Path);
                    reply.WriteArrayEnd (all);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetIndexInParent": {
                    var reply = context.CreateReplyWriter ("i");
                    reply.WriteInt32 (IndexInParent (node));
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetRelationSet": {
                    var reply = context.CreateReplyWriter ("a(ua(so))");
                    reply.WriteArrayEnd (reply.WriteArrayStart (DBusType.Struct));
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetRole": {
                    var reply = context.CreateReplyWriter ("u");
                    reply.WriteUInt32 ((uint) role);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetRoleName" or "GetLocalizedRoleName": {
                    var reply = context.CreateReplyWriter ("s");
                    reply.WriteString (RoleName (role));
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetState": {
                    var reply = context.CreateReplyWriter ("au");
                    reply.WriteArray (States (node));
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetAttributes": {
                    var reply = context.CreateReplyWriter ("a{ss}");
                    reply.WriteDictionaryEnd (reply.WriteDictionaryStart ());
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetApplication": {
                    var reply = context.CreateReplyWriter ("(so)");
                    Reference (ref reply, RootPath);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetInterfaces": {
                    var reply = context.CreateReplyWriter ("as");
                    reply.WriteArray (Interfaces (node, role).ToArray ());
                    context.Reply (reply.CreateMessage ());
                    break;
                }
            }
        }

        // Where a window is on the screen is not something a Wayland program knows: all is told within its window.
        private void AnswerComponent (MethodContext context, Node node, string member)
        {
            var element = node.Element!;
            var origin = IsWindow (node) ? element.Bounds.Location : AutomationProvider.BuildTree (node.Form!).Bounds.Location;
            var bounds = new Rectangle (element.Bounds.X - origin.X, element.Bounds.Y - origin.Y, element.Bounds.Width, element.Bounds.Height);
            var reader = context.Request.GetBodyReader ();
            switch (member) {
                case "Contains": {
                    var at = new Point (reader.ReadInt32 (), reader.ReadInt32 ());
                    var reply = context.CreateReplyWriter ("b");
                    reply.WriteBool (bounds.Contains (at));
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetAccessibleAtPoint": {
                    var at = new Point (reader.ReadInt32 () + origin.X, reader.ReadInt32 () + origin.Y);
                    var found = node;
                    // Later ones are drawn over earlier ones.
                    for (var i = Shown (found.Element!).Count - 1; i >= 0; i--)
                        if (Shown (found.Element!)[i].Bounds.Contains (at)) {
                            found = Child (found, i);
                            i = Shown (found.Element!).Count;
                        }

                    var reply = context.CreateReplyWriter ("(so)");
                    Reference (ref reply, element.Bounds.Contains (at) ? found.Path : NullPath);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetExtents": {
                    var reply = context.CreateReplyWriter ("(iiii)");
                    reply.WriteStructureStart ();
                    reply.WriteInt32 (bounds.X);
                    reply.WriteInt32 (bounds.Y);
                    reply.WriteInt32 (bounds.Width);
                    reply.WriteInt32 (bounds.Height);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetPosition" or "GetSize": {
                    var reply = context.CreateReplyWriter ("ii");
                    reply.WriteInt32 (member == "GetSize" ? bounds.Width : bounds.X);
                    reply.WriteInt32 (member == "GetSize" ? bounds.Height : bounds.Y);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetLayer": {
                    var reply = context.CreateReplyWriter ("u");
                    // Of a window, or of what is in one.
                    reply.WriteUInt32 (IsWindow (node) ? 7u : 3u);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetMDIZOrder": {
                    var reply = context.CreateReplyWriter ("n");
                    reply.WriteInt16 (-1);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetAlpha": {
                    var reply = context.CreateReplyWriter ("d");
                    reply.WriteDouble (1);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GrabFocus" or "ScrollTo" or "ScrollToPoint" or "SetExtents" or "SetPosition" or "SetSize": {
                    var reply = context.CreateReplyWriter ("b");
                    reply.WriteBool (false);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
            }
        }

        private static void AnswerAction (MethodContext context, Node node, string member)
        {
            switch (member) {
                case "GetName" or "GetLocalizedName" or "GetDescription" or "GetKeyBinding": {
                    var first = context.Request.GetBodyReader ().ReadInt32 () == 0;
                    var reply = context.CreateReplyWriter ("s");
                    reply.WriteString (first && member is "GetName" or "GetLocalizedName" ? "click" : string.Empty);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "GetActions": {
                    var reply = context.CreateReplyWriter ("a(sss)");
                    var all = reply.WriteArrayStart (DBusType.Struct);
                    reply.WriteStructureStart ();
                    reply.WriteString ("click");
                    reply.WriteString (string.Empty);
                    reply.WriteString (string.Empty);
                    reply.WriteArrayEnd (all);
                    context.Reply (reply.CreateMessage ());
                    break;
                }
                case "DoAction": {
                    var wanted = context.Request.GetBodyReader ().ReadInt32 () == 0 && node.Element!.Enabled;
                    var reply = context.CreateReplyWriter ("b");
                    reply.WriteBool (wanted);
                    context.Reply (reply.CreateMessage ());

                    // Answered first: what the click does may take the window away.
                    if (wanted)
                        new AutomationSession (node.Form!).Click (node.Element!);
                    break;
                }
            }
        }
    }
}
