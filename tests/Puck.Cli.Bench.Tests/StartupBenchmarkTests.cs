using Puck.Testing;
using Xunit;

namespace Puck.Cli.Bench.Tests;

public sealed class StartupBenchmarkTests {
    [Fact]
    public void AStalledBakeShowsItsOwnersBeforeTheOuterTimeout() {
        var progress = new StartupBake.Progress();
        bool Read(int now, int pending = 1, int samples = 120) =>
            progress.NeedsCensus($"[bakes: waiting [sdf.mesh-bake] residency=world meshes=30 pending={pending} samples-dispatched={samples} seconds={now}]", TimeSpan.FromSeconds(now));
        Assert.False(Read(10));
        Assert.False(Read(35, 2));
        Assert.False(Read(60, 2, 130));
        Assert.False(Read(89, 2, 130));
        Assert.True(Read(90, 2, 130));
        Assert.False(Read(92, 2, 130));
        Assert.True(Read(120, 2, 130));
        Assert.False(progress.NeedsCensus("waiting for the renderer", TimeSpan.FromSeconds(160)));
    }

    [Fact]
    public void ColdBakeBypassesBothPlayerStores() {
        using var scratch = new TemporaryDirectory(prefix: "puck-startup-benchmark-");
        var package = scratch.PathOf("cache");
        File.WriteAllText(scratch.PathOf("player.json"), """{"complete":true}""");
        var player = CliWorldDocuments.MeshDirectories(cacheRoot: package);
        Assert.NotNull(player.Package);
        var root = StartupBenchmarks.ColdCache(Path.GetDirectoryName(package)!);
        var cold = CliWorldDocuments.MeshDirectories(cacheRoot: root);
        Assert.Null(cold.Package);
        Assert.NotEqual(player.Writable, cold.Writable);
        Assert.Equal(Path.Join(root, "meshes"), cold.Writable);
        Assert.False(Path.Exists(root));
    }

    private static CliProcessOutputLine BakeLine(double elapsed, string text, bool stdout = false) =>
        new(ElapsedMilliseconds: elapsed, Line: text, Sequence: (long)elapsed, Stream: stdout ? CliProcessOutputStream.Stdout : CliProcessOutputStream.Stderr);

    [Fact]
    public void BakeGpuTimesSeparateGeometryAndFieldKernelsFromLightingAndIgnoreEarlierCensuses() {
        static StartupSample Sample(string last) {
            var transcript = Transcript(extra: [
                BakeLine(100, "[sdf.mesh-bake] start residency=world residency-id=a groups=2"),
                BakeLine(120, "  sdf.mesh-gi.gpu-trace-nanoseconds 9000000", true),
                BakeLine(140, "[sdf.mesh-bake] done residency=world residency-id=a kernels=[crossings:gpu=3.2ms/rows=4;gradient:gpu=2.0ms/rows=5;contour:gpu=8.0ms/rows=6]"),
                BakeLine(150, "[sdf.mesh-bake] start residency=moon residency-id=b groups=2"),
                BakeLine(240, $"[sdf.mesh-bake] done residency=moon residency-id=b {last}"),
                BakeLine(250, "[bakes: settled at tick 0, world.wait released]"),
                BakeLine(260, "  sdf.mesh-gi.gpu-trace-nanoseconds 5000000000", true),
                BakeLine(261, "  sdf.mesh-gi.gpu-query-trace-nanoseconds 3000000000", true),
                BakeLine(262, "  sdf.mesh-gi.gpu-relight-nanoseconds 23000000", true),
                BakeLine(263, "  sdf.mesh-gi.gpu-structure-nanoseconds 4400000", true),
            ]);
            return StartupBake.Assess(StartupBenchmarks.Assess("world", 1, transcript, true, "unused"), transcript);
        }
        var full = Sample("kernels=[gradient:gpu=4.5ms/rows=10;crossings:gpu=0.8ms/rows=4;contour:gpu=1.0ms/rows=2]");
        var metrics = StartupBenchmarks.BakeMetrics([full]).ToDictionary(pair => pair.Key, pair => pair.Value.Median, StringComparer.Ordinal);
        Assert.Null(full.Error);
        Assert.Equal(4d, metrics["bake.gpu.kernel.crossings"]);
        Assert.Equal(9d, metrics["bake.gpu.kernel.contour"]);
        Assert.Equal(6.5d, metrics["bake.gpu.kernel.gradient"]);
        Assert.Equal(5000d, metrics["bake.gpu.gi.trace"]);
        Assert.Equal(23d, metrics["bake.gpu.gi.relight"]);
        Assert.Equal(4.4d, metrics["bake.gpu.gi.structure"]);
        Assert.DoesNotContain("bake.gpu.gi.query-trace", metrics.Keys);
        foreach (var missing in new[] { "", "kernels=[gradient:gpu=1.0ms/rows=2]", "kernels=[contour:gpu=unavailable/rows=2]" }) {
            var combined = StartupBenchmarks.BakeMetrics([full, Sample(missing)]).Select(pair => pair.Key).ToArray();
            Assert.DoesNotContain("bake.gpu.kernel.gradient", combined);
            Assert.Contains("bake.gpu.gi.trace", combined);
        }
    }

