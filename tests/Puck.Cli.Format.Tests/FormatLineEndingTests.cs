using System.Text.Json.Nodes;

using Microsoft.CodeAnalysis.CSharp;

using Puck.Testing;

using Xunit;

namespace Puck.Cli.Format.Tests;

/// <summary>
/// Pins the one line-ending contract the format verb owes .editorconfig: <c>end_of_line = lf</c> for every
/// <c>*.cs</c> file in the tree. Roslyn copies the SOURCE's newline trivia for code it does not touch, so the only
/// newlines a pass gets to choose are the ones it synthesizes — and every one of those must be a bare line feed.
/// A pass that emits <c>\r\n</c> leaves an LF file with mixed terminators the moment it changes anything, which
/// is invisible in a diff and shows up as a whole tree of files git reports modified with nothing to show.
/// </summary>
public sealed class FormatLineEndingTests {
    /// <summary>
    /// An LF fixture that trips <c>member-spacing</c> (a constructor packed against a method), <c>decl-spacing</c>
    /// (a declaration packed against the statement that follows it) and <c>arg-lines</c> (a two-argument call).
    /// </summary>
    private const string LineFeedFixture = "using System;\n\nnamespace Fixture;\n\ninternal sealed class Sample {\n    private readonly int m_count;\n\n    public Sample(int count) {\n        m_count = count;\n    }\n    public int Combine(int left, int right) {\n        var total = Math.Max(val1: left, val2: right);\n        return (total + m_count);\n    }\n}\n";
    /// <summary>
    /// An LF fixture whose method body carries a logical condition and a ternary, for the two opt-in vertical
    /// wrappers that are not in the bare-<c>format</c> selection.
    /// </summary>
    private const string WrapFixture = "namespace Fixture;\n\ninternal sealed class Wrapped {\n    public int Pick(int left, int right) {\n        if ((left > 0) && (right > 0)) {\n            return (left + right);\n        }\n\n        var chosen = ((left > right) ? left : right);\n\n        return chosen;\n    }\n}\n";

    // The disk phase's pipeline: apply each pass in order, re-parsing between them, and take the full text back.
    private static string ApplyAll(string text, IReadOnlyList<FormatPass> passes) {
        foreach (var pass in passes) {
            text = pass.Apply(node: CSharpSyntaxTree.ParseText(text: text).GetRoot()).ToFullString();
        }

        return text;
    }

    /// <summary>
    /// Each pass that synthesizes a line break, on its own, over a fixture it is known to rewrite. Naming them one
    /// by one is what makes a regression point at the rewriter that reintroduced <c>\r\n</c>.
    /// </summary>
    [Theory]
    [InlineData("member-spacing", false)]
    [InlineData("decl-spacing", false)]
    [InlineData("arg-lines", false)]
    [InlineData("logical-lines", true)]
    [InlineData("ternary-lines", true)]
    public void APassThatSynthesizesALineBreakSynthesizesALineFeed(string name, bool useWrapFixture) {
        var source = (useWrapFixture
            ? WrapFixture
            : LineFeedFixture
        );
        var pass = FormatPasses.All.Single(predicate: candidate => (candidate.Name == name));
        var rewritten = ApplyAll(
            passes: [pass],
            text: source
        );

        Assert.NotEqual(
            actual: rewritten,
            expected: source
        );
        Assert.DoesNotContain(
            actualString: rewritten,
            expectedSubstring: "\r"
        );
    }
    /// <summary>
    /// Every syntactic pass in the bare-<c>format</c> selection, run as one pipeline exactly as the disk phase runs
    /// it, must leave an LF file free of carriage returns — and must actually have rewritten something, so the
    /// assertion cannot pass vacuously.
    /// </summary>
    [Fact]
    public void TheDefaultPipelineLeavesAnLfFileFreeOfCarriageReturns() {
        var rewritten = ApplyAll(
            passes: FormatPasses.All.Where(predicate: static pass => (pass.Default && pass.Syntactic)).ToList(),
            text: LineFeedFixture
        );

        Assert.NotEqual(
            actual: rewritten,
            expected: LineFeedFixture
        );
        Assert.DoesNotContain(
            actualString: rewritten,
            expectedSubstring: "\r"
        );
    }
}
/// <summary>
/// Pins 1-step idempotence of <c>member-spacing</c> and default formatting over jammed same-line members across
/// accessibility scopes and member buckets, so <see cref="SourceRewrite"/> never rejects a file as non-convergent.
/// </summary>
public sealed class FormatMemberSpacingTests {
    public static TheoryData<string> JammedSameLineCases() => new(values: [
        // Different member buckets (field -> method) on one line.
        """
        namespace Fixture;

        internal static class FieldToMethod {
            private static readonly int[] Values = [1, 2];    private static int Count() => Values.Length;
        }

        """,
        // Different accessibility scopes (private -> public) on one line.
        """
        namespace Fixture;

        internal static class ScopeShift {
            private static int Helper() => 1;    public static int PublicAfterPrivate() => Helper();
        }

        """,
        // Jammed doc comment across accessibility scopes (`}    /// <summary>...`).
        """
        namespace Fixture;

        internal static class JammedSummaryAcrossScopes {
            private static int Helper() => 1;    /// <summary>Reads the helper.</summary>
            public static int PublicWithSummary() => Helper();
        }

        """,
        // Jammed inheritdoc across accessibility scopes (`}    /// <inheritdoc/>`).
        """
        namespace Fixture;

        internal static class JammedInheritDocAcrossScopes {
            private static int Helper() => 1;    /// <inheritdoc/>
            public static int PublicWithInheritDoc() => Helper();
        }

        """,
        // Same scope and bucket on one line, plain and doc-commented.
        """
        namespace Fixture;

        internal static class SameScopeAndBucket {
            public static int First() => 1;    public static int Second() => First();    /// <summary>Third.</summary>
            public static int Third() => Second();
        }

        """,
    ]);

