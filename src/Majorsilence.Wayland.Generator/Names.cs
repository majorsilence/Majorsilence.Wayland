using System.Text;

namespace Majorsilence.Wayland.Generator
{
    /// <summary>
    /// Protocol names to C# names. The mapping depends only on the name, so that a protocol compiled in one
    /// assembly can refer to a type generated in another.
    /// </summary>
    internal static class Names
    {
        public static string Pascal (string name)
        {
            var result = new StringBuilder (name.Length);
            var upper = true;
            foreach (var c in name) {
                if (c == '_') {
                    upper = true;
                    continue;
                }

                result.Append (upper ? char.ToUpperInvariant (c) : c);
                upper = false;
            }

            return result.ToString ();
        }

        public static string Camel (string name)
        {
            var pascal = Pascal (name);
            var camel = char.ToLowerInvariant (pascal[0]) + pascal.Substring (1);
            return IsKeyword (camel) ? "@" + camel : camel;
        }

        /// <summary>The C# enum for an <c>enum="name"</c> or <c>enum="interface.name"</c> attribute.</summary>
        public static string Enum (string reference, string currentInterface)
        {
            var dot = reference.IndexOf ('.');
            return dot < 0
                ? Pascal (currentInterface) + Pascal (reference)
                : Pascal (reference.Substring (0, dot)) + Pascal (reference.Substring (dot + 1));
        }

        private static bool IsKeyword (string name)
            => Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind (name) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None;
    }
}