    [Fact]
    public void ColdBakeAccountsForRetiredProducersAndTheirInRunReuse() {
        var transcript = Transcript(extra: [
            BakeLine(100, "[sdf.mesh-bake] start residency=sky residency-id=a groups=2"),
            BakeLine(150, "[sdf.mesh-bake] done residency=sky residency-id=a samples-dispatched=4000000000 field-rows=3500000000 loaded=0"),
            BakeLine(200, "[sdf.mesh-bake] start residency=sky residency-id=b groups=2"),
            BakeLine(300, "[sdf.mesh-bake] done residency=sky residency-id=b samples-dispatched=300 field-rows=217 loaded=2"),
            BakeLine(310, "[bakes: settled at tick 0, world.wait released]"),
            BakeLine(325, "[world.residency: residency=sky residency-id=b groups=2]", true),
            BakeLine(330, "  sdf.mesh-cache.rungs-shared 2", true),
            BakeLine(331, "  sdf.mesh-cache.samples-granted 4000000400", true),
            BakeLine(332, "  sdf.mesh-cache.field-rows 3500000301", true),
            BakeLine(333, "  sdf.mesh-cache.fine-samples 140", true),
        ]);
        var sample = StartupBake.Assess(StartupBenchmarks.Assess("world", 1, transcript, true, "unused"), transcript);
        Assert.Null(sample.Error);
        Assert.Equal(4000000300L, sample.BakeResidencies!.Sum(item => item.SamplesDispatched));
        Assert.Equal(3500000217L, sample.BakeResidencies!.Sum(item => item.FieldRows));
        Assert.Equal(2, sample.BakeResidencies!.Single(item => item.Id == "b").InRunLoads);
        Assert.Equal(2, sample.BakeCacheCounters!["rungs-shared"]);
        var metrics = StartupBenchmarks.BakeMetrics([sample]).ToDictionary(pair => pair.Key, pair => pair.Value.Median, StringComparer.Ordinal);
        Assert.Equal(4000000400d, metrics["bake.total-samples-granted"]);
        Assert.Equal(3500000301d, metrics["bake.total-field-rows"]);
        Assert.Equal(140d, metrics["bake.total-fine-samples"]);
    }

