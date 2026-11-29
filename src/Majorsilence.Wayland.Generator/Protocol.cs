using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;

namespace Majorsilence.Wayland.Generator
{
    internal sealed class Argument
    {
        public string Name = "";
        public string Type = "";
        public string? Interface;
        public string? Enum;
        public bool AllowNull;
        public string? Summary;
    }

    internal sealed class Message
    {
        public string Name = "";
        public bool IsDestructor;
        public uint Since = 1;
        public string? Summary;
        public List<Argument> Arguments = new ();
    }

    internal sealed class EnumEntry
    {
        public string Name = "";
        public uint Value;
        public string? Summary;
    }

    internal sealed class EnumDefinition
    {
        public string Name = "";
        public bool IsBitfield;
        public string? Summary;
        public List<EnumEntry> Entries = new ();
    }

    internal sealed class InterfaceDefinition
    {
        public string Name = "";
        public uint Version = 1;
        public string? Summary;
        public List<Message> Requests = new ();
        public List<Message> Events = new ();
        public List<EnumDefinition> Enums = new ();
    }

    /// <summary>Parses protocol XML, rejecting anything the emitter would turn into wrong code.</summary>
    internal static class ProtocolParser
    {
        private static readonly string[] argument_types = { "int", "uint", "fixed", "string", "object", "new_id", "array", "fd" };

        public static List<InterfaceDefinition> Parse (string xml)
        {
            var root = XDocument.Parse (xml).Root;
            if (root is null || root.Name.LocalName != "protocol")
                throw new InvalidDataException ("The root element must be <protocol>.");

            return root.Elements ("interface").Select (ParseInterface).ToList ();
        }

        private static InterfaceDefinition ParseInterface (XElement element)
        {
            return new InterfaceDefinition {
                Name = Identifier (element),
                Version = Number (Required (element, "version")),
                Summary = Summary (element),
                Requests = element.Elements ("request").Select (ParseMessage).ToList (),
                Events = element.Elements ("event").Select (ParseMessage).ToList (),
                Enums = element.Elements ("enum").Select (ParseEnum).ToList ()
            };
        }

        private static Message ParseMessage (XElement element)
        {
            var since = (string?) element.Attribute ("since");
            var message = new Message {
                Name = Identifier (element),
                IsDestructor = (string?) element.Attribute ("type") == "destructor",
                Since = since is null ? 1 : Number (since),
                Summary = Summary (element),
                Arguments = element.Elements ("arg").Select (ParseArgument).ToList ()
            };

            if (message.Arguments.Count (a => a.Type == "new_id") > 1)
                throw new InvalidDataException ($"'{message.Name}' creates more than one object.");

            return message;
        }

        private static Argument ParseArgument (XElement element)
        {
            var argument = new Argument {
                Name = Identifier (element),
                Type = Required (element, "type"),
                Interface = (string?) element.Attribute ("interface"),
                Enum = (string?) element.Attribute ("enum"),
                AllowNull = (string?) element.Attribute ("allow-null") == "true",
                Summary = (string?) element.Attribute ("summary")
            };

            if (!argument_types.Contains (argument.Type))
                throw new InvalidDataException ($"Unknown argument type '{argument.Type}'.");
            if (argument.Interface is not null)
                CheckIdentifier (argument.Interface);
            if (argument.Enum is not null)
                foreach (var part in argument.Enum.Split ('.'))
                    CheckIdentifier (part);

            return argument;
        }

        private static EnumDefinition ParseEnum (XElement element)
        {
            return new EnumDefinition {
                Name = Identifier (element),
                IsBitfield = (string?) element.Attribute ("bitfield") == "true",
                Summary = Summary (element),
                Entries = element.Elements ("entry").Select (e => new EnumEntry {
                    // Entry names may start with a digit ("90"); the emitter prefixes those.
                    Name = CheckName (Required (e, "name")),
                    Value = Number (Required (e, "value")),
                    Summary = (string?) e.Attribute ("summary") ?? Summary (e)
                }).ToList ()
            };
        }

        private static string Required (XElement element, string attribute)
            => (string?) element.Attribute (attribute)
               ?? throw new InvalidDataException ($"<{element.Name.LocalName}> is missing '{attribute}'.");

        // Names become C# identifiers, so nothing but protocol-style names may get through.
        private static string Identifier (XElement element) => CheckIdentifier (Required (element, "name"));

        private static string CheckIdentifier (string name)
        {
            CheckName (name);
            if (char.IsDigit (name[0]))
                throw new InvalidDataException ($"'{name}' is not a valid name.");
            return name;
        }

        private static string CheckName (string name)
        {
            if (name.Length == 0 || !name.All (c => c == '_' || c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9'))
                throw new InvalidDataException ($"'{name}' is not a valid name.");
            return name;
        }

        private static uint Number (string text)
        {
            try {
                return text.StartsWith ("0x", System.StringComparison.OrdinalIgnoreCase)
                    ? System.Convert.ToUInt32 (text.Substring (2), 16)
                    : uint.Parse (text, System.Globalization.CultureInfo.InvariantCulture);
            } catch (System.Exception ex) when (ex is System.FormatException or System.OverflowException) {
                throw new InvalidDataException ($"'{text}' is not a number.");
            }
        }

        private static string? Summary (XElement element)
            => (string?) element.Element ("description")?.Attribute ("summary") ?? (string?) element.Attribute ("summary");
    }
}
