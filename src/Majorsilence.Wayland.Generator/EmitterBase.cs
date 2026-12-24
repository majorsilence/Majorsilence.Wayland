using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Majorsilence.Wayland.Generator
{
    /// <summary>What the client and server emitters share: text output, enums and the interface tables.</summary>
    internal abstract class EmitterBase
    {
        protected const string Runtime = "global::Majorsilence.Wayland.";

        private static readonly char[] whitespace = { ' ', '\t', '\r', '\n' };

        private readonly StringBuilder _out = new ();
        protected readonly InterfaceDefinition _interface;
        protected readonly string _class;

        protected EmitterBase (InterfaceDefinition definition)
        {
            _interface = definition;
            _class = Names.Pascal (definition.Name);
        }

        public StringBuilder Out => _out;

        protected void Line (int indent, string text) => _out.Append (' ', indent * 4).AppendLine (text);

        protected void Doc (int indent, string? summary, string fallback)
        {
            var text = string.IsNullOrWhiteSpace (summary) ? fallback : summary!;
            text = string.Join (" ", text.Split (whitespace, System.StringSplitOptions.RemoveEmptyEntries));
            Line (indent, $"/// <summary>{text.Replace ("&", "&amp;").Replace ("<", "&lt;").Replace (">", "&gt;")}</summary>");
        }

        protected void EmitEnums ()
        {
            foreach (var definition in _interface.Enums) {
                var name = _class + Names.Pascal (definition.Name);
                Doc (1, definition.Summary, $"{_interface.Name}.{definition.Name}");
                if (definition.IsBitfield)
                    Line (1, "[global::System.Flags]");
                Line (1, $"public enum {name} : uint");
                Line (1, "{");
                foreach (var entry in definition.Entries) {
                    var member = Names.Pascal (entry.Name);
                    if (char.IsDigit (member[0]))
                        member = Names.Pascal (definition.Name) + member;
                    Doc (2, entry.Summary, entry.Name);
                    Line (2, $"{member} = {entry.Value}u,");
                }

                Line (1, "}");
                Line (0, "");
            }
        }

        // The tables wayland-scanner would emit as C.
        protected void EmitDescriptor ()
        {
            Line (0, "");
            Line (2, $"private static readonly {Runtime}WaylandInterface s_descriptor = new {Runtime}WaylandInterface (");
            Line (3, $"\"{_interface.Name}\", {_interface.Version},");
            Messages (_interface.Requests, ",");
            Messages (_interface.Events, ");");
            Line (0, "");
            Line (2, "/// <inheritdoc/>");
            Line (2, $"public static {Runtime}WaylandInterface Descriptor => s_descriptor;");

            void Messages (List<Message> messages, string terminator)
            {
                Line (3, $"static () => new {Runtime}WaylandMessageDescriptor[] {{");
                foreach (var message in messages) {
                    var signature = new StringBuilder ();
                    if (message.Since > 1)
                        signature.Append (message.Since);
                    var types = new List<string> ();
                    foreach (var argument in message.Arguments) {
                        if (argument.AllowNull)
                            signature.Append ('?');
                        if (argument.Type == "new_id" && argument.Interface is null) {
                            signature.Append ("su");
                            types.Add ("null");
                            types.Add ("null");
                        }

                        signature.Append (argument.Type switch {
                            "int" => 'i', "uint" => 'u', "fixed" => 'f', "string" => 's',
                            "object" => 'o', "new_id" => 'n', "array" => 'a', _ => 'h'
                        });
                        types.Add (argument.Type is "object" or "new_id" && argument.Interface is not null
                            ? Names.Pascal (argument.Interface) + ".Descriptor"
                            : "null");
                    }

                    var list = types.Count == 0 ? "" : ", " + string.Join (", ", types);
                    // A lone null would be read as a null params array.
                    if (types.Count == 1 && types[0] == "null")
                        list = $", ({Runtime}WaylandInterface?) null";
                    Line (4, $"new {Runtime}WaylandMessageDescriptor (\"{message.Name}\", \"{signature}\"{list}),");
                }

                Line (3, "}" + terminator);
            }
        }

        protected static string Escape (string? text)
            => (text ?? "").Replace ("&", "&amp;").Replace ("<", "&lt;").Replace (">", "&gt;").Replace ("\n", " ");

        protected static string ProxyType (Argument argument)
            => argument.Interface is null ? Runtime + "WaylandProxy" : Names.Pascal (argument.Interface);

    }
}
