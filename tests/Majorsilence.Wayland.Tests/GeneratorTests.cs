using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using Majorsilence.Wayland.Generator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Majorsilence.Wayland.Tests
{
    public class GeneratorTests
    {
        private const string Small = """
            <protocol name="small">
              <interface name="mswt_small" version="2">
                <request name="make"><arg name="id" type="new_id" interface="mswt_small"/></request>
                <event name="ping"><arg name="serial" type="uint"/></event>
              </interface>
            </protocol>
            """;

        // Set MAJORSILENCE_WRITE_SNAPSHOT=1 to accept a deliberate change to the generated code.
        [Fact]
        public void Output_matches_the_snapshot ()
        {
            var result = Run (Small);
            var actual = Assert.Single (result.GeneratedTrees).ToString ().ReplaceLineEndings ("\n");
            var path = Path.Combine (SourceDirectory (), "Snapshots", "small.g.cs.txt");

            if (Environment.GetEnvironmentVariable ("MAJORSILENCE_WRITE_SNAPSHOT") == "1")
                File.WriteAllText (path, actual);

            Assert.Equal (File.ReadAllText (path).ReplaceLineEndings ("\n"), actual);
        }

        [Theory]
        [InlineData ("<protocol")]
        [InlineData ("<nonsense/>")]
        [InlineData ("<protocol name='p'><interface name='a b' version='1'/></protocol>")]
        [InlineData ("<protocol name='p'><interface name='a' version='x'/></protocol>")]
        [InlineData ("<protocol name='p'><interface name='a' version='1'><request name='r'><arg name='v' type='float'/></request></interface></protocol>")]
        public void A_bad_protocol_is_a_diagnostic_not_a_crash (string xml)
        {
            var result = Run (xml);

            Assert.Equal ("MSWL001", Assert.Single (result.Diagnostics).Id);
            Assert.Empty (result.GeneratedTrees);
        }

        private static string SourceDirectory ([CallerFilePath] string file = "") => Path.GetDirectoryName (file)!;

        private static GeneratorDriverRunResult Run (string xml)
        {
            var compilation = CSharpCompilation.Create ("generated");
            var driver = CSharpGeneratorDriver.Create (
                [new ProtocolGenerator ().AsSourceGenerator ()],
                [new ProtocolText (xml)],
                optionsProvider: new Options ());

            return driver.RunGenerators (compilation, TestContext.Current.CancellationToken).GetRunResult ();
        }

        private sealed class ProtocolText (string text) : AdditionalText
        {
            public override string Path => "small.xml";

            public override SourceText GetText (CancellationToken cancellationToken = default) => SourceText.From (text);
        }

        // Marks every additional file as a protocol, as the .targets file does.
        private sealed class Options : AnalyzerConfigOptionsProvider
        {
            private static readonly AnalyzerConfigOptions marked = new Values (
                ImmutableDictionary<string, string>.Empty.Add ("build_metadata.AdditionalFiles.WaylandProtocol", "true"));

            public override AnalyzerConfigOptions GlobalOptions => marked;

            public override AnalyzerConfigOptions GetOptions (SyntaxTree tree) => marked;

            public override AnalyzerConfigOptions GetOptions (AdditionalText textFile) => marked;
        }

        private sealed class Values (ImmutableDictionary<string, string> values) : AnalyzerConfigOptions
        {
            public override bool TryGetValue (string key, out string value)
            {
                var found = values.TryGetValue (key, out var result);
                value = result ?? string.Empty;
                return found;
            }
        }
    }
}
