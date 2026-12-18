using System.Text;
using Puck.Transpiler.Diagnostics;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>A document whose values expand past the compilation's work budget is refused for what its values would
/// expand to, before any of that expansion is built: a value bound once and placed many times is one value, so refusing
/// it costs what its source costs to read, not what its expansion would cost to write. The work a refusal charges, and
/// where it is reported, stay those of the expansion it refuses.</summary>
[Collection(name: nameof(ExpansionSizeCollection))]
public sealed class ExpansionSizeLawTests {
    // What a refused compile may allocate: its parse, its scopes and diagnostics, and the values it built before it was
    // refused, each of which is a node or two over what its source spells. A document that built the expansion it is
    // refused for allocates gigabytes.
    private const long RefusalBytes = (64L << 20);

    // Each binding holds two of the one before it, so a binding n deep expands to 2^(n+2) - 1 nodes while its source
    // spells two names. The budget's 64 million units run out at the 23rd.
    [Fact]
    public void ADoublingChainIsRefusedBeforeItExpands() {
        var source = new StringBuilder(value: "let a0 = [0, 0]\n");

        for (var index = 1; (index <= 40); index++) {
            source.Append(value: $"let a{index} = [a{(index - 1)}, a{(index - 1)}]\n");
        }
        source.Append(value: "_value: a40\n");

        var (compilation, allocated) = Compile(source: source.ToString());

        AssertRefused(allocated: allocated, compilation: compilation, line: 24);
    }
    // One thousand-element value placed seventy thousand times: seventy million nodes once copied out.
    [Fact]
    public void RepeatedPlacementsAreRefusedBeforeTheyExpand() {
        var (compilation, allocated) = Compile(source: "let a = range(0, 1000)\n_value: map(range(0, 70000), i => a)\n");

        AssertRefused(allocated: allocated, compilation: compilation, line: 2);
    }

    private static void AssertRefused(WorldCompilation compilation, long allocated, int line) {
        var refusal = Assert.Single(collection: compilation.Diagnostics, predicate: d => (d.Severity == DiagnosticSeverity.Error));

        Assert.Equal(expected: PuckDiagnosticCodes.EvaluationLimit, actual: refusal.Code);
        Assert.Equal(expected: line, actual: refusal.Span.Line);
        Assert.True(condition: (allocated < RefusalBytes), userMessage: $"the refused compile allocated {(allocated >> 20)} MiB");
    }
    private static (WorldCompilation Compilation, long Allocated) Compile(string source) {
        // A small compile first settles the process's first-use state: the lowering lane's thread and stack, the parser's
        // tables and the vocabulary.
        _ = new WorldCompileSession().Compile(cancellationToken: TestContext.Current.CancellationToken, source: "let a = [0, 0]\n_value: [a, a]\n");

        var before = GC.GetTotalAllocatedBytes(precise: true);
        var compilation = new WorldCompileSession().Compile(cancellationToken: TestContext.Current.CancellationToken, source: source);

        return (compilation, (GC.GetTotalAllocatedBytes(precise: true) - before));
    }
}
/// <summary>The laws that read the process's allocation, which run alone: another law's allocation would be theirs.</summary>
[CollectionDefinition(name: nameof(ExpansionSizeCollection), DisableParallelization = true)]
public sealed class ExpansionSizeCollection;
