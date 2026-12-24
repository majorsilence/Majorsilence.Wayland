using System;
using System.IO;
using System.Text;
using System.Xml;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Majorsilence.Wayland.Generator
{
    /// <summary>Generates client proxies from the project's <c>WaylandProtocol</c> items.</summary>
    [Generator (LanguageNames.CSharp)]
    public sealed class ProtocolGenerator : IIncrementalGenerator
    {
        private static readonly DiagnosticDescriptor invalid_protocol = new (
            "MSWL001", "Invalid Wayland protocol", "{0}: {1}", "Majorsilence.Wayland",
            DiagnosticSeverity.Error, isEnabledByDefault: true);

        /// <inheritdoc/>
        public void Initialize (IncrementalGeneratorInitializationContext context)
        {
            var protocols = context.AdditionalTextsProvider
                .Combine (context.AnalyzerConfigOptionsProvider)
                .Where (static pair => pair.Right.GetOptions (pair.Left)
                    .TryGetValue ("build_metadata.AdditionalFiles.WaylandProtocol", out var value) && value == "true")
                .Select (static (pair, cancellation) => (
                    pair.Left.Path,
                    Text: pair.Left.GetText (cancellation)?.ToString () ?? string.Empty,
                    // "Client" (the default), "Server" or "Both".
                    Role: pair.Right.GetOptions (pair.Left).TryGetValue ("build_metadata.AdditionalFiles.WaylandRole", out var role) ? role : ""));

            context.RegisterSourceOutput (protocols, static (output, protocol) => {
                var name = Path.GetFileNameWithoutExtension (protocol.Path);
                try {
                    var interfaces = ProtocolParser.Parse (protocol.Text);
                    if (protocol.Role != "Server")
                        output.AddSource (name + ".g.cs", SourceText.From (ClientEmitter.Emit (interfaces), Encoding.UTF8));
                    if (protocol.Role is "Server" or "Both")
                        output.AddSource (name + ".server.g.cs", SourceText.From (ServerEmitter.Emit (interfaces), Encoding.UTF8));
                } catch (Exception ex) when (ex is XmlException or InvalidDataException) {
                    output.ReportDiagnostic (Diagnostic.Create (invalid_protocol, Location.None, Path.GetFileName (protocol.Path), ex.Message));
                }
            });
        }
    }
}
