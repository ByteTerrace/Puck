using System.Diagnostics;
using Puck.Commands;
using Puck.Testing;
using System.Text;
using Xunit;
using Puck.World.Transpiler;

namespace Puck.World.Tests;

/// <summary>Real compiler inputs drive one ordinary reload request per quiet burst, with no unrelated-file trigger.</summary>
public sealed class WorldWatchLawTests {
    private static long At(int milliseconds) => ((Stopwatch.Frequency * milliseconds) / 1000);
    // A poll whose stamp read, which runs on a pool thread, is adopted at the same timestamp.
    private static void Poll(WorldSourceWatch watch, long now) {
        watch.Poll(now: now);
        watch.WaitForRead();
        watch.Poll(now: now);
    }

    private const string Module = "let initial = 7\nmodule counter() { state { world { slot score = initial } } }";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AManualReloadConsumesItsOwnSaveButKeepsALaterOne(bool polledBeforeRead) {
        using var files = new TemporaryDirectory();
        var root = files.WriteText("root.puck", "state { world { slot score = 1 } }");
        var count = 0;
        var watch = new WorldSourceWatch(() => [root]);
        watch.Start(() => count++);
        File.WriteAllText(root, "state { world { slot score = 2 } }");
        if (polledBeforeRead) { Poll(watch, At(1000)); }
        var first = Read();
        Poll(watch, At(1200));
        // A slow read must not lose the race to the automatic quiet window.
        Poll(watch, At(1400));
        Assert.Equal(0, count);
        watch.AdoptReads(first);
        Poll(watch, At(1500));
        Poll(watch, At(1700));
        Assert.Equal(0, count);

        var second = Read();
        File.WriteAllText(root, "state { world { slot score = 3 } }");
        watch.AdoptReads(second);
        Poll(watch, At(1800));
        Poll(watch, At(1950));
        Assert.Equal(1, count);

        WorldSourceWatch.Reads Read() {
            var reads = watch.RecordReads(root)!;
            using (Puck.Assets.CompileInputs.Record(reads.Log)) {
                Assert.True(WorldCompileSession.Shared.TryCompile(root, out _, out _));
            }
            return reads;
        }
    }

    [Fact]
    public void ReadingOneSourceDoesNotAcknowledgeAnImportForAnotherSource() {
        using var files = new TemporaryDirectory();
        var module = files.WriteText("counter.puck", Module);
        var root = files.WriteText("root.puck", "import \"counter\"\nuse counter as root()");
        var other = files.WriteText("other.puck", "import \"counter\"\nuse counter as other()");
        var count = 0;
        var watch = new WorldSourceWatch(() => [root, other]);
        watch.Start(() => count++);
        File.WriteAllText(module, Module.Replace("7", "8", StringComparison.Ordinal));
        var reads = watch.RecordReads(root)!;
        using (Puck.Assets.CompileInputs.Record(reads.Log)) {
            Assert.True(WorldCompileSession.Shared.TryCompile(root, out _, out _));
        }
        watch.AdoptReads(reads);
        Poll(watch, At(1000));
        Poll(watch, At(1150));
        Assert.Equal(1, count);
    }

