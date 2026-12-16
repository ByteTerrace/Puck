using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Gpu;
using Puck.Testing;
using Puck.World;

using Xunit;

namespace Puck.Cli.Bench.Tests;

/// <summary>
/// CONTRACT UNDER TEST: <c>puck bench compare</c> is the one comparison of two reports' counts, a counters report's or a
/// route report's. Between two counters reports each backend's run is held to itself by class: exit 0 when every exact
/// count agrees, exit 1 naming the kind, pass, detail and node of each difference (a count a side lacks or whose class
/// moved among them), pacing never compared, an allocation reading compared only as zero or not zero, and exit 2 for a
/// file that is not a report or two reports of unlike kinds. The counters lane's own check holds a report's two backends
/// to each other on deterministic counts and pass states alone.
/// </summary>
public sealed class BenchCompareLawTests {
    private static GpuDeviceIdentity Device(string backend) => new(
        AdapterName: "Example GPU",
        ApiVersion: "1.4.303",
        Backend: backend,
        DeviceId: 0x2786U,
        DriverVersion: "566.36",
        DriverVersionRaw: 0x8D8D8000UL,
        VendorId: 0x10DEU
    );
    private static WorldCountersRun Run(string backend, long dispatches = 1L, long submission = 61L, long pipelines = 14L, long allocated = 0L, GpuPassState sky = GpuPassState.Skipped) => new(
        Backend: backend,
        Compiler: "toolchain",
        Counts: [
            new WorldCount(Class: WorkClass.Deterministic, Kind: "state.arena.visits", Node: null, Pass: null, Source: "state.arena", Value: 12L),
            new WorldCount(Class: WorkClass.Pacing, Kind: "gpu.sample.submission", Node: "world", Pass: null, Source: "gpu", Value: submission),
            new WorldCount(Class: WorkClass.Deterministic, Kind: "gpu.dispatches", Node: "world", Pass: "upload", Source: "gpu", Value: dispatches),
            new WorldCount(Class: WorkClass.PerBackendDeterministic, Kind: "gpu.created.pipelines", Node: "world", Pass: null, Source: "gpu", Value: pipelines),
            new WorldCount(Class: WorkClass.AllocationZeroNonzero, Kind: "world.counters.read", Node: null, Pass: null, Source: "allocation", Value: allocated),
        ],
        Device: Device(backend: backend),
        GcMode: "workstation, concurrent",
        Height: 144,
        Passes: [
            new WorldCountersPass(Class: WorkClass.PerBackendDeterministic, Label: "upload", Node: "world", State: GpuPassState.Executed),
            new WorldCountersPass(Class: WorkClass.Deterministic, Label: "sky", Node: "world", State: sky),
        ],
        Width: 256
    );
    private static WorldCountersReport Report(WorldCountersRun vulkan, string source = "state-key") => new(
        Revision: new WorldCountersRevision(Commit: "0123abcd", SourceState: source),
        Runs: [vulkan, Run(backend: "directx")],
        Script: "tests/Puck.Counters/avatar.script.txt",
        Workload: "tests/Puck.Counters/avatar.puck"
    );
    private static (int ExitCode, string Output, string Error) Compare(WorldCountersReport left, WorldCountersReport right) {
        using var directory = new TemporaryDirectory(prefix: "puck-bench-compare-law-");

        var leftPath = directory.PathOf("left.json");
        var rightPath = directory.PathOf("right.json");

        CountersBench.WriteReport(path: leftPath, report: left);
        CountersBench.WriteReport(path: rightPath, report: right);

        return ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["bench", "compare", leftPath, rightPath]));
    }
    private static (int ExitCode, string Output, string Error) CompareText(string leftText, string? rightText = null) {
        using var directory = new TemporaryDirectory(prefix: "puck-bench-compare-law-");

        var leftPath = directory.PathOf("left.json");
        var rightPath = directory.PathOf("right.json");

        File.WriteAllText(contents: leftText, path: leftPath);
        if (rightText is null) {
            CountersBench.WriteReport(path: rightPath, report: Report(vulkan: Run(backend: "vulkan")));
        } else {
            File.WriteAllText(contents: rightText, path: rightPath);
        }

        return ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["bench", "compare", leftPath, rightPath]));
    }
    // The DIFFERS lines a comparison names, in order.
    private static string[] Differences(string output) => [.. output.ReplaceLineEndings(replacementText: "\n").Split('\n').Select(selector: static line => line.Trim()).Where(predicate: static line => line.StartsWith(value: "DIFFERS ", comparisonType: StringComparison.Ordinal)).Select(selector: static line => line["DIFFERS ".Length..])];

    [Fact]
    public void EqualCountersReportsCompareClean() {
        var (exitCode, output, _) = Compare(left: Report(vulkan: Run(backend: "vulkan")), right: Report(vulkan: Run(backend: "vulkan")));

        Assert.Equal(actual: exitCode, expected: CliExit.Success);
        Assert.Empty(collection: Differences(output: output));
        Assert.Contains(expectedSubstring: "compared 2 chapter(s); 0 difference(s)", actualString: output);
    }
    [Fact]
    public void OneDeterministicDifferenceFailsNamingKindPassAndNode() {
        var (exitCode, output, _) = Compare(left: Report(vulkan: Run(backend: "vulkan")), right: Report(vulkan: Run(backend: "vulkan", dispatches: 3L)));

        Assert.Equal(actual: exitCode, expected: CliExit.Failed);
        Assert.Equal(actual: Differences(output: output), expected: ["deterministic kind=gpu.dispatches pass=upload detail=- node=world source=gpu baseline=1 candidate=3"]);
        Assert.Contains(expectedSubstring: "[tests/Puck.Counters/avatar.puck/vulkan]", actualString: output);
    }
    [Fact]
    public void APerBackendCountIsHeldToItsOwnBackendAcrossReports() {
        var (exitCode, output, _) = Compare(left: Report(vulkan: Run(backend: "vulkan")), right: Report(vulkan: Run(backend: "vulkan", pipelines: 15L)));

        Assert.Equal(actual: exitCode, expected: CliExit.Failed);
        Assert.Contains(actualString: output, expectedSubstring: "DIFFERS per-backend-deterministic kind=gpu.created.pipelines pass=- detail=- node=world");
    }
    [Fact]
    public void APacingOnlyDifferenceIsIgnored() {
        var (exitCode, output, _) = Compare(left: Report(vulkan: Run(backend: "vulkan")), right: Report(vulkan: Run(backend: "vulkan", submission: 999L)));

        Assert.Equal(actual: exitCode, expected: CliExit.Success);
        Assert.Empty(collection: Differences(output: output));
    }
    [Fact]
    public void AnAllocationReadingComparesOnlyAsZeroOrNotZero() {
        var (flipped, flippedOutput, _) = Compare(left: Report(vulkan: Run(backend: "vulkan")), right: Report(vulkan: Run(backend: "vulkan", allocated: 24L)));

        Assert.Equal(actual: flipped, expected: CliExit.Failed);
        Assert.Contains(actualString: flippedOutput, expectedSubstring: "DIFFERS allocation-zero-nonzero kind=world.counters.read pass=- detail=- node=- source=allocation baseline=0 candidate=24");

        var (resized, resizedOutput, _) = Compare(left: Report(vulkan: Run(backend: "vulkan", allocated: 24L)), right: Report(vulkan: Run(backend: "vulkan", allocated: 4096L)));

        Assert.Equal(actual: resized, expected: CliExit.Success);
        Assert.Empty(collection: Differences(output: resizedOutput));
    }
    [Fact]
    public void APassStateThatMovedAndADetailOneSideLacksAreDifferences() {
        var (exitCode, output, _) = Compare(left: Report(vulkan: Run(backend: "vulkan")), right: Report(vulkan: Run(backend: "vulkan", sky: GpuPassState.NotReached)));

        Assert.Equal(actual: exitCode, expected: CliExit.Failed);
        Assert.Contains(actualString: output, expectedSubstring: "DIFFERS pass state node=world pass=sky baseline=skipped candidate=not-reached");

        var left = Run(backend: "vulkan") with { Passes = [new WorldCountersPass(Class: WorkClass.Deterministic, Label: "sky", Node: "world", State: GpuPassState.Skipped) { Details = ["plain", "stars"] }] };
        var right = left with { Passes = [left.Passes[0] with { Details = ["plain"] }] };
        var (detailExit, detailOutput, _) = Compare(left: Report(vulkan: left), right: Report(vulkan: right));

        Assert.Equal(actual: detailExit, expected: CliExit.Failed);
        Assert.Equal(actual: Differences(output: detailOutput), expected: ["pass detail node=world pass=sky detail=stars baseline=present candidate=absent"]);
    }
    [Fact]
    public void EqualPassTotalsDoNotHideAChangedLayerCost() {
        static WorldCount Layer(string? detail, long value) => new(Source: "gpu", Node: "world", Pass: "sky", Kind: GpuWork.SkyHashes.Name, Class: WorkClass.PerBackendDeterministic, Value: value, Detail: detail);

        var left = Run(backend: "vulkan") with { Counts = [Layer(detail: null, value: 9), Layer(detail: "stars", value: 4), Layer(detail: "clouds", value: 5)] };
        var right = left with { Counts = [Layer(detail: null, value: 9), Layer(detail: "stars", value: 3), Layer(detail: "clouds", value: 6)] };
        var differences = Differences(output: Compare(left: Report(vulkan: left), right: Report(vulkan: right)).Output);

        Assert.Equal(expected: 2, actual: differences.Length);
        Assert.Contains(collection: differences, filter: static line => line.Contains(comparisonType: StringComparison.Ordinal, value: "detail=stars"));
        Assert.Contains(collection: differences, filter: static line => line.Contains(comparisonType: StringComparison.Ordinal, value: "detail=clouds"));
    }
    [Fact]
    public void ACountOneSideLacksOrWhoseClassMovedIsADifference() {
        var lacking = Run(backend: "vulkan") with { Counts = [.. Run(backend: "vulkan").Counts.Where(predicate: static count => (count.Kind != "state.arena.visits"))] };
        var (lackExit, lackOutput, _) = Compare(left: Report(vulkan: Run(backend: "vulkan")), right: Report(vulkan: lacking));

        Assert.Equal(actual: lackExit, expected: CliExit.Failed);
        Assert.Contains(actualString: lackOutput, expectedSubstring: "DIFFERS deterministic kind=state.arena.visits pass=- detail=- node=- source=state.arena baseline=12 candidate=absent");

        var moved = Run(backend: "vulkan") with { Counts = [.. Run(backend: "vulkan").Counts.Select(selector: static count => ((count.Kind == "state.arena.visits") ? (count with { Class = WorkClass.PerBackendDeterministic }) : count))] };
        var (movedExit, movedOutput, _) = Compare(left: Report(vulkan: Run(backend: "vulkan")), right: Report(vulkan: moved));

        Assert.Equal(actual: movedExit, expected: CliExit.Failed);
        Assert.Contains(actualString: movedOutput, expectedSubstring: "class baseline=deterministic candidate=per-backend-deterministic");
    }
    [Fact]
    public void ReportsOfAnotherSourceCompareWithANote() {
        var (exitCode, _, error) = Compare(left: Report(vulkan: Run(backend: "vulkan")), right: Report(vulkan: Run(backend: "vulkan"), source: "other-key"));

        Assert.Equal(actual: exitCode, expected: CliExit.Success);
        Assert.Contains(expectedSubstring: "ran different sources (baseline state-key, candidate other-key)", actualString: error);
    }
    [Fact]
    public void AFileThatIsNotAReportOfEitherKindIsRefused() {
        var written = JsonSerializer.Serialize(value: Report(vulkan: Run(backend: "vulkan")), jsonTypeInfo: WorldJsonContext.Default.WorldCountersReport);

        var (foreign, _, foreignError) = CompareText(leftText: written.Replace(comparisonType: StringComparison.Ordinal, newValue: "\"puck.parity.manifest.v1\"", oldValue: $"\"{WorldCountersReport.SchemaVersion}\""));

        Assert.Equal(actual: foreign, expected: CliExit.Refused);
        Assert.Contains(actualString: foreignError, expectedSubstring: "is neither a puck.bench.v1 report");

        var (unmapped, _, unmappedError) = CompareText(leftText: written.Replace(comparisonType: StringComparison.Ordinal, newValue: "\"extra\":1,\"runs\":", oldValue: "\"runs\":"));

        Assert.Equal(actual: unmapped, expected: CliExit.Refused);
        Assert.Contains(actualString: unmappedError, expectedSubstring: "not a puck.counters.report.v1 report");

        var (garbage, _, _) = CompareText(leftText: "not json");

        Assert.Equal(actual: garbage, expected: CliExit.Refused);

        // A route report beside a counters report holds other readings: two of one kind or nothing.
        var (unlike, _, unlikeError) = CompareText(leftText: Route(runs: []).ToJsonString());

        Assert.Equal(actual: unlike, expected: CliExit.Refused);
        Assert.Contains(actualString: unlikeError, expectedSubstring: "a route report and the candidate a counters report");
    }
    [Fact]
    public void AWrittenCountersReportReadsBackAsWritten() {
        using var directory = new TemporaryDirectory(prefix: "puck-bench-counters-law-");

        var path = directory.PathOf("report.json");
        var report = Report(vulkan: Run(backend: "vulkan"));

        CountersBench.WriteReport(path: path, report: report);

        Assert.True(condition: CountersBench.TryReadReport(path: path, reason: out var reason, report: out var read), userMessage: reason);
        Assert.Equal(
            actual: JsonSerializer.Serialize(value: read, jsonTypeInfo: WorldJsonContext.Default.WorldCountersReport),
            expected: JsonSerializer.Serialize(value: report, jsonTypeInfo: WorldJsonContext.Default.WorldCountersReport)
        );
        Assert.Contains(expectedSubstring: "\"class\": \"per-backend-deterministic\"", actualString: File.ReadAllText(path: path));
    }
    [Fact]
    public void AcrossBackendsOnlyDeterministicCountsAndPassStatesMustAgree() {
        WorldCountersReport Both(WorldCountersRun vulkan, WorldCountersRun directx) => Report(vulkan: vulkan) with { Runs = [vulkan, directx] };

        Assert.Empty(collection: CountersBench.Disagreements(report: Both(vulkan: Run(backend: "vulkan"), directx: Run(backend: "directx", pipelines: 15L, submission: 90L, allocated: 64L))));

        // A count in a pass whose work follows the device reads per-backend-deterministic, so the backends may differ.
        static WorldCountersRun PerDevice(WorldCountersRun run) => run with { Counts = [.. run.Counts.Select(selector: static count => ((count.Pass == "upload") ? (count with { Class = WorkClass.PerBackendDeterministic }) : count))] };

        Assert.Empty(collection: CountersBench.Disagreements(report: Both(vulkan: PerDevice(run: Run(backend: "vulkan")), directx: PerDevice(run: Run(backend: "directx", dispatches: 2L)))));
        Assert.Equal(
            actual: CountersBench.Disagreements(report: Both(vulkan: Run(backend: "vulkan"), directx: Run(backend: "directx", dispatches: 2L, sky: GpuPassState.Executed))),
            expected: [
                "deterministic kind=gpu.dispatches pass=upload detail=- node=world source=gpu vulkan=1 directx=2",
                "pass state node=world pass=sky vulkan=skipped directx=executed",
            ]
        );
    }

    // A route report holding the runs given, as bench route writes it.
    private static JsonObject Route(JsonArray runs) => new() {
        ["schema"] = BenchReport.SchemaName,
        ["verb"] = "bench route",
        ["metrics"] = new JsonObject(),
        ["benchmark"] = new JsonObject { ["route"] = "gallery-quick", ["world"] = "worlds/official", ["runs"] = runs, ["unrun"] = new JsonArray() },
    };
    // One World-played run of one chapter.
    private static JsonObject RouteRun(string status = "ended", double p99 = 8.0, double draws = 40.0, string identity = "a") => new() {
        ["leg"] = "gallery-quick",
        ["backend"] = "vulkan",
        ["route"] = "gallery-quick",
        ["start"] = "fresh",
        ["conditions"] = new JsonObject { ["world"] = "worlds/official", ["backend"] = "vulkan" },
        ["loops"] = new JsonArray(new JsonObject {
            ["index"] = 0,
            ["kind"] = "cold",
            ["chapters"] = new JsonArray(new JsonObject {
                ["name"] = "arcade",
                ["status"] = status,
                ["arrival"] = "arrived",
                ["identity"] = identity,
                ["frames"] = new JsonObject { ["iterations"] = 600, ["interval"] = new JsonObject { ["p99"] = p99 } },
                ["hitches"] = new JsonObject { ["count"] = 0 },
                ["readings"] = new JsonObject { ["counters.render.record.draws"] = new JsonObject { ["change"] = draws } },
            }),
        }),
    };
    private static (int ExitCode, string Output, string Error) CompareRoutes(JsonObject left, JsonObject right) => CompareText(leftText: left.ToJsonString(), rightText: right.ToJsonString());

    [Fact]
    public void RouteReportsSetCountsSideBySideAndNeverJudgeATiming() {
        var (exitCode, output, _) = CompareRoutes(left: Route(runs: [RouteRun()]), right: Route(runs: [RouteRun(p99: 30.0, draws: 52.0)]));

        Assert.Equal(actual: exitCode, expected: CliExit.Success);
        Assert.Contains(expectedSubstring: "cold \"arcade\": comparable", actualString: output);
        Assert.DoesNotContain(expectedSubstring: "frames.interval.p99", actualString: output);
        Assert.Empty(collection: Differences(output: output));

        var all = ConsoleCapture.RunSplit(run: () => {
            using var directory = new TemporaryDirectory(prefix: "puck-bench-compare-law-");
            File.WriteAllText(directory.PathOf("left.json"), Route(runs: [RouteRun()]).ToJsonString());
            File.WriteAllText(directory.PathOf("right.json"), Route(runs: [RouteRun(draws: 52.0)]).ToJsonString());

            return SuiteRoot.Invoke(args: ["bench", "compare", directory.PathOf("left.json"), directory.PathOf("right.json"), "--all"]);
        });

        Assert.Contains(expectedSubstring: "reading.counters.render.record.draws: 40 -> 52 count (+12, +30%) [per frame]", actualString: all.Output);
    }
    [Fact]
    public void ARouteComparisonWithNothingComparableFailsAndAnUnlikeOneIsRefused() {
        var (unfinished, unfinishedOutput, _) = CompareRoutes(left: Route(runs: [RouteRun()]), right: Route(runs: [RouteRun(status: "timed out")]));

        Assert.Equal(actual: unfinished, expected: CliExit.Failed);
        Assert.Contains(expectedSubstring: "unavailable: the candidate chapter is timed out", actualString: unfinishedOutput);

        var other = RouteRun();
        other["conditions"]!["backend"] = "directx-ish";
        var (unlike, unlikeOutput, _) = CompareRoutes(left: Route(runs: [RouteRun()]), right: Route(runs: [other]));

        Assert.Equal(actual: unlike, expected: CliExit.Refused);
        Assert.Contains(expectedSubstring: "REFUSED unlike-conditions", actualString: unlikeOutput);

        var (changed, changedOutput, _) = CompareRoutes(left: Route(runs: [RouteRun()]), right: Route(runs: [RouteRun(identity: "b")]));

        Assert.Equal(actual: changed, expected: CliExit.Success);
        Assert.Contains(expectedSubstring: "changed workload", actualString: changedOutput);
    }
}
