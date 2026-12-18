using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

using Puck.Cli.Format.Rewriters;

using Xunit;

namespace Puck.Cli.Format.Tests;

/// <summary>
/// Compiles both sides of each rewrite. A call can still bind to the same method and fail to compile.
/// </summary>
public sealed class NamedArgsRewriterTests {
    private const string Receiver = """
        namespace Sample;

        using System.Linq;

        internal sealed class Box {
            public Box? Inner;

            public int Take(int b, string a) => b;
        }

        """;

    private static readonly MetadataReference[] References = ((string)AppContext.GetData(name: "TRUSTED_PLATFORM_ASSEMBLIES")!)
        .Split(separator: Path.PathSeparator)
        .Select(selector: static path => MetadataReference.CreateFromFile(path: path))
        .ToArray<MetadataReference>();

    private static string Rewrite(string body, string? syntacticPass = null) {
        var tree = CSharpSyntaxTree.ParseText(text: (Receiver + body));
        var compilation = CSharpCompilation.Create(
            assemblyName: "Sample",
            options: new CSharpCompilationOptions(outputKind: OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable),
            references: References,
            syntaxTrees: [tree]
        );

        Assert.Empty(collection: compilation.GetDiagnostics().Where(predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error)));

        if (syntacticPass is not null) {
            var pass = FormatPasses.All.Single(predicate: candidate => (candidate.Name == syntacticPass));
            var merged = CSharpSyntaxTree.ParseText(text: pass.Apply(node: tree.GetRoot()).ToFullString());

            compilation = compilation.ReplaceSyntaxTree(newTree: merged, oldTree: tree);
            tree = merged;
        }

        var rewritten = new NamedArgsRewriter(model: compilation.GetSemanticModel(syntaxTree: tree)).Visit(node: tree.GetRoot())!.ToFullString();
        var formatted = CSharpSyntaxTree.ParseText(text: rewritten);
        var result = compilation.ReplaceSyntaxTree(newTree: formatted, oldTree: tree);

        Assert.Empty(collection: result.GetDiagnostics().Where(predicate: static diagnostic => (diagnostic.Severity == DiagnosticSeverity.Error)));
        Assert.Equal(actual: new NamedArgsRewriter(model: result.GetSemanticModel(syntaxTree: formatted)).Visit(node: formatted.GetRoot())!.ToFullString(), expected: rewritten);

        return rewritten;
    }

    [InlineData("box?.Take(1, \"x\")", "box?.Take(a: \"x\", b: 1)")]
    [InlineData("box?.Inner?.Take(1, \"x\")", "box?.Inner?.Take(a: \"x\", b: 1)")]
    [InlineData("box?.Inner!.Take(1, \"x\")", "box?.Inner!.Take(a: \"x\", b: 1)")]
    [InlineData("box!.Take(1, \"x\")", "box!.Take(a: \"x\", b: 1)")]
    [Theory]
    public void ACallThroughAConditionalAccessIsNamedLikeAnyOther(string call, string named) {
        var rewritten = Rewrite(body: $$"""
            internal static class Use {
                public static int? Run(Box? box) => {{call}};
            }

            """);

        Assert.Contains(
            actualString: rewritten,
            expectedSubstring: named
        );
    }
    [Fact]
    public void AChainOfInterpolationsRemainsAHandlerConversion() {
        var rewritten = Rewrite(body: """
            internal static class Use {
                private const string Label = "co" + "unt";
                public static string Run(System.IFormatProvider culture, int count) =>
                    string.Create(culture, $"{Label}" + $"={count}" + $"!");
            }
            """, syntacticPass: "string-merge");

        Assert.Contains(actualString: rewritten, expectedSubstring: """Label = "count";""");
        Assert.Contains(actualString: rewritten, expectedSubstring: """string.Create(provider: culture, handler: $"{Label}" + $"={count}" + $"!")""");
    }
    [Fact]
    public void AHandlerFollowsItsForwardedArgumentEvenWhenAlreadyNamed() {
        var rewritten = Rewrite(body: """
            internal static class Use {
                public static void Run(System.Text.StringBuilder text, System.IFormatProvider culture, int count) {
                    _ = text.Append(culture, $"count {count}");
                    _ = text.Append(provider: culture, handler: $"total {count}");
                }
            }
            """);

        Assert.Contains(actualString: rewritten, expectedSubstring: """text.Append(provider: culture, handler: $"count {count}")""");
        Assert.Contains(actualString: rewritten, expectedSubstring: """text.Append(provider: culture, handler: $"total {count}")""");
    }
    [InlineData("System.Linq.Expressions.Expression<System.Func<int>> Run(Box box) => () => box.Take(1, \"x\")")]
    [InlineData("IQueryable<int> Run(Box box, IQueryable<int> xs) => from x in xs select box.Take(1, \"x\")")]
    [Theory]
    public void ExpressionTreesRequireNamesInParameterOrder(string member) {
        var rewritten = Rewrite(body: $"internal static class Use {{ public static {member}; }}");

        Assert.Contains(actualString: rewritten, expectedSubstring: """box.Take(b: 1, a: "x")""");
    }
    [InlineData("input is var value ? value : 0, value", "z: input is var value ? value : 0, a: value")]
    [InlineData("assigned = input, assigned", "z: assigned = input, a: assigned")]
    [Theory]
    public void AReadFollowsTheArgumentThatAssignsItsLocal(string arguments, string named) {
        var rewritten = Rewrite(body: $$"""
            internal static class Use {
                private static int Pair(int z, int a) => z + a;
                public static int Run(int input) {
                    int assigned;
                    return Pair({{arguments}});
                }
            }
            """);

        Assert.Contains(actualString: rewritten, expectedSubstring: $"Pair({named})");
    }
}