    [InlineData(false)]
    [InlineData(true)]
    [Theory]
    public void DocumentImportsRemainWatchedThroughAWarmCompositionCache(bool source) {
        using var files = new TemporaryDirectory();
        var child = files.WriteText(name: "child.world.json", text: "{\"state\":{\"world\":{\"score\":1}}}");
        const string Json = "{\"imports\":[{\"document\":\"child\"}]}";
        var root = files.WriteText(name: (source ? "root.puck" : "root.world.json"), text: (source ? "imports [ { document: \"child\" } ]" : Json));
        var bytes = (source ? (WorldCompileSession.Shared.TryCompile(compiled: out var compiled, failure: out _, path: root) ? compiled!.Document! : throw new InvalidOperationException(message: "fixture source did not compile")) : Encoding.UTF8.GetBytes(s: Json));

        Assert.True(condition: WorldCompileSession.Shared.TryCompose(root, bytes, out _, out var reason), userMessage: reason);
        var count = 0;
        var watch = new WorldSourceWatch(() => [root]);

        watch.Start(submitReload: () => count++);
        Poll(watch, now: At(milliseconds: 1000));
        Assert.Equal(actual: count, expected: 0);
        File.WriteAllText(contents: "{\"state\":{\"world\":{\"score\":2}}}", path: child);
        Poll(watch, now: At(milliseconds: 1100));
        Poll(watch, now: At(milliseconds: 1250));
        Assert.Equal(actual: count, expected: 1);
    }
    [Fact]
    public void ImportedBytesTriggerOnceAndPendingReloadRetainsLaterChanges() {
        using var files = new TemporaryDirectory();
        using var unrelated = new TemporaryDirectory();
        var module = files.WriteText(name: "counter.puck", text: Module);
        var root = files.WriteText(name: "root.puck", text: "import \"counter\"\nuse counter as root()");
        var count = 0;
        var watch = new WorldSourceWatch(() => [root]);

        watch.Start(submitReload: () => count++);
        unrelated.WriteText(name: "other.puck", text: Module);
        Poll(watch, now: At(milliseconds: 1000));
        Assert.Equal(actual: count, expected: 0);
        File.WriteAllText(module, Module.Replace(comparisonType: StringComparison.Ordinal, newValue: "8", oldValue: "7"));
        Poll(watch, now: At(milliseconds: 1050));
        Poll(watch, now: At(milliseconds: 1199));
        Assert.Equal(actual: count, expected: 0);
        Poll(watch, now: At(milliseconds: 1200));
        Assert.Equal(actual: count, expected: 1);
        var rootReads = watch.RecordReads(path: root)!;
        using (Puck.Assets.CompileInputs.Record(log: rootReads.Log)) {
            Assert.True(condition: WorldCompileSession.Shared.TryCompile(compiled: out _, failure: out _, path: root));
        }
        watch.AdoptReads(reads: rootReads);
        File.WriteAllText(module, Module.Replace(comparisonType: StringComparison.Ordinal, newValue: "9", oldValue: "7"));
        Poll(watch, now: At(milliseconds: 2000));
        Poll(watch, now: At(milliseconds: 2300));
        Assert.Equal(actual: count, expected: 1);
        watch.Complete(result: CommandResult.None);
        Poll(watch, now: At(milliseconds: 2400));
        Poll(watch, now: At(milliseconds: 2550));
        Assert.Equal(actual: count, expected: 2);
        watch.Complete(result: CommandResult.Error(output: "source.puck:2: invalid row"));
        Assert.Contains("source.puck:2", watch.LastError!);
        watch.Stop();
        File.WriteAllText(contents: Module, path: module);
        Poll(watch, now: At(milliseconds: 3000));
        Assert.Equal(actual: count, expected: 2);
    }
    // A burst of saves while a reload is in flight holds one reload, queued after the verdict and a fresh quiet window,
    // and every decision is one stderr line; a refusal's diagnostics print once and an unchanged source prints its own line.
    [Fact]
    public void ASaveBurstDuringAReloadFoldsIntoOneReloadAndEveryDecisionIsOneLine() {
        using var files = new TemporaryDirectory();
        var root = files.WriteText(name: "root.puck", text: "state { world { slot value = 1 } }");
        var lines = new List<string>();
        var count = 0;
        var watch = new WorldSourceWatch(() => [root]) { Narrate = lines.Add };

        watch.Start(submitReload: () => count++);
        File.WriteAllText(contents: "state { world { slot value = 2 } }", path: root);
        Poll(watch, now: At(milliseconds: 1000));
        Poll(watch, now: At(milliseconds: 1150));
        Assert.Equal(actual: count, expected: 1);
        Assert.Empty(collection: lines);
        File.WriteAllText(contents: "state { world { slot value = 3 } }", path: root);
        Poll(watch, now: At(milliseconds: 1200));
        File.WriteAllText(contents: "state { world { slot value = 4 } }", path: root);
        Poll(watch, now: At(milliseconds: 1300));
        Poll(watch, now: At(milliseconds: 1600));
        Assert.Equal(actual: count, expected: 1);
        Assert.Single(collection: lines, predicate: static line => line.Contains(value: "reload held"));
        watch.NoteUnsubmitted(label: string.Empty, result: CommandResult.Error(output: "[world.reload: root.puck(1,2) does not compile: PUCK001 bad]"));
        watch.Complete(result: CommandResult.Error(output: "[world.reload: root.puck(1,2) does not compile: PUCK001 bad]"));
        Poll(watch, now: At(milliseconds: 1700));
        Assert.Equal(actual: count, expected: 1);
        Poll(watch, now: At(milliseconds: 1850));
        Assert.Equal(actual: count, expected: 2);
        Assert.Contains(collection: lines, filter: static line => line.Contains(value: "coalesced 2 saves"));
        Assert.Single(collection: lines, predicate: static line => line.Contains(value: "refused: 1 diagnostic(s)"));
        Assert.Single(collection: lines, predicate: static line => line.Contains(value: "does not compile: PUCK001"));
        watch.NoteUnsubmitted(label: string.Empty, result: CommandResult.Error(output: "[world.reload: root.puck(1,2) does not compile: PUCK001 bad]"));
        Assert.Equal(actual: lines.Count(predicate: static line => line.Contains(value: "refused")), expected: 2);
        Assert.Single(collection: lines, predicate: static line => line.Contains(value: "does not compile: PUCK001"));
        watch.NoteUnsubmitted(label: string.Empty, result: CommandResult.None);
        Assert.Contains(collection: lines, filter: static line => line.Contains(value: "unchanged"));
    }
    // A poll stats every input and reads contents only where a stamp moved: an unchanged tree hashes nothing per poll, a
    // same-length edit under a new stamp is read once and reloads, and a touch that leaves the bytes alone is read once and
    // reloads nothing.
    [Fact]
    public void AnUnchangedTreeHashesNoContentPerPoll() {
        using var files = new TemporaryDirectory();
        var module = files.WriteText(name: "counter.puck", text: Module);
        var root = files.WriteText(name: "root.puck", text: "import \"counter\"\nuse counter as root()");
        var old = DateTime.UtcNow.AddHours(value: -1);

        File.SetLastWriteTimeUtc(lastWriteTimeUtc: old, path: module);
        File.SetLastWriteTimeUtc(lastWriteTimeUtc: old, path: root);
        var count = 0;
        var watch = new WorldSourceWatch(() => [root]);

        watch.Start(submitReload: () => count++);
        Directory.SetLastWriteTimeUtc(lastWriteTimeUtc: old, path: files.RootPath);
        Poll(watch, now: At(milliseconds: 1000));
        var stamps = watch.StampReads;
        var contents = watch.ContentReads;

        Assert.True(condition: (stamps > 0));
        for (var poll = 1; (poll <= 10); poll++) {
            Poll(watch, now: At(milliseconds: (1000 + (poll * 60))));
        }
        Assert.Equal(expected: contents, actual: watch.ContentReads);
        Assert.Equal(expected: (stamps * 11), actual: watch.StampReads);
        Assert.Equal(actual: count, expected: 0);

        File.WriteAllText(module, Module.Replace(comparisonType: StringComparison.Ordinal, newValue: "8", oldValue: "7"));
        File.SetLastWriteTimeUtc(lastWriteTimeUtc: old.AddMinutes(value: 1), path: module);
        Poll(watch, now: At(milliseconds: 2000));
        Assert.Equal(expected: (contents + 1), actual: watch.ContentReads);
        Poll(watch, now: At(milliseconds: 2200));
        Assert.Equal(expected: (contents + 1), actual: watch.ContentReads);
        Assert.Equal(actual: count, expected: 1);
        watch.Complete(result: CommandResult.None);

        File.SetLastWriteTimeUtc(lastWriteTimeUtc: old.AddMinutes(value: 2), path: module);
        Poll(watch, now: At(milliseconds: 3000));
        Poll(watch, now: At(milliseconds: 3200));
        Assert.Equal(expected: (contents + 2), actual: watch.ContentReads);
        Assert.Equal(actual: count, expected: 1);
    }
    [Fact]
    public void AFailedReloadWatchesTheNewMissingImportAndALoadFollowsItsNewOrigin() {
        using var files = new TemporaryDirectory();
        var first = files.WriteText(name: "first.puck", text: "state { world { slot value = 1 } }");
        var current = first;
        var count = 0;
        var watch = new WorldSourceWatch(() => [current]);

        watch.Start(submitReload: () => count++);
        File.WriteAllText(contents: "import \"counter\"\nuse counter as root()", path: first);
        Poll(watch, now: At(milliseconds: 1000));
        Poll(watch, now: At(milliseconds: 1150));
        Assert.Equal(actual: count, expected: 1);
        var firstReads = watch.RecordReads(path: first)!;
        using (Puck.Assets.CompileInputs.Record(log: firstReads.Log)) {
            Assert.False(condition: WorldCompileSession.Shared.TryCompile(compiled: out _, failure: out _, path: first));
        }
        watch.AdoptReads(reads: firstReads);
        watch.Complete(result: CommandResult.Error(output: "missing counter.puck"));
        files.WriteText(name: "counter.puck", text: Module);
        Poll(watch, now: At(milliseconds: 1200));
        Poll(watch, now: At(milliseconds: 1350));
        Assert.Equal(actual: count, expected: 2);
        watch.Complete(result: CommandResult.None);
        current = files.WriteText(name: "second.puck", text: "state { world { slot value = 2 } }");
        // The load accepted value=2; the source changed before the watch adopted that origin.
        File.WriteAllText(contents: "state { world { slot value = 20 } }", path: current);
        Poll(watch, now: At(milliseconds: 2000));
        Poll(watch, now: At(milliseconds: 2150));
        Assert.Equal(actual: count, expected: 3);
        watch.Complete(result: CommandResult.None);
        File.WriteAllText(contents: "state { world { slot value = 3 } }", path: first);
        Poll(watch, now: At(milliseconds: 2200));
        Poll(watch, now: At(milliseconds: 2400));
        Assert.Equal(actual: count, expected: 3);
        File.WriteAllText(contents: "state { world { slot value = 4 } }", path: current);
        Poll(watch, now: At(milliseconds: 2500));
        Poll(watch, now: At(milliseconds: 2650));
        Assert.Equal(actual: count, expected: 4);
    }
}
