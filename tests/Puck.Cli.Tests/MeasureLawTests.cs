using System.Text.Json;
using Xunit;

namespace Puck.Cli.Tests;

public sealed class MeasureLawTests {
    // The commands a request may name, resolved as puck measure resolves them.
    private static readonly MeasuredVerbs Verbs = new(verbs: PuckRootCommand.MeasuredCommands);

    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    public async Task ConfidenceEndpointsAreRefusedBeforeReadingRequests(string value) {
        var (exit, output, error) = await ConsoleCapture.RunSplitAsync(run: () => PuckRootCommand.InvokeAsync(
            args: ["measure", "run", $"absent-{Guid.NewGuid():N}", "--confidence", value, "--wait", "0"]));

        Assert.Equal(expected: CliExit.Refused, actual: exit);
        Assert.Contains(expectedSubstring: "--confidence", actualString: error);
        Assert.DoesNotContain(expectedSubstring: "requests", actualString: error);
        Assert.Empty(collection: output);
    }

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
        // Synthetic fixture: virtual clock and injected 100% CPU sample prove SettleAsync waits for both setup ticks.
        var clock = new Puck.Testing.VirtualClock();
        using var output = new StringWriter();
        var sample = new Puck.Cli.Host.HostSample(DateTimeOffset.UnixEpoch, 100, 16, 100, null, 0);
        var settle = TimeSpan.FromSeconds(30);
        var run = Puck.Cli.Host.HostQuiet.SettleAsync(settle, settle, output, clock, TestContext.Current.CancellationToken,
            () => Task.FromResult(sample), new Puck.Cli.Host.HostLoadThresholds(CapacityCpuPercent: 60, PressureDiskGb: 10));
        for (var index = 0; index < 2; index++) {
            var armed = clock.WhenArmedAsync(count: 1, ct: TestContext.Current.CancellationToken, dueTime: TimeSpan.FromSeconds(2));
            Assert.Same(armed, await Task.WhenAny(run, armed));
            clock.Advance(TimeSpan.FromSeconds(2));
        }
        Assert.Contains("cpu mean=100.0%", (await run.WaitAsync(TestContext.Current.CancellationToken)).Refusal);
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
            var armed = clock.WhenArmedAsync(count: 1, ct: TestContext.Current.CancellationToken, dueTime: TimeSpan.FromSeconds(2));
            Assert.Same(armed, await Task.WhenAny(run, armed));
            clock.Advance(TimeSpan.FromSeconds(2));
        }
        Assert.Null((await run.WaitAsync(TestContext.Current.CancellationToken)).Refusal);
        Assert.Contains("idle for 30 seconds", output.ToString());
    }

    [Fact]
    public void ATourPointerNamesItsBackendsChaptersAndPassesBeforeFreezingBuilds() {
        string[] boot = ["bench", "route", "--route", "boot", "--backend", "vulkan"];

        Verbs.File(boot, null, ["/metrics/boot.vulkan.settled.boot.host.frames.p99/median"]);
        var error = Assert.Throws<InvalidDataException>(() => Verbs.File(boot, null, ["/metrics/boot.vulkan.settled.boot.host.frames.p95/median"]));
        Assert.Contains("boot.vulkan.settled.boot.host.frames.p50", error.Message);
        Assert.Contains("puck.bench.v1", error.Message);
        Assert.Throws<InvalidDataException>(() => Verbs.File(boot, null, ["/metrics/boot.vulkan.settled.boot.host.frames.p99/samples/1"]));
        Verbs.File([.. boot, "--samples", "1"], null, ["/metrics/boot.vulkan.settled.boot.host.frames.p99/samples/0"]);
        Verbs.File([.. boot, "--gpu-pass", "world/glass"], null, ["/metrics/boot.vulkan.settled.boot.gpu.world:glass.mean/median"]);
        Assert.Throws<InvalidDataException>(() => Verbs.File(boot, null, ["/metrics/boot.vulkan.settled.boot.gpu.world:glass.mean/median"]));
        Verbs.File([.. boot, "--all-gpu-passes"], null, ["/metrics/boot.vulkan.settled.boot.gpu.world:any.mean/median"]);
        using var temporary = new Puck.Testing.TemporaryDirectory(prefix: "puck-route-plan-");
        var plan = temporary.PathOf("plan.json");
        File.WriteAllText(plan, """{"tour":{"stops":[{"name":"pool","lines":[]},{"name":"lake","lines":[]}]}}""");
        string[] tour = ["bench", "route", "--route", plan, "--chapter", "pool", "--backend", "vulkan"];
        Verbs.File(tour, null, ["/metrics/plan-json.vulkan.settled.pool.host.frames.p50/median"]);
        Assert.Throws<InvalidDataException>(() => Verbs.File(tour, null, ["/metrics/plan-json.vulkan.settled.lake.host.frames.p50/median"]));
        Verbs.File([.. tour, "--window"], null, ["/metrics/plan-json.vulkan.window.pool.window.produce-work.p99/median"]);
        // A World-played route's chapters are known only from its source, so its pointers are judged by shape.
        Verbs.File(["bench", "route", "--route", "gallery-quick"], null, ["/metrics/gallery-quick.directx.cold.my-chapter.frames.interval.p99/median"]);
        Assert.Throws<InvalidDataException>(() => Verbs.File(["bench", "route", "--route", "gallery-quick"], null, ["/metrics/cold.my-chapter/median"]));
    }

    [Fact]
    public void ReplicationInsideAPairIsRefusedAndAnAbsentCountIsFrozenAsOne() {
        var error = Assert.Throws<ArgumentException>(() => Verbs.File(["bench", "route", "--route", "boot", "--backend", "vulkan", "--samples", "3"], null, ["/metrics/boot.vulkan.settled.boot.host.frames.p99/median"]));
        Assert.Contains("--samples 3", error.Message);
        Assert.Throws<ArgumentException>(() => Verbs.File(["bench", "world", "--repeats=5"], null, ["/metrics/idle-tick/median"]));
        Assert.Throws<ArgumentException>(() => Verbs.File(["bench", "startup", "worlds/debug", "--samples", "0"], null, ["/metrics/startup/median"]));
        Assert.Equal(["bench", "startup", "worlds/debug", "--samples", "1"], Verbs.File(["bench", "startup", "worlds/debug"], null, ["/metrics/startup/median"]));
        Assert.Equal(["bench", "world", "--repeats", "1"], Verbs.File(["bench", "world"], null, ["/metrics/idle-tick/median"]));
        Assert.Equal(["bench", "route", "--samples", "1", "--route", "boot", "--backend", "vulkan"], Verbs.File(["bench", "route", "--samples", "1", "--route", "boot", "--backend", "vulkan"], null, ["/metrics/boot.vulkan.settled.boot.host.frames.p99/median"]));
        Assert.Equal(["bench", "idle", "--ticks", "60"], Verbs.File(["bench", "idle", "--ticks", "60"], null, ["/metrics/still.work-counts/median"]));
        Assert.Equal(["sweep", "--plan", "p.json"], Verbs.File(["sweep", "--plan", "p.json"], null, ["/signals/0/metrics/a"]));
    }

    // Every lane that times a World build declares the contract puck measure runs it by, and every one that does reads its
    // build and writes its report through the options the pairs supply; a lane added without one is caught here.
    [Fact]
    public void EveryLaneThatTimesAWorldBuildIsMeasuredAndNothingElseIs() {
        Assert.Equal(["bench world", "bench startup", "bench loops", "bench route", "bench idle", "sweep"], Verbs.Lanes());

        static IEnumerable<System.CommandLine.Command> Walk(System.CommandLine.Command command) => command.Subcommands.SelectMany(child => Walk(child).Prepend(child));

        foreach (var command in PuckRootCommand.MeasuredCommands().SelectMany(verb => Walk(verb).Prepend(verb))) {
            var supplied = command.Options.Count(option => option.Name is MeasuredCommand.ArtifactOption or MeasuredCommand.OutputOption);
            var builds = command.Options.Any(option => option.Name == MeasuredCommand.ArtifactOption);

            Assert.True((command is MeasuredCommand) == builds, $"{command.Name}: a lane takes {MeasuredCommand.ArtifactOption} exactly when it is measured");
            if (command is MeasuredCommand) { Assert.Equal(2, supplied); }
        }
    }

    // A lane that times no World build, and a retired or misspelled lane, are refused when the question is filed, naming
    // what measure can run, never frozen and run wrongly.
    [Fact]
    public void ACommandThatIsNoMeasuredLaneIsRefusedByNameWhenFiled() {
        var kernels = Assert.Throws<ArgumentException>(() => Verbs.File(["bench", "kernels"], null, ["/metrics/x/median"]));
        Assert.Contains("bench kernels times no World build", kernels.Message);
        Assert.Contains("bench route", kernels.Message);
        Assert.Contains("does not parse", Assert.Throws<ArgumentException>(() => Verbs.File(["bench", "frames"], null, ["/metrics/x/median"])).Message);
        Assert.Contains("does not parse", Assert.Throws<ArgumentException>(() => Verbs.File(["benchmark", "--route", "gallery-quick"], null, ["/metrics/x/median"])).Message);
        Assert.Contains("does not parse", Assert.Throws<ArgumentException>(() => Verbs.File(["bench", "route", "--stop", "a"], null, ["/metrics/x/median"])).Message);
        Assert.Contains("supplies", Assert.Throws<ArgumentException>(() => Verbs.File(["bench", "world", "--output", "x"], null, ["/metrics/idle-tick/median"])).Message);
        Assert.Contains("reads no figure set", Assert.Throws<ArgumentException>(() => Verbs.File(["bench", "world"], MeasuredFigures.GpuPasses, [])).Message);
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
        Assert.Null(Puck.Cli.Bench.RouteBenchmarks.ReadGpu(Pending, ["world/glass"]));
        Assert.Null(Puck.Cli.Bench.RouteBenchmarks.ReadGpu(Pending.Replace("frames=31", "frames=32", StringComparison.Ordinal), ["world/missing"]));
        var measured = Puck.Cli.Bench.RouteBenchmarks.ReadGpu(Pending.Replace("frames=31", "frames=32", StringComparison.Ordinal), ["world/glass"]);
        Assert.Equal(0.125, measured!["world/glass"]);
        Assert.Null(Puck.Cli.Bench.RouteBenchmarks.ReadGpu("[world.gpu-timing: on window=32 settled\nworld: refused timestamps unavailable]", ["world/glass"]));

        const string TwoPasses = "[world.gpu-timing: on window=32 settled\nworld/views: per-submission=5.000 ms per-presented-frame=5.000 ms samples=32 frames=32 submission=42 lastSubmission=42 present max-submission=6.000 ms maxFrame=40\nworld/surface: per-submission=1.500 ms per-presented-frame=1.500 ms samples=32 frames=32 submission=42 lastSubmission=42 present max-submission=2.000 ms maxFrame=40]";
        var all = Puck.Cli.Bench.RouteBenchmarks.ReadAllGpu(TwoPasses);
        Assert.NotNull(all);
        Assert.Equal(2, all!.Count);
        Assert.Equal(5.0, all["world/views"]);
        Assert.Equal(1.5, all["world/surface"]);
        Assert.Null(Puck.Cli.Bench.RouteBenchmarks.ReadAllGpu(TwoPasses.Replace("frames=32 submission=42 lastSubmission=42 present max-submission=2.000", "frames=31 submission=42 lastSubmission=42 present max-submission=2.000", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task JointVerdictJudgesVectorOfFiguresNamesCarriersAndRefusesTooFewUnitsWithoutGuessing() {
        using var temporary = new Puck.Testing.TemporaryDirectory(prefix: "puck-measure-joint-");
        var request = new MeasurementRequest("j", "gpu passes", temporary.RootPath, DateTimeOffset.UnixEpoch, new("a", "tree-a", null), new("b", "tree-b", null),
            ["bench", "route", "--route", "boot", "--all-gpu-passes", "--samples", "1"], [], "views faster without surface regression", null, Figures: MeasuredFigures.GpuPasses);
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
        // Bake metric validation and figure-set arguments.
        Verbs.File(["bench", "startup", "--bake"], null, ["/metrics/cold-bake/median", "/metrics/bake.stage.crossings/median", "/metrics/bake.allocated/median", "/metrics/bake.private-resident-peak/median"]);
        Assert.Throws<InvalidDataException>(() => Verbs.File(["bench", "startup"], null, ["/metrics/bake.allocated/median"]));
        Assert.Equal(["bench", "route", "--route", "boot", "--backend", "vulkan", "--samples", "1", "--all-gpu-passes"], Verbs.File(["bench", "route", "--route", "boot", "--backend", "vulkan"], MeasuredFigures.GpuPasses, []));
        Assert.Equal(["bench", "route", "--route", "gallery-quick", "--samples", "1"], Verbs.File(["bench", "route", "--route", "gallery-quick"], MeasuredFigures.GpuPasses, []));
        Assert.Throws<ArgumentException>(() => Verbs.File(["bench", "startup"], MeasuredFigures.Bake, []));
        Assert.Throws<ArgumentException>(() => Verbs.File(["bench", "route", "--route", "gallery-quick", "--headless"], MeasuredFigures.GpuPasses, []));

        // Benchmark chapter extraction preserves route order and supports --unit chapter.
        using var benchJson = JsonDocument.Parse("""
        {
          "schema": "puck.bench.v1",
          "verb": "bench route",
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
        var (flat, chapters) = Verbs.Figures(["bench", "route", "--route", "gallery-quick"], MeasuredFigures.GpuPasses, benchJson.RootElement);
        Assert.Equal(4, flat.Count);
        Assert.NotNull(chapters);
        Assert.Equal(["gallery-quick.directx.cold.spawn", "gallery-quick.directx.cold.arcade"], chapters!.Select(c => c.Name));

        // --unit chapter over 2 pairs x 2 chapters = 4 chapter units decides cleanly.
        using var temporary = new Puck.Testing.TemporaryDirectory(prefix: "puck-measure-chapter-");
        var request = new MeasurementRequest("c", "chapters", temporary.RootPath, DateTimeOffset.UnixEpoch, new("a", "tree-a", null), new("b", "tree-b", null),
            ["bench", "route", "--route", "gallery-quick"], [], "views faster", null, Figures: MeasuredFigures.GpuPasses);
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
        var error = Assert.Throws<InvalidDataException>(() => Verbs.File(["bench", "startup"], null, ["/Summary/MedianMilliseconds"]));
        Assert.Contains("puck.bench.v1", error.Message);
        Assert.Contains("startup", error.Message);
        Verbs.File(["bench", "world"], null, ["/metrics/idle-tick/median"]);
        Verbs.File(["sweep"], null, ["/signals/0/metrics/a~1b~0c"]);
        Assert.Throws<InvalidDataException>(() => Verbs.File(["sweep"], null, ["/metrics/idle-tick/median"]));
        var failure = Assert.Throws<ArgumentException>(() => Verbs.File(
            ["bench", "route", "--setting", "world.shadows on"], null, ["/metrics/gallery-quick.directx.cold.a.frames.interval.p99/median"]));
        Assert.Contains("off|low|medium|high", failure.Message);
        Assert.Contains("--state-edit", Verbs.ConsoleLineOptions(["bench", "idle"]));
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
        var command = MeasureCommand.FreezeCommand(tree.Root, ["sweep", "--plan=" + Path.Combine(tree.Root, "plans/measure.json"), "--world", Path.Combine(tree.Root, "worlds/debug")], []);
        Assert.Equal(new[] { "sweep", "--plan=plans/measure.json", "--world", "worlds/debug" }, command);
        Assert.Throws<ArgumentException>(() => MeasureCommand.FreezeCommand(tree.Root, ["bench", "world", "../outside.puck"], []));
        Assert.Throws<ArgumentException>(() => MeasureCommand.FreezeCommand(tree.Root, ["sweep", "--plan", target.PathOf("external.json")], []));
        // A console line is the World's, never a path, so a lane's console-line option keeps it verbatim.
        Assert.Equal(["bench", "route", "--setting", "../world.load elsewhere", "--setting=../world.load there"], MeasureCommand.FreezeCommand(tree.Root, ["bench", "route", "--setting", "../world.load elsewhere", "--setting=../world.load there"], ["--setting"]));
        Assert.Throws<ArgumentException>(() => MeasureCommand.FreezeCommand(tree.Root, ["bench", "route", "--setting", "../world.load elsewhere"], []));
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

        // A standalone scratch repository nested inside the checkout keeps its own isolated lease root.
        var nestedRoot = Path.Combine(tree.Root, "nested", "isolated");
        Directory.CreateDirectory(nestedRoot);
        GitScratchCheckout.Initialize(nestedRoot);
        File.WriteAllText(Path.Combine(nestedRoot, "Puck.slnx"), "<Solution />");
        var isolatedLeases = Path.Combine(nestedRoot, ".claude/leases");
        Assert.Equal(Puck.Abstractions.PuckPaths.Normalize(isolatedLeases), Puck.Abstractions.PuckPaths.Normalize(Puck.Hosting.LeaseFiles.RootOf(nestedRoot)!));

        // An extracted archive outside any repository resolves no lease directory.
        using var external = new Puck.Testing.TemporaryDirectory(prefix: "puck-archive-");
        File.WriteAllText(external.PathOf("Puck.slnx"), "<Solution />");
        Assert.Null(Puck.Hosting.LeaseFiles.RootOf(external.RootPath));
    }

}
