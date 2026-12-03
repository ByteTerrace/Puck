using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Puck.Analyzers.Tests;

/// <summary>Exercises <see cref="WireRecordGenerator"/>'s classification rule (WIRE006) over small compilations.</summary>
public sealed class WireRecordGeneratorTests {
    // The classification attributes, declared where the generator looks for them; the generated codec is not compiled,
    // only the generator's own diagnostics are read.
    private const string Attributes = """
        namespace Puck.Networking {
            [System.AttributeUsage(System.AttributeTargets.Struct | System.AttributeTargets.Class)]
            public sealed class WireRecordAttribute : System.Attribute { public bool Deltas { get; set; } }
            [System.AttributeUsage(System.AttributeTargets.Field | System.AttributeTargets.Property | System.AttributeTargets.Parameter)]
            public sealed class WireSentAttribute : System.Attribute { }
            [System.AttributeUsage(System.AttributeTargets.Field | System.AttributeTargets.Property | System.AttributeTargets.Parameter)]
            public sealed class WireLocalAttribute(string reason) : System.Attribute { public string Reason { get; } = reason; }
            [System.AttributeUsage(System.AttributeTargets.Field | System.AttributeTargets.Property | System.AttributeTargets.Parameter)]
            public sealed class WireDerivedAttribute(string method) : System.Attribute { public string Method { get; } = method; }
        }

        """;

    private static Diagnostic[] Run(string body) {
        var compilation = Harness.Compile(
            assemblyName: Harness.DefaultAssemblyName,
            sources: new SourceFile(Name: "Subject.cs", Text: (Attributes + "namespace Subject.Assembly {\n" + body + "\n}\n"))
        );
        var driver = CSharpGeneratorDriver.Create(new WireRecordGenerator()).RunGenerators(compilation: compilation);

        return [.. driver.GetRunResult().Diagnostics];
    }
    // The member a WIRE006 names; any other diagnostic names itself, so the assertion shows it.
    private static string Refused(Diagnostic diagnostic) =>
        ((diagnostic.Id == WireRecordGenerator.Unclassified.Id) ? diagnostic.GetMessage(formatProvider: System.Globalization.CultureInfo.InvariantCulture).Split(separator: '\'')[1] : diagnostic.ToString());

    // THE LAW: a wire record member with no classification, or with two, fails the build; the same record with every
    // member classified once passes it.
    [Fact]
    public void AMemberNotClassifiedExactlyOnceFailsTheBuild() {
        Assert.Equal(expected: ["Both", "Forgotten"], actual: Run(body: """
            [Puck.Networking.WireRecord]
            public partial struct Sample {
                [Puck.Networking.WireSent] public int Sent;
                public int Forgotten;
                [Puck.Networking.WireSent, Puck.Networking.WireLocal("scratch")] public int Both;
            }
            """).Select(selector: Refused).Order(comparer: StringComparer.Ordinal));
        Assert.Empty(collection: Run(body: """
            [Puck.Networking.WireRecord]
            public partial struct Sample {
                [Puck.Networking.WireSent] public int Sent;
                [Puck.Networking.WireLocal("scratch")] public int Forgotten;
                [Puck.Networking.WireDerived(nameof(Rebuild))] public int Both;

                private static int Rebuild(in Sample sample) => sample.Sent;
            }
            """));
    }
}