    [Theory]
    [InlineData(150)]
    [InlineData(250)]
    public void ColdBakeIncludesEveryReportedIdentityEvenWithOneDisplayName(int secondStart) {
        var transcript = Transcript(extra: [
            BakeLine(100, "[sdf.mesh-bake] start residency=same residency-id=a groups=1"),
            BakeLine(200, "[sdf.mesh-bake] done residency=same residency-id=a groups=1"),
            BakeLine(secondStart, "[sdf.mesh-bake] start residency=same residency-id=b groups=1"),
            BakeLine(400, "[sdf.mesh-bake] done residency=same residency-id=b groups=1"),
            BakeLine(500, "[bakes: settled at tick 0, world.wait released]"),
            BakeLine(510, "[world.residency: residency=same residency-id=a groups=1", true),
            BakeLine(511, "residency=same residency-id=b groups=1]", true),
        ]);
        var sample = StartupBake.Assess(StartupBenchmarks.Assess("world", 1, transcript, true, "unused"), transcript);
        Assert.Null(sample.Error);
        Assert.Equal(300, sample.BakeMilliseconds);
        Assert.Equal(2, sample.BakeResidencies!.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ColdBakeTakesSettlednessFromTheWaitAndKeepsTheLaterCensus(bool settled) {
        var transcript = Transcript(extra: [
            BakeLine(100, "[sdf.mesh-bake] start residency=same residency-id=a groups=1"),
            BakeLine(200, "[sdf.mesh-bake] done residency=same residency-id=a groups=1"),
            BakeLine(400, "[bakes: settled at tick 0]"),
            BakeLine(500, settled ? "[bakes: settled at tick 0, world.wait released]" : "[bakes: not settled after 1 seconds, so world.wait released: still baking b]"),
            BakeLine(510, "[world.residency: residency=same residency-id=a groups=1", true),
            BakeLine(511, "residency=same residency-id=b groups=1]", true),
        ]);
        var sample = StartupBake.Assess(StartupBenchmarks.Assess("world", 1, transcript, true, "unused"), transcript);
        Assert.Null(sample.BakeResidencies!.Single(residency => residency.Id == "b").DoneMilliseconds);
        if (settled) {
            Assert.Null(sample.Error);
            Assert.Equal(100, sample.BakeMilliseconds);
        } else {
            Assert.Contains("still baking b", sample.Error);
            Assert.Null(sample.BakeMilliseconds);
            Assert.Null(StartupBenchmarks.Summarize([sample], 1, false, true));
        }
    }

    private static CliProcessResult Transcript(int exit = 0, bool timeout = false, params CliProcessOutputLine[] extra) =>
        new(ExitCode: exit, OutputLines: [new(ElapsedMilliseconds: 100, Line: "[world.status: ready]", Sequence: 1, Stream: CliProcessOutputStream.Stdout), new(ElapsedMilliseconds: 120, Line: "[wire.errors: 0 rejected]", Sequence: 2, Stream: CliProcessOutputStream.Stdout), .. extra], Stderr: "", Stdout: "", TimedOut: timeout);

    [InlineData(1, false)]
    [InlineData(0, true)]
    [Theory]
    public void ReadinessDoesNotHideFailure(int exit, bool timeout) {
        var sample = StartupBenchmarks.Assess("world", 1, Transcript(exit, timeout), true, "unused.png");

        Assert.NotNull(@object: sample.Error);
        Assert.Null(@object: StartupBenchmarks.Summarize(expected: 1, headless: true, rows: [sample]));
    }
    [Fact]
    public void PartialCorpusCannotClaimAnAverage() {
        var sample = StartupBenchmarks.Assess("world", 1, Transcript(), true, "unused.png");

        Assert.Null(@object: sample.Error);
        Assert.Null(@object: StartupBenchmarks.Summarize(expected: 2, headless: true, rows: [sample]));
        Assert.Equal(100, StartupBenchmarks.Summarize(expected: 1, headless: true, rows: [sample])!.Median);
    }
    [Fact]
    public void PendingCaptureAndUnrelatedCaptureDoNotProveReadiness() {
        using var scratch = new TemporaryDirectory(prefix: "puck-startup-benchmark-");
        var path = scratch.PathOf(name: "capture.png");

        File.WriteAllText(contents: "existing bytes", path: path);
        var pending = new CliProcessOutputLine(ElapsedMilliseconds: 150, Line: $"[world.screenshot: pending {path} — lands on the next composed frame]", Sequence: 3, Stream: CliProcessOutputStream.Stdout);
        var unrelated = new CliProcessOutputLine(ElapsedMilliseconds: 200, Line: $"[capture] unified overlay -> {path}.other", Sequence: 4, Stream: CliProcessOutputStream.Stderr);

        Assert.NotNull(@object: StartupBenchmarks.Assess("world", 1, Transcript(extra: [pending, unrelated]), false, path).Error);
        var completion = new CliProcessOutputLine(ElapsedMilliseconds: 250, Line: $"[capture] unified overlay -> {path}", Sequence: 5, Stream: CliProcessOutputStream.Stderr);
        var sample = StartupBenchmarks.Assess("world", 1, Transcript(extra: [pending, completion]), false, path);

        Assert.Null(@object: sample.Error);
        Assert.Equal(250, StartupBenchmarks.Summarize(expected: 1, headless: false, rows: [sample])!.Median);
        File.Delete(path: path);
        Assert.NotNull(@object: StartupBenchmarks.Assess("world", 1, Transcript(extra: [completion]), false, path).Error);
    }
    [Fact]
    public void CompletedCaptureWithMissingOverlaysCannotClaimReadiness() {
        using var scratch = new TemporaryDirectory(prefix: "puck-startup-benchmark-");
        var path = scratch.PathOf(name: "capture.png");

        File.WriteAllText(contents: "completed capture", path: path);
        var sample = StartupBenchmarks.Assess("world", 1, Transcript(extra: [
            new(ElapsedMilliseconds: 130, Line: "[unified-overlay] skipped: no usable glyph atlas", Sequence: 3, Stream: CliProcessOutputStream.Stderr),
            new(ElapsedMilliseconds: 200, Line: $"[capture] unified overlay -> {path}", Sequence: 4, Stream: CliProcessOutputStream.Stderr),
        ]), false, path);

        Assert.Equal("overlay unavailable; rendered startup is degraded", sample.Error);
        Assert.Null(@object: StartupBenchmarks.Summarize(expected: 1, headless: false, rows: [sample]));
    }
    [Fact]
    public void BakeWorkCountsEveryResidencyAndNeverSubstitutesWorkerWallForCpu() {
        var a = BakeLine(100, "[sdf.mesh-bake] done samples-dispatched=4000000000 field-rows=3500000000 kinds=[slab:10,fine:123] stages=[crossings:wall=3s/cpu=1s,contour:wall=2s/cpu=1s,other:wall=1s/cpu=2s]");
        var b = BakeLine(200, "[sdf.mesh-bake] done samples-dispatched=300 field-rows=217 kinds=[fine:12,material:2] stages=[crossings:wall=3s/cpu=1s,contour:wall=2s/cpu=0s,other:wall=5s/cpu=3s]");
        var stages = StartupBakeStages.Read(Transcript(extra: [a, b]).OutputLines);
        Assert.NotNull(stages);
        Assert.Equal(4_000_000_300L, stages.DispatchedSamples);
        Assert.Equal(3_500_000_217L, stages.FieldRows);
        Assert.Equal(135L, stages.FineSamples);
        Assert.Equal(3d / 8d, stages.CrossingsContourCpuShare);
        Assert.Equal(2d, stages.StageCpuSeconds!["crossings"]);

        var incomplete = BakeLine(300, "[sdf.mesh-bake] done stages=[contour:wall=2s/cpu=unavailable]");
        var partial = StartupBakeStages.Read(Transcript(extra: [a, incomplete]).OutputLines);
        Assert.NotNull(partial);
        Assert.Null(partial.CrossingsContourCpuShare);
        Assert.Null(partial.DispatchedSamples);
        Assert.Null(partial.FieldRows);
        Assert.Null(partial.FineSamples);
    }

    [Fact]
    public void ThePeakCensusChargesOnlyHostOwnersAndAccountsForOmittedNames() {
        // Synthetic mixed pools give the device and the host different totals and the peak a nonzero residual.
        var census = StartupBakeCensus.Read(lines: [
            BakeLine(1, "[host.memory: owners by name live=80 reserved=40 allocator-stats-committed=100", true),
            BakeLine(2, """  name "staging" pool=host owned=60""", true),
            BakeLine(3, """  name "textures" pool=device owned=400""", true),
            BakeLine(4, "  omitted names=1 owned=15]", true),
            BakeLine(5, "[host.memory: owners by name live=100 reserved=5 allocator-stats-committed=120", true),
            BakeLine(6, """  name "staging" pool=host owned=90""", true),
        ]);

        Assert.NotNull(@object: census);
        Assert.Equal(expected: 120, actual: census.AccountBytes);
        Assert.Equal(expected: 60, actual: census.HostOwnedBytes);
        Assert.Equal(expected: 25, actual: census.ResidualBytes);
        Assert.Contains(collection: census.Peaks, filter: static peak => ((peak.Name == "staging") && (peak.Owned == 90)));
    }
    [Fact]
    public void OnlyAFiniteBakeReadingCanBeUsedForAMeasurement() {
        // Synthetic reports isolate selection from the cost of booting a World.
        using var missing = System.Text.Json.JsonDocument.Parse(json: """{"metrics":{"startup":{"median":2},"cold-bake":{"median":"NaN"}}}""");
        using var measured = System.Text.Json.JsonDocument.Parse(json: """{"metrics":{"startup":{"median":2},"bake.stage.crossings":{"median":3}}}""");

        Assert.Throws<InvalidDataException>(testCode: () => BenchFigures.Bake(report: missing.RootElement));
        var figure = Assert.Single(collection: BenchFigures.Bake(report: measured.RootElement));

        Assert.Equal(expected: "/metrics/bake.stage.crossings/median", actual: figure.Key);
        Assert.Equal(expected: 3.0, actual: figure.Value);
    }
    [Fact]
    public void BakeStagesAndAllocationParseFromDoneAndHostMemoryLines() {
        var transcript = Transcript(extra: [
            BakeLine(100, "[sdf.mesh-bake] start residency=world residency-id=a groups=2"),
            BakeLine(200, "[sdf.mesh-bake] done residency=world residency-id=a groups=2 stages=[bound:wall=1.25s/cpu=1.20s/alloc=1.0MB/runs=2,crossings:wall=42.50s/cpu=40.00s/alloc=5.0MB/runs=2,merge:wall=12.00s/cpu=11.00s/alloc=2.0MB/runs=2] host-refusals=[deferred:3,admission-wait:2.5s] managed=[allocated:4.50GB,gc-pause:1.25s,collections:10/2/1,full-blocking:[index:1,pause:0.500s],latest-load:2.00/8.00GB]"),
            BakeLine(210, "[sdf.mesh-bake] start residency=moon residency-id=b groups=1"),
            BakeLine(350, "[sdf.mesh-bake] done residency=moon residency-id=b groups=1 stages=[bound:wall=0.75s/cpu=0.70s/alloc=0.5MB/runs=1,crossings:wall=7.50s/cpu=7.00s/alloc=1.0MB/runs=1] host-refusals=[deferred:0,admission-wait:0.5s] managed=[allocated:5.25GB,gc-pause:1.50s]"),
            BakeLine(400, "[bakes: settled at tick 0, world.wait released]"),
            BakeLine(410, "[world.residency: residency=world residency-id=a groups=2", true),
            BakeLine(411, "residency=moon residency-id=b groups=1]", true),
            BakeLine(420, "[host.memory: process ws=512 peak-ws=1024 private=400 MiB | managed heap=200 committed=250 fragmented=10 MiB pinned-objects=0 allocated-bytes=5368709120 | account bytes allocator-stats-committed=104857600 allocator-stats-committed-peak=209715200 process-private-resident=419430400 | pool host physical=419430400 private-resident-peak=838860800 private-commit-peak=4294967296 refusals=4 overrun=1 | walk private=0 driver-nonresident=3221225472 mapped=0]", true),
        ]);
        var sample = StartupBake.Assess(StartupBenchmarks.Assess("world", 1, transcript, true, "unused"), transcript) with {
            BakeMemory = StartupBakeMemory.Read(lines: transcript.OutputLines),
            BakeStages = StartupBakeStages.Read(lines: transcript.OutputLines),
        };
        var metrics = StartupBenchmarks.BakeMetrics([sample]).ToDictionary(pair => pair.Key, pair => pair.Value.Median, StringComparer.Ordinal);

        Assert.Equal(2.0, metrics["bake.stage.bound"], precision: 6);
        Assert.Equal(50.0, metrics["bake.stage.crossings"], precision: 6);
        Assert.Equal(12.0, metrics["bake.stage.merge"], precision: 6);
        Assert.Equal(5120.0, metrics["bake.allocated"], precision: 6);
        Assert.Equal(1.5, metrics["bake.gc-pause"], precision: 6);
        Assert.Equal(800.0, metrics["bake.private-resident-peak"], precision: 6);
        Assert.Equal(4096.0, metrics["bake.private-commit-peak"], precision: 6);
        Assert.Equal(3072.0, metrics["bake.driver-nonresident"], precision: 6);
        Assert.Equal(3.0, metrics["bake.admission-wait"], precision: 6);
        Assert.True(StartupBenchmarks.IsBakeMetricName("cold-bake"));
        Assert.True(StartupBenchmarks.IsBakeMetricName("bake.allocated"));
        Assert.True(StartupBenchmarks.IsBakeMetricName("bake.stage.crossings"));
        Assert.False(StartupBenchmarks.IsBakeMetricName("startup"));
    }

    [Fact]
    public void ChildOutputCarriesObservedProcessElapsedTime() {
        var result = CliProcess.RunCaptured("dotnet", ["--version"], "", Timeout.InfiniteTimeSpan,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(actual: result.ExitCode, expected: 0);
        Assert.NotEmpty(collection: result.OutputLines);
        Assert.All(result.OutputLines, line => Assert.True(condition: (line.ElapsedMilliseconds > 0), userMessage: $"line {line.Sequence} carries {line.ElapsedMilliseconds} ms"));
    }

    [Fact]
    public void BakeTimeoutDefaultsToAnHourWhileStartupDefaultsToTwoMinutes() {
        Assert.Equal(120, StartupBenchmarks.ResolveTimeoutSeconds(explicitTimeout: null, bake: false));
        Assert.Equal(3600, StartupBenchmarks.ResolveTimeoutSeconds(explicitTimeout: null, bake: true));
        Assert.Equal(45, StartupBenchmarks.ResolveTimeoutSeconds(explicitTimeout: 45, bake: true));
        Assert.Equal(300, StartupBenchmarks.ResolveTimeoutSeconds(explicitTimeout: 300, bake: false));
    }
}
