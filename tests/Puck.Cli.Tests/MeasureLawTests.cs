using System.Text.Json;
using Xunit;

namespace Puck.Cli.Tests;

public sealed class MeasureLawTests {
    // A sample taken on a quiet machine with nothing to settle. The runner stamps samples as timings, whose quiet test reads
    // the machine's lease directory; these laws judge the drain's pairing by load alone, so they stamp without it.
    private static readonly Puck.Hosting.ForeignLoad Quiet = new(WallSeconds: 10, Processors: 16, OthersCpuSeconds: 0.5, OthersShare: 0.003, OthersCores: 0.05);

    private static MeasurementSample Stamped(MeasurementSample sample, Puck.Hosting.ForeignLoad? load = null) => sample with {
        Provenance = Puck.Hosting.ReadingProvenance.Of(load: (load ?? Quiet), settled: Puck.Hosting.SettledEnds.NotApplicable, timing: false).ToJson(),
    };

    [Fact]
    public async Task APairWithALoadedSideIsExcludedAndALonePairIsNoAnswer() {
        using var temporary = new Puck.Testing.TemporaryDirectory(prefix: "puck-measure-partial-");
        var request = new MeasurementRequest("a", "loaded", temporary.RootPath, DateTimeOffset.UnixEpoch, new("a", "tree-a", null), new("b", "tree-b", null), ["bench", "world"], ["/metric"], "zero", null);
        var path = temporary.PathOf("a/request.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var loaded = Quiet with { OthersCpuSeconds = 40, OthersShare = 0.25, OthersCores = 4 };
        using var deadline = new Puck.Abstractions.OperationDeadline(Timeout.InfiniteTimeSpan, TimeProvider.System);
        var (exit, output, error) = await ConsoleCapture.RunSplitAsync(() => MeasureCommand.DrainAsync([(path, request)], MeasureCommand.MinimumPairs, (item, side, round, directory, token) =>
            Task.FromResult(Stamped(new MeasurementSample(side, round, new Dictionary<string, double> { ["/metric"] = 1 }, "fixture"), ((round == 0) && (side == "after")) ? loaded : null)),
            CancellationToken.None, deadline));
        Assert.Equal(CliExit.Refused, exit);
        Assert.Contains("pair #1: PARTIAL", output);
        Assert.Contains("only 1 of 2 pairs were usable", error);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => MeasureCommand.DrainAsync([], 1, (_, _, _, _, _) => throw new InvalidOperationException(), CancellationToken.None, deadline));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AWindowDeadlineLeavesTheNextRequestPendingAndReleasesQuiet(bool interruptSample) {
        using var temporary = new Puck.Testing.TemporaryDirectory(prefix: "puck-measure-deadline-");
        var clock = new Puck.Testing.VirtualClock();
        var budget = TimeSpan.FromSeconds(1);
        using var deadline = new Puck.Abstractions.OperationDeadline(budget, clock, TestContext.Current.CancellationToken);
        var first = new MeasurementRequest("a", "first", temporary.RootPath, clock.GetUtcNow(), new("a", "tree-a", null), new("b", "tree-b", null), ["bench", "world"], ["/metric"], "zero", null);
        var second = first with { Id = "b", Name = "second" };
        var calls = new List<string>();
        var a = temporary.PathOf("a/request.json");
        var b = temporary.PathOf("b/request.json");
        Directory.CreateDirectory(Path.GetDirectoryName(a)!);
        Directory.CreateDirectory(Path.GetDirectoryName(b)!);
        File.WriteAllText(a, JsonSerializer.Serialize(first));
        var untouched = JsonSerializer.Serialize(second);
        File.WriteAllText(b, untouched);

        IEnumerable<(string, MeasurementRequest)> Pending() {
            yield return (a, first);
            clock.Advance(budget);
            yield return (b, second);
        }
        using (var quiet = await CliLease.AcquireQuietAsync(temporary.PathOf("leases"), "deadline", TimeSpan.Zero, clock, temporary.RootPath, TestContext.Current.CancellationToken)) {
            var exit = await MeasureCommand.DrainAsync(Pending(), MeasureCommand.MinimumPairs, async (item, side, round, directory, token) => {
                calls.Add(item.Id);
                if (interruptSample) {
                    clock.Advance(budget);
                    await Task.Delay(Timeout.Infinite, token);
                }
                return Stamped(new MeasurementSample(side, round, new Dictionary<string, double> { ["/metric"] = 1 }, "fixture"));
            }, TestContext.Current.CancellationToken, deadline);
            Assert.Equal(CliExit.Success, exit);
        }
        Assert.Equal(interruptSample ? new[] { "a" } : new[] { "a", "a", "a", "a" }, calls);
        Assert.Equal(untouched, File.ReadAllText(b));
        Assert.False(Directory.Exists(temporary.PathOf("b/answers")));
        using var request = JsonDocument.Parse(File.ReadAllText(a));
        Assert.Equal(interruptSample, request.RootElement.GetProperty("Report").ValueKind == JsonValueKind.Null);
        Assert.Equal(JsonValueKind.Null, request.RootElement.GetProperty("Failure").ValueKind);
        using var next = await CliLease.AcquireQuietAsync(temporary.PathOf("leases"), "next window", TimeSpan.Zero, clock, temporary.RootPath, TestContext.Current.CancellationToken);
        Assert.True(CliLease.Inspect(temporary.PathOf("leases"), "quiet", clock.GetUtcNow()).HolderAlive);
    }

    [Fact]
    public async Task QuietWithNoExtraWaitRefusesBusyLoadAfterOnlySamplerSetup() {
        var clock = new Puck.Testing.VirtualClock();
        using var output = new StringWriter();
        var sample = new Puck.Cli.Host.HostSample(DateTimeOffset.UnixEpoch, 100, 16, 100, null, 0);
        var settle = TimeSpan.FromSeconds(30);
        var run = Puck.Cli.Host.HostQuiet.SettleAsync(settle, settle, output, clock, TestContext.Current.CancellationToken,
            () => Task.FromResult(sample), new Puck.Cli.Host.HostLoadThresholds(CapacityCpuPercent: 60, PressureDiskGb: 10));
        for (var index = 0; index < 2; index++) {
            await clock.WhenArmedAsync(count: 1, ct: TestContext.Current.CancellationToken, dueTime: TimeSpan.FromSeconds(2));
            clock.Advance(TimeSpan.FromSeconds(2));
        }
        Assert.Contains("cpu mean=100.0%", (await run.WaitAsync(TestContext.Current.CancellationToken)).Refusal);
        Assert.Equal(TimeSpan.FromSeconds(4), clock.Elapsed);
    }

    [Fact]
    public async Task QuietDefaultsAllowTheWholeIdleSettleAfterCpuSamplerSetup() {
        var clock = new Puck.Testing.VirtualClock();
        using var output = new StringWriter();
        var sample = new Puck.Cli.Host.HostSample(DateTimeOffset.UnixEpoch, 0, 16, 100, null, 0);
        var settle = TimeSpan.FromSeconds(30);
        var run = Puck.Cli.Host.HostQuiet.SettleAsync(settle, settle, output, clock, TestContext.Current.CancellationToken,
            () => Task.FromResult(sample), new Puck.Cli.Host.HostLoadThresholds(CapacityCpuPercent: 60, PressureDiskGb: 10));
        for (var index = 0; index < 17; index++) {
            await clock.WhenArmedAsync(count: 1, ct: TestContext.Current.CancellationToken, dueTime: TimeSpan.FromSeconds(2));
            clock.Advance(TimeSpan.FromSeconds(2));
        }
        Assert.Null((await run.WaitAsync(TestContext.Current.CancellationToken)).Refusal);
        Assert.Contains("idle for 30 seconds", output.ToString());
    }

    [Fact]
    public void WindowedPointersUseTheSelectedStopsAndPassesBeforeFreezingBuilds() {
        MeasureCommand.ValidateMetric(["bench", "frames"], "/metrics/boot.frames.p99/median");
        var error = Assert.Throws<InvalidDataException>(() => MeasureCommand.ValidateMetric(["bench", "frames"], "/metrics/boot.frames.p95/median"));
        Assert.Contains("/metrics/boot.frames.p50/median", error.Message);
        Assert.Contains("puck.bench.v1", error.Message);
        Assert.Throws<InvalidDataException>(() => MeasureCommand.ValidateMetric(["bench", "frames"], "/metrics/boot.frames.p99/samples/1"));
        MeasureCommand.ValidateMetric(["bench", "frames", "--samples", "1"], "/metrics/boot.frames.p99/samples/0");
        MeasureCommand.ValidateMetric(["bench", "frames", "--gpu-pass", "world/glass"], "/metrics/boot.gpu.world~1glass/median");
        Assert.Throws<InvalidDataException>(() => MeasureCommand.ValidateMetric(["bench", "frames"], "/metrics/boot.gpu.world~1glass/median"));
        using var temporary = new Puck.Testing.TemporaryDirectory(prefix: "puck-frames-plan-");
        var plan = temporary.PathOf("plan.json");
        File.WriteAllText(plan, """{"tour":{"stops":[{"name":"pool","lines":[]},{"name":"lake","lines":[]}]}}""");
        MeasureCommand.ValidateMetric(["bench", "frames", "--plan", plan, "--stop", "pool"], "/metrics/pool.frames.p50/median");
        Assert.Throws<InvalidDataException>(() => MeasureCommand.ValidateMetric(["bench", "frames", "--plan", plan, "--stop", "pool"], "/metrics/lake.frames.p50/median"));
    }

    [Fact]
    public void ReplicationInsideAPairIsRefusedAndAnAbsentCountIsFrozenAsOne() {
        var error = Assert.Throws<ArgumentException>(() => MeasureCommand.ValidateMetric(["bench", "frames", "--samples", "3"], "/metrics/boot.frames.p99/median"));
        Assert.Contains("--samples 3", error.Message);
        Assert.Throws<ArgumentException>(() => MeasureCommand.PinInnerSamples(["bench", "world", "--repeats=5"]));
        Assert.Throws<ArgumentException>(() => MeasureCommand.PinInnerSamples(["bench", "startup", "worlds/debug", "--samples", "0"]));
        Assert.Equal(["bench", "startup", "worlds/debug", "--samples", "1"], MeasureCommand.PinInnerSamples(["bench", "startup", "worlds/debug"]));
        Assert.Equal(["bench", "frames", "--samples", "1", "--stop", "a"], MeasureCommand.PinInnerSamples(["bench", "frames", "--samples", "1", "--stop", "a"]));
        Assert.Equal(["sweep", "--plan", "p.json"], MeasureCommand.PinInnerSamples(["sweep", "--plan", "p.json"]));
    }

    [Fact]
    public async Task EachPairReportsItsWallTimeAndTheEstimateReadsThemBack() {
        using var temporary = new Puck.Testing.TemporaryDirectory(prefix: "puck-measure-wall-");
        var clock = new Puck.Testing.VirtualClock();
        var request = new MeasurementRequest("a", "timed", temporary.RootPath, clock.GetUtcNow(), new("a", "tree-a", null), new("b", "tree-b", null), ["bench", "world", "--repeats", "1"], ["/metric"], "zero", null);
        var path = temporary.PathOf("a/request.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var deadline = new Puck.Abstractions.OperationDeadline(Timeout.InfiniteTimeSpan, clock, TestContext.Current.CancellationToken);
        var (exit, output, _) = await ConsoleCapture.RunSplitAsync(() => MeasureCommand.DrainAsync([(path, request)], 2, (item, side, round, directory, token) => {
            clock.Advance(TimeSpan.FromSeconds(side == "before" ? 10 : 20));
            return Task.FromResult(Stamped(new MeasurementSample(side, round, new Dictionary<string, double> { ["/metric"] = 1 }, "fixture")));
        }, CancellationToken.None, deadline, clock));
        Assert.Equal(CliExit.Success, exit);
        Assert.Contains("pair #1/2: wall 30.0 s (before 10.0 s, after 20.0 s); 1 pair(s) left", output);
        Assert.Contains("pair #2/2: wall 30.0 s", output);
        using var report = JsonDocument.Parse(File.ReadAllText(Directory.GetFiles(temporary.PathOf("a/answers"), "report.json", SearchOption.AllDirectories).Single()));
        Assert.Equal([30.0, 30.0], report.RootElement.GetProperty("PairWallSeconds").EnumerateArray().Select(value => value.GetDouble()));
        var history = MeasureEstimate.History(temporary.RootPath);
        Assert.Equal(15, history["bench world --repeats 1"]);
        var lines = MeasureEstimate.Lines([request], 5, 600, 30, 600, history);
        Assert.Contains("150 s", lines[0]);
        Assert.Contains("done about 180 s (3.0 min) into the window", lines[0]);
        Assert.Contains("no earlier sample", MeasureEstimate.Lines([request with { Command = ["bench", "world"] }], 5, 600, 30, 600, history)[0]);
    }

    [Fact]
    public void GpuMetricsRequireAFullCompletedWindowForEverySelectedPass() {
        const string Pending = "[world.gpu-timing: on window=32 settled\nworld/glass: per-submission=0.500 ms per-presented-frame=0.125 ms samples=8 frames=31 submission=42 lastSubmission=40 present max-submission=0.600 ms maxFrame=40]";
        Assert.Null(Puck.Cli.Bench.FrameBenchmarks.ReadGpu(Pending, ["world/glass"]));
        Assert.Null(Puck.Cli.Bench.FrameBenchmarks.ReadGpu(Pending.Replace("frames=31", "frames=32", StringComparison.Ordinal), ["world/missing"]));
        var measured = Puck.Cli.Bench.FrameBenchmarks.ReadGpu(Pending.Replace("frames=31", "frames=32", StringComparison.Ordinal), ["world/glass"]);
        Assert.Equal(0.125, measured!["world/glass"]);
        Assert.Null(Puck.Cli.Bench.FrameBenchmarks.ReadGpu("[world.gpu-timing: on window=32 settled\nworld: refused timestamps unavailable]", ["world/glass"]));

        const string TwoPasses = "[world.gpu-timing: on window=32 settled\nworld/views: per-submission=5.000 ms per-presented-frame=5.000 ms samples=32 frames=32 submission=42 lastSubmission=42 present max-submission=6.000 ms maxFrame=40\nworld/surface: per-submission=1.500 ms per-presented-frame=1.500 ms samples=32 frames=32 submission=42 lastSubmission=42 present max-submission=2.000 ms maxFrame=40]";
        var all = Puck.Cli.Bench.FrameBenchmarks.ReadAllGpu(TwoPasses);
        Assert.NotNull(all);
        Assert.Equal(2, all!.Count);
        Assert.Equal(5.0, all["world/views"]);
        Assert.Equal(1.5, all["world/surface"]);
        Assert.Null(Puck.Cli.Bench.FrameBenchmarks.ReadAllGpu(TwoPasses.Replace("frames=32 submission=42 lastSubmission=42 present max-submission=2.000", "frames=31 submission=42 lastSubmission=42 present max-submission=2.000", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task JointVerdictJudgesVectorOfFiguresNamesCarriersAndRefusesTooFewUnitsWithoutGuessing() {
        using var temporary = new Puck.Testing.TemporaryDirectory(prefix: "puck-measure-joint-");
        var request = new MeasurementRequest("j", "gpu passes", temporary.RootPath, DateTimeOffset.UnixEpoch, new("a", "tree-a", null), new("b", "tree-b", null),
            ["bench", "frames", "--all-gpu-passes", "--samples", "1"], [], "views faster without surface regression", null, Figures: MeasureFigures.GpuPasses);
        var path = temporary.PathOf("j/request.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var deadline = new Puck.Abstractions.OperationDeadline(Timeout.InfiniteTimeSpan, TimeProvider.System);

        // 1. Two usable pairs: reports medians/intervals, refuses to guess a joint verdict.
        var (exitTwo, outputTwo, _) = await ConsoleCapture.RunSplitAsync(() => MeasureCommand.DrainAsync([(path, request)], 2, (item, side, round, directory, token) =>
            Task.FromResult(Stamped(new MeasurementSample(side, round, new Dictionary<string, double> {
                ["/metrics/boot.gpu.world~1views/median"] = (side == "before" ? 8.0 + (0.1 * round) : 6.0 + (0.1 * round)),
                ["/metrics/boot.gpu.world~1surface/median"] = (side == "before" ? 2.0 : 2.01),
            }, "fixture"))), CancellationToken.None, deadline));
        Assert.Equal(CliExit.Success, exitTwo);
        Assert.Contains("NO VERDICT (insufficient-units)", outputTwo);

        // 2. Four usable pairs with clear drop in views and noise in surface and resolve: CHANGED, carried by views.
        var requestFour = request with { Id = "j4", Report = null };
        var pathFour = temporary.PathOf("j4/request.json");
        Directory.CreateDirectory(Path.GetDirectoryName(pathFour)!);
        double[] viewsNoise = [-0.08, 0.05, -0.04, 0.07];
        double[] surfaceNoise = [0.04, -0.06, 0.05, -0.03];
        double[] resolveNoise = [-0.02, 0.03, -0.03, 0.02];
        var (exitFour, outputFour, _) = await ConsoleCapture.RunSplitAsync(() => MeasureCommand.DrainAsync([(pathFour, requestFour)], 4, (item, side, round, directory, token) => {
            var readings = new Dictionary<string, double> {
                ["/metrics/boot.gpu.world~1views/median"] = ((side == "before") ? 8.0 : (6.0 + viewsNoise[round])),
                ["/metrics/boot.gpu.world~1surface/median"] = ((side == "before") ? 2.0 : (2.0 + surfaceNoise[round])),
                ["/metrics/boot.gpu.world~1resolve/median"] = ((side == "before") ? 1.5 : (1.5 + resolveNoise[round])),
            };
            if (side == "after") { readings["/metrics/boot.gpu.world~1newpass/median"] = 0.25; }
            return Task.FromResult(Stamped(new MeasurementSample(side, round, readings, "fixture")));
        }, CancellationToken.None, deadline));
        Assert.Equal(CliExit.Success, exitFour);
        Assert.Contains("joint: CHANGED", outputFour);
        Assert.Contains("carried by: /metrics/boot.gpu.world~1views/median", outputFour);
        Assert.Contains("unmatched after-only figures", outputFour);

        var reportJson = Directory.GetFiles(temporary.PathOf("j4/answers"), "report.json", SearchOption.AllDirectories).Single();
        using var reportDoc = JsonDocument.Parse(File.ReadAllText(reportJson));
        var joint = reportDoc.RootElement.GetProperty("Joint");
        Assert.Equal("decided", joint.GetProperty("Status").GetString());
        Assert.True(joint.GetProperty("Changed").GetBoolean());
        Assert.Contains("/metrics/boot.gpu.world~1views/median", joint.GetProperty("Carriers").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public async Task ChapterUnitAndBakeFigureValidationWorkEndToEnd() {
        // Bake metric validation and preset normalization.
        MeasureCommand.ValidateMetric(["bench", "startup", "--bake"], "/metrics/cold-bake/median");
        MeasureCommand.ValidateMetric(["bench", "startup", "--bake"], "/metrics/bake.stage.crossings/median");
        MeasureCommand.ValidateMetric(["bench", "startup", "--bake"], "/metrics/bake.allocated/median");
        MeasureCommand.ValidateMetric(["bench", "startup", "--bake"], "/metrics/bake.private-resident-peak/median");
        Assert.Throws<InvalidDataException>(() => MeasureCommand.ValidateMetric(["bench", "startup"], "/metrics/bake.allocated/median"));
        Assert.Equal(["bench", "frames", "--all-gpu-passes"], MeasureFigures.NormalizeCommand(["bench", "frames"], MeasureFigures.GpuPasses));
        Assert.Throws<ArgumentException>(() => MeasureFigures.Validate(["bench", "startup"], MeasureFigures.Bake));
        Assert.Throws<ArgumentException>(() => MeasureFigures.Validate(["bench", "frames", "--headless", "--window"], MeasureFigures.GpuPasses));

        // Benchmark chapter extraction preserves route order and supports --unit chapter.
        using var benchJson = JsonDocument.Parse("""
        {
          "schema": "puck.bench.v1",
          "benchmark": {
            "runs": [{
              "leg": "gallery-quick",
              "backend": "directx",
              "loops": [{
                "kind": "cold",
                "chapters": [{ "name": "Spawn" }, { "name": "Arcade" }]
              }]
            }]
          },
          "metrics": {
            "gallery-quick.directx.cold.arcade.gpu.world:views.mean": { "median": 12.0 },
            "gallery-quick.directx.cold.arcade.gpu.world:surface.mean": { "median": 2.5 },
            "gallery-quick.directx.cold.spawn.gpu.world:views.mean": { "median": 6.0 },
            "gallery-quick.directx.cold.spawn.gpu.world:surface.mean": { "median": 1.8 }
          }
        }
        """);
        var flat = MeasureFigures.Read(["benchmark"], MeasureFigures.GpuPasses, benchJson.RootElement, out var chapters);
        Assert.Equal(4, flat.Count);
        Assert.NotNull(chapters);
        Assert.Equal(["gallery-quick.directx.cold.spawn", "gallery-quick.directx.cold.arcade"], chapters!.Select(c => c.Name));

        // --unit chapter over 2 pairs x 2 chapters = 4 chapter units decides cleanly.
        using var temporary = new Puck.Testing.TemporaryDirectory(prefix: "puck-measure-chapter-");
        var request = new MeasurementRequest("c", "chapters", temporary.RootPath, DateTimeOffset.UnixEpoch, new("a", "tree-a", null), new("b", "tree-b", null),
            ["benchmark", "--route", "gallery-quick"], [], "views faster", null, Figures: MeasureFigures.GpuPasses);
        var path = temporary.PathOf("c/request.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var deadline = new Puck.Abstractions.OperationDeadline(Timeout.InfiniteTimeSpan, TimeProvider.System);
        var analysis = new MeasurementAnalysisOptions(Puck.Maths.JointComparisonOptions.Default, MeasurementUnit.Chapter);
        var (exit, output, _) = await ConsoleCapture.RunSplitAsync(() => MeasureCommand.DrainAsync([(path, request)], 2, (item, side, round, directory, token) => {
            var shift = (side == "after" ? -2.0 : 0.0);
            var jitter = (round == 0 ? 0.05 : -0.05);
            MeasurementChapter[] sampleChapters = [
                new("spawn", new Dictionary<string, double> { ["gpu.world:views.mean"] = 6.0 + shift + jitter, ["gpu.world:surface.mean"] = 1.8 + (side == "after" ? jitter : 0.0) }),
                new("arcade", new Dictionary<string, double> { ["gpu.world:views.mean"] = 12.0 + shift - jitter, ["gpu.world:surface.mean"] = 2.5 + (side == "after" ? -jitter : 0.0) }),
            ];
            return Task.FromResult(Stamped(new MeasurementSample(side, round, new Dictionary<string, double>(), "fixture", Chapters: sampleChapters)));
        }, CancellationToken.None, deadline, analysis: analysis));
        Assert.Equal(CliExit.Success, exit);
        Assert.Contains("joint: CHANGED", output);
        Assert.Contains("unit=chapter", output);
        Assert.Contains("gpu.world:views.mean", output);
    }

    [Fact]
    public void DifferencesStayPairedRatherThanSubtractingIndependentMedians() {
        var summary = MeasureCommand.Summarize("work", [1, 100, 101], [2, 2, 102]);
        Assert.Equal(100, summary.Before.Median);
        Assert.Equal(2, summary.After.Median);
        Assert.Equal(1, summary.Difference.Median);
        Assert.Equal(49.5, summary.Difference.Iqr);
        var control = MeasureCommand.Summarize("control", [1, 2, 4, 9], [1, 2, 4, 9]);
        Assert.Equal(0, control.Difference.Median);
        Assert.Equal(0, control.Difference.Iqr);
        Assert.Equal(3, control.Before.Median);
        Assert.Equal(3.5, control.Before.Iqr);
    }

    [Fact]
    public void ABenchReportsMetricIsReadThroughOnePointer() {
        var report = Puck.Cli.Bench.BenchReport.Start(build: new Puck.Cli.Bench.BenchBuild(Path: "Puck.World.dll", Identity: "00", Version: "1.0.0+abc"), repeats: 5, settings: new Dictionary<string, string>(), verb: "bench world") with {
            Complete = true,
            Metrics = new Dictionary<string, Puck.Cli.Bench.BenchMetric> { ["idle-tick"] = Puck.Cli.Bench.BenchMetric.Of(samples: [5, 1, 4, 2, 3], unit: "ms") },
        };
        using var json = JsonDocument.Parse(report.ToJson());

        Assert.Equal(3, MeasureCommand.ReadMetric(json.RootElement, "/metrics/idle-tick/median"));
        Assert.Equal(1.4, MeasureCommand.ReadMetric(json.RootElement, "/metrics/idle-tick/p10"), precision: 9);
        Assert.Equal(4.6, MeasureCommand.ReadMetric(json.RootElement, "/metrics/idle-tick/p90"), precision: 9);
        Assert.Equal("1.0.0+abc", json.RootElement.GetProperty("build").GetProperty("version").GetString());
    }

    [Fact]
    public void MetricsReadExistingStartupAndSweepReportsIncludingEscapedKeys() {
        using var json = JsonDocument.Parse("""{"Summary":{"MedianMilliseconds":2.5},"signals":[{"metrics":{"a/b~c":"3.25"}}]}""");
        Assert.Equal(2.5, MeasureCommand.ReadMetric(json.RootElement, "/Summary/MedianMilliseconds"));
        Assert.Equal(3.25, MeasureCommand.ReadMetric(json.RootElement, "/signals/0/metrics/a~1b~0c"));
        Assert.Throws<InvalidDataException>(() => MeasureCommand.ReadMetric(json.RootElement, "/absent"));
        Assert.Throws<ArgumentException>(() => MeasureCommand.Summarize("bad", [1], [1, 2]));
        Assert.Throws<ArgumentException>(() => MeasureCommand.Summarize("bad", [double.NaN], [1]));
    }

    [Theory]
    [InlineData("/Summary/MedianMilliseconds")]
    [InlineData("/metrics/idle-tick/median/0")]
    [InlineData("/metrics/idle-tick/unit")]
    [InlineData("/metrics/idle-tick/samples/900")]
    public void AStaleOrNonnumericPointerNamesTheReportAndAvailableMetrics(string pointer) {
        using var json = JsonDocument.Parse("""{"schema":"puck.bench.v1","metrics":{"idle-tick":{"median":2.5,"unit":"ms","samples":[2.5]}}}""");
        var error = Assert.Throws<InvalidDataException>(() => MeasureCommand.ReadMetric(json.RootElement, pointer));
        Assert.Contains(pointer, error.Message);
        Assert.Contains("puck.bench.v1", error.Message);
        Assert.Contains("/metrics/idle-tick/median", error.Message);
    }

    [Fact]
    public void FilingRefusesTheRetiredStartupShapeBeforeFreezingBuilds() {
        var error = Assert.Throws<InvalidDataException>(() => MeasureCommand.ValidateMetric(["bench", "startup"], "/Summary/MedianMilliseconds"));
        Assert.Contains("puck.bench.v1", error.Message);
        Assert.Contains("/metrics/startup/median", error.Message);
        MeasureCommand.ValidateMetric(["bench", "world"], "/metrics/idle-tick/median");
        MeasureCommand.ValidateMetric(["sweep"], "/signals/0/metrics/a~1b~0c");
        var failure = Assert.Throws<ArgumentException>(() => MeasureCommand.ValidateMetric(
            ["benchmark", "--setting", "world.shadows on"], "/metrics/boot.frames.avg/median"));
        Assert.Contains("off|low|medium|high", failure.Message);
    }

    [Fact]
    public async Task AStaleQuestionFailsByNameAndTheNextQuestionIsStillAnswered() {
        using var temporary = new Puck.Testing.TemporaryDirectory(prefix: "puck-measure-law-");
        var first = new MeasurementRequest("a", "stale control", temporary.RootPath, DateTimeOffset.UnixEpoch, new("a", "tree-a", null), new("b", "tree-b", null), ["bench", "world"], ["/Summary/MedianMilliseconds"], "zero", null);
        var second = first with { Id = "b", Name = "current control", Metrics = ["/metrics/idle-tick/median"] };
        var a = temporary.PathOf("a/request.json");
        var b = temporary.PathOf("b/request.json");
        Directory.CreateDirectory(Path.GetDirectoryName(a)!);
        Directory.CreateDirectory(Path.GetDirectoryName(b)!);
        using var deadline = new Puck.Abstractions.OperationDeadline(Timeout.InfiniteTimeSpan, TimeProvider.System);
        var (exit, output, error) = await ConsoleCapture.RunSplitAsync(() => MeasureCommand.DrainAsync([(a, first), (b, second)], 4,
            (item, side, round, directory, token) => {
                if (item.Id == "b" && round == 0 && side == "after") { throw new JsonException("a malformed child report"); }
                using var json = JsonDocument.Parse("""{"schema":"puck.bench.v1","metrics":{"idle-tick":{"median":2}}}""");
                return Task.FromResult(Stamped(new MeasurementSample(side, round, item.Metrics.ToDictionary(p => p, p => MeasureCommand.ReadMetric(json.RootElement, p)), "fixture")));
            }, CancellationToken.None, deadline));
        Assert.Equal(CliExit.Refused, exit);
        Assert.Contains("stale control", error);
        Assert.Contains("/Summary/MedianMilliseconds", error);
        Assert.Contains("/metrics/idle-tick/median", error);
        Assert.Contains("answered b", output);
        using var failed = JsonDocument.Parse(File.ReadAllText(a));
        Assert.Equal(JsonValueKind.Null, failed.RootElement.GetProperty("Report").ValueKind);
        Assert.Contains("stale control", failed.RootElement.GetProperty("Failure").GetString());
        using var answered = JsonDocument.Parse(File.ReadAllText(b));
        using var report = JsonDocument.Parse(File.ReadAllText(answered.RootElement.GetProperty("Report").GetString()!));
        Assert.Equal(3, report.RootElement.GetProperty("UsablePairs").GetInt32());
        Assert.Equal(1, report.RootElement.GetProperty("PartialPairs").GetInt32());
        Assert.Equal("a malformed child report", report.RootElement.GetProperty("Samples")[1].GetProperty("Failure").GetString());
    }

    [Fact]
    public void AColdIdleSamplerNeverClaimsThatTheMachineIsLoaded() {
        var thresholds = new Puck.Cli.Host.HostLoadThresholds(CapacityCpuPercent: 60, PressureDiskGb: 10);
        var sample = new Puck.Cli.Host.HostSample(DateTimeOffset.UnixEpoch, 4, 20, 100, null, 0);
        var monitor = new Puck.Cli.Host.HostLoadMonitor(thresholds, 3);
        monitor.Observe(sample);
        var why = Puck.Cli.Host.HostQuiet.Busy(sample, monitor);
        Assert.DoesNotContain("loaded", why);
        Assert.Contains("CPU", why);
        Assert.Contains("1 of 3", why);
        monitor.Observe(sample);
        monitor.Observe(sample);
        Assert.Null(Puck.Cli.Host.HostQuiet.Busy(sample, monitor));
        monitor.Observe(sample with { CpuPercent = 100 });
        monitor.Observe(sample with { CpuPercent = 100 });
        why = Puck.Cli.Host.HostQuiet.Busy(sample, monitor);
        Assert.Contains("cpu mean=68.0%", why);
        Assert.DoesNotContain("freeRAM", why);
    }

    [Fact]
    public async Task AnArtifactSideDeclaresAndFreezesItsWorldsAndPlanInputs() {
        using var tree = new GitScratchCheckout();
        tree.Write("Puck.slnx", "<Solution />");
        tree.Write("worlds/debug/debug.puck", "frozen world");
        tree.Write("plans/measure.json", "frozen plan");
        tree.Write("build/Puck.World.dll", "fixture build");
        tree.Commit("inputs");
        var run = await CliProcess.RunAsync("dotnet", [typeof(MeasureCommand).Assembly.Location, "measure", "request", "--name", "frozen inputs",
            "--before-world-artifact", Path.Combine(tree.Root, "build/Puck.World.dll"), "--before-input-tree", tree.Root,
            "--after-world-artifact", Path.Combine(tree.Root, "build/Puck.World.dll"), "--after-input-tree", tree.Root,
            "--metric", "/metrics/idle-tick/median", "--decides", "zero", "--", "bench", "world", "worlds/debug"],
            workingDirectory: tree.Root, timeout: TimeSpan.FromSeconds(30), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(run.ExitCode == 0, run.Stdout + run.Stderr);
        tree.Write("worlds/debug/debug.puck", "changed world");
        tree.Write("plans/measure.json", "changed plan");
        var request = Directory.GetFiles(Path.Combine(tree.Root, ".claude/scratch/measure"), "request.json", SearchOption.AllDirectories).Single();
        using var json = JsonDocument.Parse(File.ReadAllText(request));
        foreach (var side in new[] { "Before", "After" }) {
            var input = json.RootElement.GetProperty(side).GetProperty("Tree").GetString()!;
            Assert.Equal("frozen world", File.ReadAllText(Path.Combine(input, "worlds/debug/debug.puck")));
            Assert.Equal("frozen plan", File.ReadAllText(Path.Combine(input, "plans/measure.json")));
        }
    }

    [Fact]
    public void ACommitFreezesItsWholeTreeAndAbsoluteInputsBecomeRelativeToThatTree() {
        using var tree = new GitScratchCheckout();
        tree.Write("Puck.slnx", "<Solution />");
        tree.Write("worlds/debug/debug.puck", "old world");
        tree.Write("plans/measure.json", "old plan");
        tree.Write("src/Puck.World/input.cs", "old code");
        var revision = tree.Commit("before");
        tree.Write("worlds/debug/debug.puck", "today's world");
        tree.Write("plans/measure.json", "today's plan");
        using var target = new Puck.Testing.TemporaryDirectory(prefix: "puck-measure-tree-");
        var frozen = MeasureCommand.FreezeTree(tree.Root, target.PathOf("tree"), revision, null);
        Assert.Equal("old world", File.ReadAllText(Path.Combine(frozen, "worlds/debug/debug.puck")));
        Assert.Equal("old plan", File.ReadAllText(Path.Combine(frozen, "plans/measure.json")));
        Assert.Equal("old code", File.ReadAllText(Path.Combine(frozen, "src/Puck.World/input.cs")));
        var command = MeasureCommand.FreezeCommand(tree.Root, ["sweep", "--plan=" + Path.Combine(tree.Root, "plans/measure.json"), "--world", Path.Combine(tree.Root, "worlds/debug")]);
        Assert.Equal(new[] { "sweep", "--plan=plans/measure.json", "--world", "worlds/debug" }, command);
        Assert.Throws<ArgumentException>(() => MeasureCommand.FreezeCommand(tree.Root, ["bench", "world", "../outside.puck"]));
        Assert.Throws<ArgumentException>(() => MeasureCommand.FreezeCommand(tree.Root, ["sweep", "--plan", target.PathOf("external.json")]));
    }

    [Fact]
    public async Task FrozenTreeResolvesEnclosingCheckoutLeaseRootWithoutClaimingItsCommit() {
        using var tree = new GitScratchCheckout();
        tree.Write("Puck.slnx", "<Solution />");
        tree.Commit("root");

        var frozen = Path.Combine(tree.Root, ".claude/scratch/measure/req/before/tree");
        Directory.CreateDirectory(frozen);
        File.WriteAllText(Path.Combine(frozen, "Puck.slnx"), "<Solution />");

        var expectedLeases = await CliLease.RootAsync(tree.Root, TestContext.Current.CancellationToken);
        Assert.Equal(Puck.Abstractions.PuckPaths.Normalize(expectedLeases), Puck.Abstractions.PuckPaths.Normalize(Puck.Hosting.LeaseFiles.RootOf(frozen)!));
        Assert.Null(Puck.Hosting.CheckoutPosition.Read(frozen));

        // A standalone scratch repository inside the checkout keeps its own isolated lease root.
        using var isolated = new GitScratchCheckout();
        isolated.Write("Puck.slnx", "<Solution />");
        isolated.Commit("isolated");
        var isolatedLeases = Path.Combine(isolated.Root, ".claude/leases");
        Assert.Equal(Puck.Abstractions.PuckPaths.Normalize(isolatedLeases), Puck.Abstractions.PuckPaths.Normalize(Puck.Hosting.LeaseFiles.RootOf(isolated.Root)!));

        // An extracted archive outside any repository resolves no lease directory.
        using var external = new Puck.Testing.TemporaryDirectory(prefix: "puck-archive-");
        File.WriteAllText(external.PathOf("Puck.slnx"), "<Solution />");
        Assert.Null(Puck.Hosting.LeaseFiles.RootOf(external.RootPath));
    }

    [Fact]
    public async Task DesignedExperimentEstimatesMainEffectsInteractionsAliasChainsAndExcludesPartialBlocks() {
        using var temporary = new Puck.Testing.TemporaryDirectory(prefix: "puck-measure-exp-");

        // 1. Factor parsing: console setting shorthand, explicit CLI options, empty baseline, and refusals.
        var parsed = MeasureExperiment.ParseFactors(
            ["views-rate=world.views-rate 0 0|world.views-rate 0.1 1", "shadows=--setting \"world.shadows low\"|--setting \"world.shadows high\"", "uncapped=|--uncapped"],
            ["benchmark", "--route", "gallery-quick"],
            temporary.RootPath
        );
        Assert.Equal(["--setting", "world.views-rate 0 0"], parsed[0].LowArguments);
        Assert.Equal(["--setting", "world.views-rate 0.1 1"], parsed[0].HighArguments);
        Assert.Equal(["--setting", "world.shadows low"], parsed[1].LowArguments);
        Assert.Equal(["--setting", "world.shadows high"], parsed[1].HighArguments);
        Assert.Empty(parsed[2].LowArguments);
        Assert.Equal(["--uncapped"], parsed[2].HighArguments);
        Assert.Throws<ArgumentException>(() => MeasureExperiment.ParseFactor("bad=world.shadows low|world.shadows high", ["bench", "startup", "--bake"], temporary.RootPath));
        Assert.Throws<ArgumentException>(() => MeasureExperiment.ParseFactor("same=world.shadows low|world.shadows low", ["benchmark"], temporary.RootPath));
        var badShadows = Assert.Throws<ArgumentException>(() => MeasureExperiment.ParseFactor("shadows=world.shadows off|world.shadows on", ["benchmark"], temporary.RootPath));
        Assert.Contains("off|low|medium|high", badShadows.Message);

        // 2. Full 2^2 factorial with 4 replicates where replicate #2 has one partial run (excluded whole -> 3 balanced blocks).
        ExperimentFactor[] factors = [
            new("views-rate", ["--setting", "world.views-rate 0 0"], ["--setting", "world.views-rate 0.1 1"]),
            new("shadows", ["--setting", "world.shadows low"], ["--setting", "world.shadows high"]),
        ];
        var request = new ExperimentRequest(
            Id: "exp1",
            Name: "frame-knobs",
            Checkout: temporary.RootPath,
            Created: DateTimeOffset.UnixEpoch,
            Build: new("a", "tree-a", "deadbeef"),
            Command: ["bench", "frames", "--all-gpu-passes", "--samples", "1"],
            Factors: factors,
            Fraction: 0,
            Generators: null,
            MaxOrder: 2,
            Metrics: [],
            Decides: "views-rate and shadows effects and interaction",
            Report: null,
            Figures: MeasureFigures.GpuPasses
        );
        var path = temporary.PathOf("exp1/experiment.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var loaded = Quiet with { OthersCpuSeconds = 40, OthersShare = 0.25, OthersCores = 4 };
        double[,] noise = {
            { -0.04, 0.03, 0.02, -0.01 },
            { 0.05, -0.02, -0.03, 0.04 },
            { 0.00, 0.00, 0.00, 0.00 }, // replicate 2 (will be excluded whole)
            { -0.01, -0.01, 0.01, -0.03 },
            { 0.00, 0.00, 0.00, 0.00 }, // replicate 4 (a child command fails)
        };
        using var deadline = new Puck.Abstractions.OperationDeadline(Timeout.InfiniteTimeSpan, TimeProvider.System);
        var (exit, output, error) = await ConsoleCapture.RunSplitAsync(() => MeasureExperiment.DrainAsync(
            [(path, request)],
            repeats: 5,
            seed: 7UL,
            sampleAsync: (item, design, replicate, position, treatment, expanded, directory, token) => {
                if (replicate == 4 && position == 1) { throw new InvalidOperationException("a treatment command failed"); }
                var a = design.Level(treatment, 0);
                var b = design.Level(treatment, 1);
                var eps = noise[replicate, treatment];
                // True effects: A shifts views by -2.0 (half-effect -1.0), B shifts surface by +0.8 (half-effect +0.4),
                // interaction A*B shifts views by -0.6 (half-effect -0.3); resolve is pure noise.
                var readings = new Dictionary<string, double>(StringComparer.Ordinal) {
                    ["/metrics/boot.gpu.world~1views/median"] = 8.0 + (-1.0 * a) + (-0.3 * a * b) + eps,
                    ["/metrics/boot.gpu.world~1surface/median"] = 2.0 + (0.4 * b) - (0.5 * eps),
                    ["/metrics/boot.gpu.world~1resolve/median"] = 1.5 + (0.25 * eps),
                };
                if (a > 0) { readings["/metrics/boot.gpu.world~1optional/median"] = 0.3; }
                var sampleLoad = ((replicate == 2) && (position == 1)) ? loaded : Quiet;
                var provenance = Puck.Hosting.ReadingProvenance.Of(load: sampleLoad, settled: Puck.Hosting.SettledEnds.NotApplicable, timing: false).ToJson();
                return Task.FromResult(new ExperimentSample(replicate, position, treatment, [a, b], readings, "fixture", Provenance: provenance));
            },
            token: CancellationToken.None,
            windowDeadline: deadline
        ));

        Assert.True(exit == CliExit.Success, output + error);
        Assert.Contains("replicate #3: PARTIAL, excluded whole to preserve balance", output);
        Assert.Contains("3 of 5 replicate block(s) usable", output);
        Assert.Contains("unmatched figures", output);
        var reportPath = Directory.GetFiles(temporary.PathOf("exp1/answers"), "report.json", SearchOption.AllDirectories).Single();
        var report = JsonSerializer.Deserialize<ExperimentReport>(File.ReadAllText(reportPath))!;
        Assert.Equal(3, report.UsableReplicates);
        Assert.Equal(2, report.PartialReplicates);
        Assert.Equal(20, report.Samples.Length);
        Assert.Contains("a treatment command failed", report.Samples.Single(sample => sample.Failure is not null).Failure);
        Assert.Equal(["/metrics/boot.gpu.world~1optional/median"], report.UnmatchedFigures!);
        Assert.Equal(3, report.Effects.Length);
        var effectA = report.Effects.Single(e => e.Name == "views-rate");
        var effectB = report.Effects.Single(e => e.Name == "shadows");
        var effectAB = report.Effects.Single(e => e.Name == "views-rate*shadows");
        Assert.True(effectA.Joint.Changed);
        Assert.Contains("/metrics/boot.gpu.world~1views/median", effectA.Joint.Carriers);
        Assert.InRange(effectA.Metrics.Single(m => m.Metric == "/metrics/boot.gpu.world~1views/median").MeanDifference!.Value, -2.15, -1.85);
        Assert.True(effectB.Joint.Changed);
        Assert.Contains("/metrics/boot.gpu.world~1surface/median", effectB.Joint.Carriers);
        Assert.InRange(effectB.Metrics.Single(m => m.Metric == "/metrics/boot.gpu.world~1surface/median").MeanDifference!.Value, 0.7, 0.9);
        Assert.True(effectAB.Joint.Changed);
        Assert.Contains("/metrics/boot.gpu.world~1views/median", effectAB.Joint.Carriers);
        Assert.InRange(effectAB.Metrics.Single(m => m.Metric == "/metrics/boot.gpu.world~1views/median").MeanDifference!.Value, -0.75, -0.45);

        // 3. Fractional 2^(4-1) resolution IV with --unit chapter and custom generator D=A*B*C:
        // main effects are clear, 2FIs carry exact alias chains (a*b = c*d).
        ExperimentFactor[] fourFactors = [
            new("a", ["--setting", "a 0"], ["--setting", "a 1"]),
            new("b", ["--setting", "b 0"], ["--setting", "b 1"]),
            new("c", ["--setting", "c 0"], ["--setting", "c 1"]),
            new("d", ["--setting", "d 0"], ["--setting", "d 1"]),
        ];
        var (fracDesign, fracP, fracGens) = MeasureExperiment.BuildDesign(fourFactors, fraction: 0, generatorSpecs: ["d=a*b*c"]);
        Assert.Equal(1, fracP);
        Assert.Equal(4, fracDesign.Resolution);
        var fracRequest = request with { Id = "exp2", Name = "frac-iv", Factors = fourFactors, Fraction = fracP, Generators = fracGens, Command = ["benchmark", "--route", "gallery-quick"] };
        var fracPath = temporary.PathOf("exp2/experiment.json");
        Directory.CreateDirectory(Path.GetDirectoryName(fracPath)!);
        var chapterAnalysis = new MeasurementAnalysisOptions(Puck.Maths.JointComparisonOptions.Default, MeasurementUnit.Chapter);
        var (fracExit, fracOut, fracErr) = await ConsoleCapture.RunSplitAsync(() => MeasureExperiment.DrainAsync(
            [(fracPath, fracRequest)],
            repeats: 1,
            seed: 3UL,
            sampleAsync: (item, design, replicate, position, treatment, expanded, directory, token) => {
                var lv = new int[4];
                design.Levels(treatment, lv);
                MeasurementChapter[] chapters = [
                    new("ch1", new Dictionary<string, double> { ["gpu.views.mean"] = 10.0 + (-1.2 * lv[0]) + (0.04 * lv[1]), ["gpu.surface.mean"] = 2.0 + (0.02 * lv[2]) }),
                    new("ch2", new Dictionary<string, double> { ["gpu.views.mean"] = 12.0 + (-1.1 * lv[0]) - (0.03 * lv[1]), ["gpu.surface.mean"] = 2.4 - (0.01 * lv[2]) }),
                    new("ch3", new Dictionary<string, double> { ["gpu.views.mean"] = 9.5 + (-1.3 * lv[0]) + (0.02 * lv[1]), ["gpu.surface.mean"] = 1.9 + (0.03 * lv[2]) }),
                    new("ch4", new Dictionary<string, double> { ["gpu.views.mean"] = 11.0 + (-1.15 * lv[0]) - (0.02 * lv[1]), ["gpu.surface.mean"] = 2.2 - (0.02 * lv[2]) }),
                ];
                var provenance = Puck.Hosting.ReadingProvenance.Of(load: Quiet, settled: Puck.Hosting.SettledEnds.NotApplicable, timing: false).ToJson();
                return Task.FromResult(new ExperimentSample(replicate, position, treatment, lv, new Dictionary<string, double>(), "fixture", Provenance: provenance, Chapters: chapters));
            },
            token: CancellationToken.None,
            windowDeadline: deadline,
            analysis: chapterAnalysis
        ));

        Assert.True(fracExit == CliExit.Success, fracOut + fracErr);
        Assert.Contains("effect a [clear]", fracOut);
        Assert.Contains("effect a*b (= c*d)", fracOut);
        var fracReport = JsonSerializer.Deserialize<ExperimentReport>(File.ReadAllText(Directory.GetFiles(temporary.PathOf("exp2/answers"), "report.json", SearchOption.AllDirectories).Single()))!;
        Assert.True(fracReport.Effects.Single(e => e.Name == "a").Joint.Changed);
        Assert.False(fracReport.Effects.Single(e => e.Name == "b").Joint.Changed);
        Assert.Equal(["c*d"], fracReport.Effects.Single(e => e.Name == "a*b").Aliases);

        // 4. Provenance mismatch across runs fails the experiment.
        var badRequest = request with { Id = "exp3", Name = "mismatch" };
        var badPath = temporary.PathOf("exp3/experiment.json");
        Directory.CreateDirectory(Path.GetDirectoryName(badPath)!);
        var (badExit, _, badErr) = await ConsoleCapture.RunSplitAsync(() => MeasureExperiment.DrainAsync(
            [(badPath, badRequest)],
            repeats: 2,
            seed: 1UL,
            sampleAsync: (item, design, replicate, position, treatment, expanded, directory, token) => {
                var provenance = Puck.Hosting.ReadingProvenance.Of(load: Quiet, settled: Puck.Hosting.SettledEnds.NotApplicable, timing: false, device: ((position == 0) ? "rtx4070" : "rtx2060")).ToJson();
                return Task.FromResult(new ExperimentSample(replicate, position, treatment, [1, 1], new Dictionary<string, double> { ["/metrics/boot.gpu.world~1views/median"] = 5.0 }, "fixture", Provenance: provenance));
            },
            token: CancellationToken.None,
            windowDeadline: deadline
        ));
        Assert.Equal(CliExit.Refused, badExit);
        Assert.Contains("differ in device", badErr);
    }

    [Fact]
    public async Task ExperimentRequestFreezesOneBuildAndRefusesResolutionBelowThreeBeforeFreezing() {
        using var tree = new GitScratchCheckout();
        tree.Write("Puck.slnx", "<Solution />");
        tree.Write("worlds/debug/debug.puck", "frozen world");
        tree.Write("build/Puck.World.dll", "fixture build");
        tree.Commit("inputs");

        var ok = await CliProcess.RunAsync("dotnet", [typeof(MeasureCommand).Assembly.Location, "measure", "experiment", "request",
            "--name", "render-knobs",
            "--world-artifact", Path.Combine(tree.Root, "build/Puck.World.dll"),
            "--input-tree", tree.Root,
            "--factor", "views-rate=world.views-rate 0 0|world.views-rate 0.1 1",
            "--factor", "shadows=world.shadows low|world.shadows high",
            "--factor", "gi=world.gi off|world.gi on",
            "--fraction", "1",
            "--figures", "gpu-passes",
            "--decides", "separate views-rate, shadows and gi main effects",
            "--", "benchmark", "--route", "gallery-quick", "--backend", "directx"],
            workingDirectory: tree.Root, timeout: TimeSpan.FromSeconds(30), cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(ok.ExitCode == 0, ok.Stdout + ok.Stderr);
        Assert.Contains("2^(3-1) resolution III, 4 runs/replicate", ok.Stdout);
        Assert.Contains("effect views-rate (= shadows*gi)", ok.Stdout);
        var manifest = Directory.GetFiles(Path.Combine(tree.Root, ".claude/scratch/measure/experiments"), "experiment.json", SearchOption.AllDirectories).Single();
        var item = JsonSerializer.Deserialize<ExperimentRequest>(File.ReadAllText(manifest))!;
        Assert.Equal(3, item.Factors.Length);
        Assert.Equal(["--setting", "world.views-rate 0 0"], item.Factors[0].LowArguments);
        Assert.Equal(["--setting", "world.views-rate 0.1 1"], item.Factors[0].HighArguments);

        var bad = await CliProcess.RunAsync("dotnet", [typeof(MeasureCommand).Assembly.Location, "measure", "experiment", "request",
            "--name", "bad-res",
            "--world-artifact", Path.Combine(tree.Root, "build/Puck.World.dll"),
            "--input-tree", tree.Root,
            "--factor", "a=world.a 0|world.a 1",
            "--factor", "b=world.b 0|world.b 1",
            "--factor", "c=world.c 0|world.c 1",
            "--factor", "d=world.d 0|world.d 1",
            "--generator", "c=a*b",
            "--generator", "d=a*b",
            "--figures", "gpu-passes",
            "--decides", "refused",
            "--", "benchmark", "--route", "gallery-quick"],
            workingDirectory: tree.Root, timeout: TimeSpan.FromSeconds(30), cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotEqual(0, bad.ExitCode);
        Assert.Contains("resolution 2", bad.Stderr);
    }
}
