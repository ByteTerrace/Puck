using Xunit;

namespace Puck.Analyzers.Tests;

/// <summary>
/// Exercises <see cref="ArtifactPathAnalyzer"/> over small compilations: in a CLI assembly a literal, an interpolated
/// string or a Combine segment naming <c>artifacts/</c> is refused, while prose, a path through the door, the door
/// itself, a test assembly and an assembly outside the CLI pass.
/// </summary>
public sealed class ArtifactPathAnalyzerTests {
    private const string CliAssembly = "Puck.Cli.Subject";
    private const string Id = "ART001";
    // The door as build/RepositoryPaths.cs spells it, reduced to the member a caller resolves through.
    private const string Door = """
        namespace Puck {
            internal static class RepositoryPaths {
                public static string Artifact(string relativePath) => System.IO.Path.Combine("root", "artifacts", relativePath);
            }
        }

        """;

    private static AnalysisResult Run(string body, string assemblyName = CliAssembly, bool withXunit = false) {
        var compilation = Harness.Compile(
            assemblyName: assemblyName,
            sources: [
                new SourceFile(
                    Name: "RepositoryPaths.cs",
                    Text: Door
                ),
                new SourceFile(
                    Name: "Subject.cs",
                    Text: ("namespace Subject.Assembly;\n\n" + body)
                ),
            ]
        );
        var result = Harness.Analyze(
            analyzer: new ArtifactPathAnalyzer(),
            compilation: (withXunit
                ? compilation
                : compilation.WithReferences(references: Harness.RuntimeReferences.Where(predicate: static reference => !(reference.Display ?? string.Empty).Contains(value: "xunit", comparisonType: StringComparison.OrdinalIgnoreCase))))
        );

        Assert.True(
            condition: result.CompilesCleanly,
            userMessage: result.CompilerErrorText
        );

        return result;
    }
    private static string[] Messages(AnalysisResult result) => [.. result.WithId(id: Id).Select(selector: static diagnostic => diagnostic.GetMessage())];

    [Fact]
    public void ALiteralPathIsRefused() {
        var result = Run(body: """
            public static class Subject {
                public const string Report = "artifacts/scan/report.json";
                public const string AzFile = "@artifacts/azure/parameters.json";
            }

            """);

        Assert.Equal(
            actual: Messages(result: result).Select(selector: static message => message[..message.IndexOf(value: " spells", comparisonType: StringComparison.Ordinal)]),
            expected: ["The literal \"artifacts/scan/report.json\"", "The literal \"@artifacts/azure/parameters.json\""]
        );
        Assert.All(
            action: static diagnostic => Assert.Equal(actual: diagnostic.Severity, expected: Microsoft.CodeAnalysis.DiagnosticSeverity.Error),
            collection: result.WithId(id: Id)
        );
    }
    [Fact]
    public void AnInterpolatedPathIsRefused() {
        var result = Run(body: """
            public static class Subject {
                public static string Report(string name) => $"artifacts/{name}/report.json";
            }

            """);

        Assert.Contains(
            actualString: result.Single(id: Id).GetMessage(),
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "The interpolated string beginning \"artifacts/\" spells a path into the repository's artifacts directory; resolve it through RepositoryPaths.Artifact"
        );
    }
    [Fact]
    public void ACombineSegmentIsRefused() {
        var result = Run(body: """
            public static class Subject {
                public static string Combined(string root) => System.IO.Path.Combine(root, "artifacts", "scan");
                public static string Joined(string root) => System.IO.Path.Join(root, "artifacts");
            }

            """);

        Assert.Equal(
            actual: result.WithId(id: Id).Length,
            expected: 2
        );
    }
    [Fact]
    public void ProseAndNamesThatAreNoPathPass() {
        var result = Run(body: """
            public static class Subject {
                public const string Help = "Writes its report under artifacts/scan unless --output names a directory.";
                public const string Verb = "artifacts";
                public static readonly string[] Skipped = ["artifacts", "bin", "obj"];
            }

            """);

        Assert.Empty(collection: result.WithId(id: Id));
    }
    [Fact]
    public void APathThroughTheDoorPasses() {
        var result = Run(body: """
            public static class Subject {
                public static string Report => Puck.RepositoryPaths.Artifact(relativePath: "scan/report.json");
            }

            """);

        Assert.Empty(collection: result.WithId(id: Id));
    }
    [Fact]
    public void AnAssemblyOutsideTheCliPasses() {
        var body = """
            public static class Subject {
                public const string Report = "artifacts/scan/report.json";
            }

            """;

        Assert.Empty(collection: Run(assemblyName: "Puck.World", body: body).WithId(id: Id));
        Assert.Empty(collection: Run(assemblyName: "Puck.Client", body: body).WithId(id: Id));
        Assert.Single(collection: Run(assemblyName: "Puck.Cli", body: body).WithId(id: Id));
    }
    [Fact]
    public void ATestAssemblyIsExempt() {
        var result = Run(withXunit: true, body: """
            public static class Subject {
                public const string Report = "artifacts/scan/report.json";
            }

            """);

        Assert.Empty(collection: result.WithId(id: Id));
    }
}
