using System.Text;
using Xunit;

namespace Puck.World.Transpiler.Tests;

/// <summary>What a compile's kept evaluations leave behind on the thread that lowered it once the compile and its session
/// are gone: a thread keeps the recorders its evaluations finished with, so a recording allocates its collections once,
/// and a recorder a large evaluation grew is not kept with that storage for the thread's life. A release's orchestrator
/// that had finished compiling held 116 MB of such storage through an hour's bake (a recorder's reads, 23 MB at the
/// largest, and the set that dedups them).</summary>
[Collection(name: nameof(KeptRecorderMemoryCollection))]
public sealed class KeptRecorderMemoryLawTests {
    // One kept call that reads this many document constants, each a distinct read of its recording.
    private const int Constants = 50_000;

    [Fact]
    public void ARecordingsStorageIsNotKeptPastItsCompile() {
        // A small compile of the same shape first settles the process's first-use state (the lane's thread and stack, the
        // parser's tables) and fills the thread's spares as any compile does.
        Compile(constants: 16);

        var before = Settled();

        Compile(constants: Constants);

        var retained = (Settled() - before);

        // The recording's reads and the set deduping them are about 10 MB at this size; a spare kept with that storage is
        // that much retained.
        Assert.True(condition: (retained < (2L << 20)), userMessage: $"a finished compile left {(retained >> 10)} KiB retained");
    }

    // Compiles, in a session of its own that is dropped at once, `constants` document constants and one kept call
    // reading every one of them.
    private static void Compile(int constants) {
        var source = new StringBuilder(capacity: (constants * 24));

        for (var index = 0; (index < constants); index++) {
            source.Append(value: "let v").Append(value: index).Append(value: " = ").Append(value: index).Append(value: '\n');
        }
        source.Append(value: "function total() = sum([");
        for (var index = 0; (index < constants); index++) {
            source.Append(value: ((index == 0) ? "v" : ", v")).Append(value: index);
        }
        source.Append(value: "])\n_value: total()\n");

        var compilation = new WorldCompileSession().Compile(cancellationToken: TestContext.Current.CancellationToken, source: source.ToString());

        Assert.True(condition: compilation.Success, userMessage: compilation.Diagnostics.FormatReport(filePath: "constants.puck"));
        Assert.Equal(expected: ((long)constants * (constants - 1)) / 2, actual: compilation.RequireJson()["_value"]!.GetValue<long>());
    }
    private static long Settled() {
        GC.Collect(generation: GC.MaxGeneration, mode: GCCollectionMode.Aggressive, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(generation: GC.MaxGeneration, mode: GCCollectionMode.Aggressive, blocking: true, compacting: true);

        return GC.GetTotalMemory(forceFullCollection: false);
    }
}

/// <summary>The laws that read the process's retained heap, which run alone: another law's live objects would be
/// theirs.</summary>
[CollectionDefinition(name: nameof(KeptRecorderMemoryCollection), DisableParallelization = true)]
public sealed class KeptRecorderMemoryCollection;
