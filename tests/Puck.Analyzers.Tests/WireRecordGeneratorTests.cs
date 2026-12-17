using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Puck.Analyzers.Tests;

/// <summary>Exercises <see cref="WireRecordGenerator"/>'s classification rule (WIRE006) and its refusal of a malformed
/// attribute (WIRE007) over small compilations.</summary>
public sealed class WireRecordGeneratorTests {
    // The classification attributes, declared where the generator looks for them; the generated codec is not compiled,
    // only the generator's own diagnostics are read.
    private const string Attributes = """
        namespace Puck.Networking {
            [System.AttributeUsage(System.AttributeTargets.Struct | System.AttributeTargets.Class)]
            public sealed class WireRecordAttribute : System.Attribute { public bool Deltas { get; set; } }
            [System.AttributeUsage(System.AttributeTargets.Field | System.AttributeTargets.Property | System.AttributeTargets.Parameter)]
            public sealed class WireSentAttribute : System.Attribute { public int Cap { get; set; } public bool Count16 { get; set; } }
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

    [Fact]
    public void ARequiredClassificationOnAnImportedShapeIsCheckedAtItsUse() {
        var protocol = Harness.Compile("Protocol", new SourceFile("Protocol.cs", Attributes + """
            namespace Puck.Networking {
                [System.AttributeUsage(System.AttributeTargets.Assembly)]
                public sealed class WireShapeAttribute(System.Type type) : System.Attribute {
                    public System.Type Type { get; } = type;
                    public bool RequireClassification { get; set; }
                }
            }
            public record struct Entry([Puck.Networking.WireSent] int Sent, int Forgotten);
            """));
        using var image = new MemoryStream();
        Assert.True(protocol.Emit(image, cancellationToken: TestContext.Current.CancellationToken).Success);
        var server = Harness.Compile("Server", new SourceFile("Sample.cs", """
            using Puck.Networking;
            [assembly: WireShape(typeof(Entry), RequireClassification = true)]
            [WireRecord]
            public partial record struct Sample([WireSent] Entry Value);
            """)).AddReferences(MetadataReference.CreateFromImage(image.ToArray()));
        var driver = CSharpGeneratorDriver.Create(new WireRecordGenerator()).RunGenerators(server, TestContext.Current.CancellationToken);
        Assert.Equal("Forgotten", Refused(Assert.Single(driver.GetRunResult().Diagnostics)));
    }

    [Fact]
    public void AShortCountRequiresACollectionThatFits() {
        Assert.Empty(Run("""
            [Puck.Networking.WireRecord]
            public partial record struct Captures([Puck.Networking.WireSent(Cap = 65535, Count16 = true)] int[] Ticks);
            """));
        var faults = Run("""
            [Puck.Networking.WireRecord]
            public partial record struct Captures(
                [Puck.Networking.WireSent(Cap = 65536, Count16 = true)] int[] Ticks,
                [Puck.Networking.WireSent(Count16 = true)] int Offset);
            """);
        Assert.Equal(2, faults.Length);
        Assert.All(faults, fault => Assert.Equal(WireRecordGenerator.BadDeclaration.Id, fault.Id));
    }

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
    // THE LAW: an attribute whose arguments do not bind to its declaration (here a [WireDerived] naming no method, which
    // the compiler also refuses) is reported as malformed, and the generator does not fail.
    [Fact]
    public void AMalformedAttributeIsReportedNotThrown() {
        Assert.Equal(expected: [WireRecordGenerator.Malformed.Id], actual: Run(body: """
            [Puck.Networking.WireRecord]
            public partial struct Sample {
                [Puck.Networking.WireSent] public int Sent;
                [Puck.Networking.WireDerived] public int Sum;
            }
            """).Select(selector: static diagnostic => diagnostic.Id));
    }
}