    private static string ApplyAll(string text, IReadOnlyList<FormatPass> passes) {
        foreach (var pass in passes) {
            text = pass.Apply(node: CSharpSyntaxTree.ParseText(text: text).GetRoot()).ToFullString();
        }

        return text;
    }

    [MemberData(memberName: nameof(JammedSameLineCases))]
    [Theory]
    public void JammedSameLineMembersAreOneStepIdempotentUnderMemberSpacingAndDefaultSyntacticPasses(string source) {
        var memberSpacing = FormatPasses.All.Single(predicate: static pass => (pass.Name == "member-spacing"));
        var defaultSyntactic = FormatPasses.All.Where(predicate: static pass => (pass.Default && pass.Syntactic)).ToList();

        var spacingOnce = ApplyAll(
            passes: [memberSpacing],
            text: source
        );
        var spacingTwice = ApplyAll(
            passes: [memberSpacing],
            text: spacingOnce
        );

        Assert.Equal(
            actual: spacingOnce,
            expected: source
        );
        Assert.Equal(
            actual: spacingTwice,
            expected: spacingOnce
        );

        var defaultOnce = ApplyAll(
            passes: defaultSyntactic,
            text: source
        );
        var defaultTwice = ApplyAll(
            passes: defaultSyntactic,
            text: defaultOnce
        );

        Assert.Equal(
            actual: defaultOnce,
            expected: source
        );
        Assert.Equal(
            actual: defaultTwice,
            expected: defaultOnce
        );
    }
    [Fact]
    public void MultiLineSpacingStillNormalizesWhileJammedSameLineMembersConvergeInOnePass() {
        const string Source = """
            namespace Fixture;

            internal static class Mixed {
                private static readonly int[] Values = [1, 2];    private static int Helper() => Values.Length;    public static int Exposed() {
                    var sum = 1 + 2;
                    return (sum + Helper());
                }
                private static int After() => 0;    /// <summary>Doc on jammed line.</summary>
                public static int PublicDoc() => After();
                private static int MultiLineFirst() => 1;
                public static int MultiLineSecond() => MultiLineFirst();
            }

            """;
        var defaultSyntactic = FormatPasses.All
            .Where(predicate: static pass => (pass.Default && pass.Syntactic))
            .Select(selector: static pass => pass.Name)
            .ToHashSet(comparer: StringComparer.Ordinal);

        using var scratch = new TemporaryDirectory(prefix: "puck-format-member-spacing-");

        CliScratchDirectories.PinSdk(directory: scratch.RootPath);

        var source = Path.Combine(
            path1: scratch.RootPath,
            path2: "Mixed.cs"
        );
        var manifest = Path.Combine(
            path1: scratch.RootPath,
            path2: "files.json"
        );

        File.WriteAllText(
            contents: "root = true\n\n[*.cs]\nend_of_line = lf\ninsert_final_newline = true\n",
            path: Path.Combine(
                path1: scratch.RootPath,
                path2: ".editorconfig"
            )
        );
        File.WriteAllText(
            contents: Source,
            path: source
        );
        File.WriteAllText(
            contents: new JsonArray("Mixed.cs").ToJsonString(),
            path: manifest
        );

        var (checkCode, _, checkReport) = ConsoleCapture.RunSplit(run: () => FormatSelection.Run(
            check: true,
            configuration: "Release",
            manifest: manifest,
            root: scratch.RootPath,
            selected: defaultSyntactic
        ));

        Assert.Equal(
            actual: checkCode,
            expected: 1
        );
        Assert.Contains(
            actualString: checkReport,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "1 file(s) drifted"
        );
        Assert.DoesNotContain(
            actualString: checkReport,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "do not converge"
        );
        Assert.DoesNotContain(
            actualString: checkReport,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "SKIPPED"
        );

        var (writeCode, _, writeReport) = ConsoleCapture.RunSplit(run: () => FormatSelection.Run(
            check: false,
            configuration: "Release",
            manifest: manifest,
            root: scratch.RootPath,
            selected: defaultSyntactic
        ));

        Assert.Equal(
            actual: writeCode,
            expected: 0
        );
        Assert.DoesNotContain(
            actualString: writeReport,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "do not converge"
        );
        Assert.DoesNotContain(
            actualString: writeReport,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "SKIPPED"
        );

        var formatted = File.ReadAllText(path: source);

        Assert.Contains(
            actualString: formatted,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "var sum = (1 + 2);\n\n        return (sum + Helper());"
        );
        Assert.Contains(
            actualString: formatted,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "    private static int MultiLineFirst() => 1;\n\n    public static int MultiLineSecond() => MultiLineFirst();"
        );

        var (cleanCode, _, cleanReport) = ConsoleCapture.RunSplit(run: () => FormatSelection.Run(
            check: true,
            configuration: "Release",
            manifest: manifest,
            root: scratch.RootPath,
            selected: defaultSyntactic
        ));

        Assert.Equal(
            actual: cleanCode,
            expected: 0
        );
        Assert.DoesNotContain(
            actualString: cleanReport,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "do not converge"
        );
        Assert.DoesNotContain(
            actualString: cleanReport,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "SKIPPED"
        );
    }
    [Fact]
    public void FullDefaultFormattingConvergesWithoutSkippingNonConvergenceOnJammedSameLineMembers() {
        using var scratch = FormatNamedArgsClosureTests.PinnedScratch(prefix: "puck-format-member-spacing-full-");
        var root = scratch.RootPath;
        var project = Path.Combine(
            path1: root,
            path2: "Sample.csproj"
        );
        var source = Path.Combine(
            path1: root,
            path2: "Sample.cs"
        );
        var manifest = Path.Combine(
            path1: root,
            path2: "files.json"
        );

        File.WriteAllText(
            contents: "root = true\n\n[*.cs]\nend_of_line = lf\ninsert_final_newline = true\n",
            path: Path.Combine(
                path1: root,
                path2: ".editorconfig"
            )
        );
        File.WriteAllText(
            contents: "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings><Nullable>enable</Nullable></PropertyGroup></Project>",
            path: project
        );
        File.WriteAllText(
            contents: """
                namespace Sample;

                internal static class Probe {
                    private static readonly int[] Seeds = [1];    private static int Pick(int left, int right) => (left + right);    public static int Sum() => Pick(1, 2);
                    private static int Hidden() => Seeds[0];    /// <summary>Doc on jammed line.</summary>
                    public static int Twice(int value) => Pick(value, value);
                }

                """,
            path: source
        );
        File.WriteAllText(
            contents: new JsonArray("Sample.cs").ToJsonString(),
            path: manifest
        );
        FormatNamedArgsClosureTests.Build(
            configuration: "Release",
            project: project
        );

        var selected = FormatPasses.DefaultSelection();

        var (checkCode, _, checkReport) = ConsoleCapture.RunSplit(run: () => FormatSelection.Run(
            check: true,
            configuration: "Release",
            manifest: manifest,
            root: root,
            selected: selected
        ));

        Assert.Equal(
            actual: checkCode,
            expected: 1
        );
        Assert.DoesNotContain(
            actualString: checkReport,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "do not converge"
        );
        Assert.DoesNotContain(
            actualString: checkReport,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "SKIPPED"
        );

        var (writeCode, _, writeReport) = ConsoleCapture.RunSplit(run: () => FormatSelection.Run(
            check: false,
            configuration: "Release",
            manifest: manifest,
            root: root,
            selected: selected
        ));

        Assert.Equal(
            actual: writeCode,
            expected: 0
        );
        Assert.DoesNotContain(
            actualString: writeReport,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "do not converge"
        );
        Assert.DoesNotContain(
            actualString: writeReport,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "SKIPPED"
        );

        var (cleanCode, _, cleanReport) = ConsoleCapture.RunSplit(run: () => FormatSelection.Run(
            check: true,
            configuration: "Release",
            manifest: manifest,
            root: root,
            selected: selected
        ));

        Assert.Equal(
            actual: cleanCode,
            expected: 0
        );
        Assert.DoesNotContain(
            actualString: cleanReport,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "do not converge"
        );
        Assert.DoesNotContain(
            actualString: cleanReport,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "SKIPPED"
        );
    }
}
