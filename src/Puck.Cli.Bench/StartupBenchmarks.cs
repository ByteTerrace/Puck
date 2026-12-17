using System.CommandLine;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Puck.Abstractions;

namespace Puck.Cli.Bench;

// Measures the real host in fresh processes. Builds and shutdown are outside the readiness interval; PNG readback
// and pipe delivery are inside the capture interval, making it a conservative bound on visible-frame readiness.
public static class StartupBenchmarks {
    // "cache" beside a completed player record opens both a package and a writable install. A bake has neither,
    // including when the named artifact itself runs as a player.
    public static string ColdCache(string sampleDirectory) => Path.GetFullPath(Path.Join(sampleDirectory, "cold-cache"));

    /// <summary>Default per-sample limit for ordinary startup measurements, in seconds.</summary>
    public const int DefaultStartupTimeoutSeconds = 120;
    /// <summary>Default per-sample limit for <c>--bake</c> cold-bake measurements, in seconds (sized so a cold bake on
    /// slower GPUs or larger worlds is never cut off by the warm-start default).</summary>
    public const int DefaultBakeTimeoutSeconds = 3600;
    /// <summary>Upper bound accepted by <c>--timeout-seconds</c>, in seconds.</summary>
    public const int MaxTimeoutSeconds = 7200;

    /// <summary>Resolves the effective per-sample timeout: an explicit <c>--timeout-seconds</c> value, or
    /// <see cref="DefaultBakeTimeoutSeconds"/> with <c>--bake</c>, or <see cref="DefaultStartupTimeoutSeconds"/>
    /// otherwise.</summary>
    public static int ResolveTimeoutSeconds(int? explicitTimeout, bool bake) =>
        (explicitTimeout ?? (bake ? DefaultBakeTimeoutSeconds : DefaultStartupTimeoutSeconds));

    public static Command Create(BenchHostSample? sampleHost) {
        var worlds = new Argument<string[]>(name: "worlds") { Arity = ArgumentArity.ZeroOrMore, Description = $"Worlds to boot: asset package folders, sources or documents. Default: the official world's package, {CliPaths.OfficialWorld}." };
        var artifact = new Option<string?>(MeasuredCommand.ArtifactOption) { Description = "Measure this Puck.World entry assembly instead of the build of the checkout's sources, which is built first, outside every sample, when no run has built that source state." };
        var output = new Option<string?>(MeasuredCommand.OutputOption) { Description = "Parent for a unique run directory containing report.json, transcripts, and captures." };
        var cache = new Option<string?>("--cache-dir") { Description = "World cache root shared across samples; an empty directory measures a cold boot followed by warm boots." };
        var samples = CliOptions.Count(defaultValue: 3, description: "Fresh processes measured per world, 1 to 100.", maximum: 100, minimum: 1, name: "--samples");
        var timeout = CliOptions.OptionalCount<int>(description: $"Seconds one sample may take before it is abandoned, 1 to {MaxTimeoutSeconds} (default {DefaultStartupTimeoutSeconds}, or {DefaultBakeTimeoutSeconds} with --bake).", maximum: MaxTimeoutSeconds, minimum: 1, name: "--timeout-seconds");
        var headless = new Option<bool>("--headless") { Description = "Measure console readiness only; default launches the windowed renderer and requires a completed PNG capture." };
        var bake = new Option<bool>("--bake") { Description = "Time the bake events before world.wait bakes reports settled. Uses a fresh cache and paused lockstep scheduling." };
        var backend = WorldLaunch.BackendOption(description: "Graphics backend for the windowed sample: auto, directx or vulkan.");
        var width = CliOptions.Count(defaultValue: 1280, description: "Window width in pixels for the rendered capture, 1 to 16384.", maximum: 16384, minimum: 1, name: "--width");
        var height = CliOptions.Count(defaultValue: 720, description: "Window height in pixels for the rendered capture, 1 to 16384.", maximum: 16384, minimum: 1, name: "--height");
        var json = new Option<bool>("--json") { Description = "Print the report (puck.bench.v1) on standard output instead of the summary line." };
        // The report holds `startup`, or with --bake `cold-bake` and the bake.* figures.
        var lane = new MeasuredLane(Pointer: (parse, pointer) => BenchFigures.Pointer(
            pointer: pointer,
            named: (parse.GetValue(option: bake) ? IsBakeMetricName : static name => (name == "startup")),
            samples: parse.GetValue(option: samples),
            described: (parse.GetValue(option: bake) ? "cold-bake, bake.stage.<stage> and the bake.* figures" : "startup")
        )) {
            Figures = new Dictionary<string, MeasuredFigures>(comparer: StringComparer.Ordinal) {
                [MeasuredFigures.Bake] = new(
                    Arguments: parse => ((parse.GetValue(option: bake) && !parse.GetValue(option: headless)) ? [] : throw new ArgumentException(message: $"--figures {MeasuredFigures.Bake} requires bench startup --bake.")),
                    Read: static (_, report) => (BenchFigures.Bake(report: report), null)
                ),
            },
            Replication = samples,
        };
        var command = new MeasuredCommand(description: "Measure fresh-process World startup serially, with isolated persistence for every sample.", lane: lane, name: "startup") { worlds, artifact, output, cache, samples, timeout, headless, bake, backend, width, height, json };

        command.SetAction(action: parse => Run(
            (parse.GetValue(argument: worlds) ?? []), parse.GetValue(option: artifact), parse.GetValue(option: output),
            parse.GetValue(option: samples), parse.GetValue(option: timeout), parse.GetValue(option: headless), parse.GetValue(option: width), parse.GetValue(option: height), parse.GetValue(option: cache),
            parse.GetValue(option: json), sampleHost, parse.GetValue(option: bake), parse.GetValue(option: backend)));
        command.Detail(detail: "Writes report.json (puck.bench.v1) in a unique run directory under --output after every sample: the World build's identity (version with its commit, SHA-256 of its engine assemblies), the host load sampled during the run, and the metric `startup` (console readiness headless, the completed capture windowed, in ms), or `cold-bake` with --bake, as median, p10 and p90. --bake uses --paused --lockstep to pin authority and display clocks, rather than measuring an ordinary windowed cold boot. It uses world.wait bakes for the settled verdict and times the recorded bake endpoints before that release. The later residency census is diagnostic. Boot, shutdown and lighting convergence are outside the interval. Once the bakes settle a --bake sample asks host.memory and records, per sample and as bake.* metrics, the host pool's refusals and the most bytes authoring held past its slots at once (overrun), the bakes' summed admission wait, the native allocator's committed bytes now and at their peak against the process's private resident bytes now and at their peak, and, from the bake's per-job lines, the ratio of each GPU job's measured to estimated time (p50, p90, p99, max over the jobs a measured rate priced) with the jobs furthest off and their operation mix. `puck measure` reads /metrics/startup/median or /metrics/cold-bake/median, and --figures bake. Exit 0 when every sample passed, 1 when one failed, 2 for invalid arguments.");
        return command;
    }

    private static int Run(string[] worlds, string? artifact, string? output, int samples, int? timeout, bool headless, int width, int height, string? cache, bool json, BenchHostSample? sampleHost, bool bake, Puck.World.WorldBackendPreference? backend) {

        if (bake && (headless || cache is not null)) { return CliExit.Refuse("bench startup", "--bake", "requires a windowed World and a fresh per-sample cache; omit --headless and --cache-dir."); }
        if (headless && backend is not null) { return CliExit.Refuse("bench startup", "--backend", "requires a windowed sample."); }
        var effectiveTimeout = ResolveTimeoutSeconds(explicitTimeout: timeout, bake: bake);

        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root)) { return 2; }
        var run = PuckPaths.Normalize(path: Path.Combine(path1: (output ?? RepositoryPaths.Artifact(relativePath: "startup")), path2: Guid.NewGuid().ToString(format: "N")));

        Directory.CreateDirectory(path: run);
        // The build happens before the first sample, so no sample's interval holds it.
        if (!WorldLaunch.TryResolve(build: out var build, error: out var buildError, logDirectory: run, named: artifact, repositoryRoot: root, spirv: (!headless && WorldLaunch.NeedsSpirv(backend: backend, shape: WorldShape.Windowed)), verb: "startup")) {
            Console.Error.WriteLine(value: $"startup: {buildError}");
            return 2;
        }
        using var held = build;
        artifact = build.Path;
        if (worlds.Length == 0) {
            worlds = [Path.Combine(path1: root, path2: CliPaths.OfficialWorld)];
        }
        worlds = worlds.Select(selector: Path.GetFullPath).ToArray();
        if (worlds.Any(predicate: path => !(File.Exists(path: path) || Directory.Exists(path: path))) || (worlds.Distinct(comparer: PuckPaths.Comparer).Count() != worlds.Length)) {
            Console.Error.WriteLine(value: "startup: every world must exist and occur exactly once.");
            return 2;
        }
        var rows = new List<StartupSample>();
        var start = BenchReport.Start(build: BenchBuild.Of(entryAssembly: artifact), repeats: samples, settings: new Dictionary<string, string> {
            ["worlds"] = string.Join(separator: ", ", values: worlds.Select(selector: static world => CliPaths.ToDisplay(fullPath: world))),
            ["headless"] = (headless ? "true" : "false"),
            ["bake"] = (bake ? "true" : "false"),
            ["backend"] = (backend?.ToString() ?? "document"),
            ["size"] = $"{width}x{height}",
            ["cacheDir"] = bake ? "(empty cold-cache per sample, demand only)" : ((cache is null) ? "(per sample)" : PuckPaths.Normalize(path: Path.GetFullPath(path: cache))),
        }, verb: "bench startup");
        var progress = (json ? Console.Error : Console.Out);
        using var host = new BenchHostRecorder(entryAssembly: artifact, sample: sampleHost);
        BenchReport Report(bool finished) => start with {
            Complete = (finished && (Summarize(rows, (worlds.Length * samples), headless, bake) is not null)),
            HostLoad = (finished ? host.Finish() : null),
            Metrics = ((Summarize(rows, (worlds.Length * samples), headless, bake) is { } metric) ? new Dictionary<string, BenchMetric>(collection: [new(key: (bake ? "cold-bake" : "startup"), value: metric), .. (bake ? BakeMetrics(rows: rows) : [])]) : new Dictionary<string, BenchMetric>()),
            Startup = rows.ToArray(),
        };

        progress.WriteLine(value: $"startup: {worlds.Length} worlds x {samples} fresh processes; {(headless ? "headless" : "windowed")} {width}x{height}; {run}");
        // Interleave repetitions so all samples of one world do not uniquely benefit from adjacent disk-cache use.
        for (var sample = 1; (sample <= samples); sample++) {
            for (var index = 0; (index < worlds.Length); index++) {
                var directory = $"{run}/{index:D3}/sample-{sample:D3}";

                Directory.CreateDirectory(path: directory);
                var capture = $"{directory}/frame.png";
                var cacheRoot = bake ? ColdCache(directory) : Path.GetFullPath(cache ?? $"{directory}/cache");
                if (bake) {
                    var store = CliWorldDocuments.MeshDirectories(cacheRoot: cacheRoot);
                    if (Path.Exists(cacheRoot) || store.Package is not null ||
                        !PuckPaths.Comparer.Equals(store.Writable, Path.Join(cacheRoot, "meshes"))) {
                        return CliExit.Refuse("bench startup", "--bake", $"requires a new, private cache at {cacheRoot}");
                    }
                }
                var request = new WorldLaunchRequest(Artifact: artifact, Step: "bench startup") {
                    Arguments = ["--width", width.ToString(provider: CultureInfo.InvariantCulture), "--height", height.ToString(provider: CultureInfo.InvariantCulture), "--capture-dir", $"{directory}/captures", "--cache-dir", cacheRoot, .. (bake ? new[] { "--paused", "--lockstep", "--mesh-cache", "demand" } : [])],
                    Backend = backend,
                    ExitAfterSeconds = 0,
                    Shape = (headless ? WorldShape.Headless : WorldShape.Windowed),
                    StateDirectory = $"{directory}/state",
                    Timing = true,
                    World = worlds[index],
                };
                StartupSample row;

                try {
                    using var launch = WorldLaunch.Admit(request: request);

                    CliProcessResult result;

                    if (bake) {
                        result = RunBakeSample(launch: launch, directory: directory, timeout: TimeSpan.FromSeconds(seconds: effectiveTimeout));
                    } else {
                        var input = "world.status\n" + (headless ? "" : $"world.wait 1\nworld.screenshot {JsonSerializer.Serialize(capture, StartupJsonContext.Default.String)}\n") + "wire.errors\n";

                        result = launch.Run(input: input, timeout: TimeSpan.FromSeconds(seconds: effectiveTimeout),
                            continueWhen: line => (headless
                                ? ((line.Stream == CliProcessOutputStream.Stdout) && (line.Line == "[wire.errors: 0 rejected]"))
                                : IsCaptureCompletion(capture: capture, line: line)),
                            continuationInput: "quit\n");
                        File.WriteAllText($"{directory}/stdout.log", result.Stdout);
                        File.WriteAllText($"{directory}/stderr.log", result.Stderr);
                    }
                    File.WriteAllLines($"{directory}/timeline.log", result.OutputLines.Select(static line =>
                        string.Create(CultureInfo.InvariantCulture, $"{line.ElapsedMilliseconds:0.000} {line.Stream} {line.Line}")));
                    row = Assess(worlds[index], sample, result, (headless || bake), capture);
                    if (bake) {
                        row = StartupBake.Assess(row, result) with {
                            EmptyCacheAtLaunch = cacheRoot,
                            BakeEstimates = StartupBakeEstimates.Read(lines: result.OutputLines),
                            BakeMemory = StartupBakeMemory.Read(lines: result.OutputLines),
                            BakeStages = StartupBakeStages.Read(lines: result.OutputLines),
                            BakeSurface = StartupBakeSurface.Read(lines: result.OutputLines),
                            BakeCensus = StartupBakeCensus.Read(lines: result.OutputLines),
                            BakeCollapse = StartupBakeCollapse.Read(lines: result.OutputLines),
                        };
                    }
                } catch (Exception exception) when ((exception is Win32Exception or IOException or InvalidOperationException or TimeoutException)) {
                    row = new(worlds[index], sample, null, null, null, exception.Message);
                }
                rows.Add(item: row);
                progress.WriteLine(value: ((row.Error is null)
                    ? (bake ? $"{CliPaths.ToDisplay(fullPath: worlds[index])} #{sample}: cold bake {row.BakeMilliseconds:F1} ms; {row.BakeMemory?.Describe() ?? "no host.memory answer"}; {row.BakeStages?.Describe() ?? "no stage walls"}; {row.BakeEstimates?.Describe() ?? "no job lines"}; {row.BakeCensus?.Describe() ?? "no owner census"}; {row.BakeCollapse?.Describe() ?? "no collapse counters"}" :$"{CliPaths.ToDisplay(fullPath: worlds[index])} #{sample}: console {row.ConsoleMilliseconds:F1} ms, capture {row.CaptureMilliseconds:F1} ms")
                    : $"FAIL {CliPaths.ToDisplay(fullPath: worlds[index])} #{sample}: {row.Error}"));
                if (row.BakeSurface is { } surfaces) {
                    foreach (var line in surfaces.Describe()) { progress.WriteLine(line); }
                }
                // Persist partial evidence after every child; interruption never turns the completed prefix into a full run.
                _ = Report(finished: false).Write(directory: run);
            }
        }
        var report = Report(finished: true);

        _ = report.Write(directory: run);
        if (json) { Console.Out.WriteLine(value: report.ToJson()); }
        else if (report.Complete) { foreach (var line in report.MetricLines()) { Console.WriteLine(value: $"startup: {line}"); } }
        else { Console.WriteLine(value: "startup: incomplete or failed samples; no corpus timing claimed."); }
        return (report.Complete ? 0 : 1);
    }

    public static StartupSample Assess(string world, int sample, CliProcessResult result, bool headless, string capture) {
        var ready = result.OutputLines.FirstOrDefault(predicate: line => ((line.Stream == CliProcessOutputStream.Stdout) && line.Line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[world.status:")));
        var frame = result.OutputLines.FirstOrDefault(predicate: line => IsCaptureCompletion(capture: capture, line: line));
        var errors = result.OutputLines.Any(predicate: line => ((line.Stream == CliProcessOutputStream.Stdout) && (line.Line == "[wire.errors: 0 rejected]")));
        var error = (result.TimedOut ? "process timed out" : ((result.ExitCode != 0) ? $"process exited {result.ExitCode}" : ((ready is null) ? "missing console readiness" :
            (!errors ? "missing clean command verdict" : ((!headless && ((frame is null) || !File.Exists(path: capture) || (new FileInfo(fileName: capture).Length == 0))) ? "missing completed frame capture" : null)))));

        if (!headless && result.OutputLines.Any(predicate: line =>
            ((line.Stream == CliProcessOutputStream.Stderr) && line.Line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[unified-overlay] skipped:")))) {
            error ??= "overlay unavailable; rendered startup is degraded";
        }

        return new(world, sample, ready?.ElapsedMilliseconds, frame?.ElapsedMilliseconds, result.ExitCode, error);
    }

    // A bake sample alternates a bounded wait on the bakes with one owner census over an interactive WorldProcess so
    // the census runs through the entire bake (whatever its duration, never truncated by a fixed pre-written buffer)
    // and stops immediately once world.wait bakes reports settled.
    private const int CensusWaitSeconds = 2;

    private static CliProcessResult RunBakeSample(WorldLaunch launch, string directory, TimeSpan timeout) {
        var started = Stopwatch.GetTimestamp();
        TimeSpan Remaining() => (timeout - Stopwatch.GetElapsedTime(startingTimestamp: started));

        using var world = launch.Start(logDirectory: directory);
        var timedOut = false;
        var progress = new StartupBake.Progress();

        if (world.Send(line: "world.status")) {
            while (!world.HasExited) {
                var remaining = Remaining();

                if (remaining <= TimeSpan.Zero) { timedOut = true; break; }

                var waitSeconds = Math.Clamp(value: ((int)Math.Ceiling(a: remaining.TotalSeconds)), min: 1, max: CensusWaitSeconds);
                var mark = world.LineCount;

                if (!world.Send(line: $"world.wait bakes {waitSeconds.ToString(provider: CultureInfo.InvariantCulture)}")) { break; }

                var answer = world.WaitFor(
                    from: mark,
                    accept: static line =>
                        ((line.Stream == CliProcessOutputStream.Stderr) &&
                            Puck.World.WorldReadinessLines.IsBakeWaitAnswer(line: line.Text)) ||
                        ((line.Stream == CliProcessOutputStream.Stdout) &&
                            line.Text.StartsWith(value: "[world.wait: refused", comparisonType: StringComparison.Ordinal)),
                    timeout: remaining
                );

                if (answer is null) { timedOut = !world.HasExited; break; }
                if (!world.Send(line: "host.memory names 40")) { break; }
                if ((answer.Stream == CliProcessOutputStream.Stdout) || answer.Text.StartsWith(value: Puck.World.WorldReadinessLines.BakesSettledPrefix, comparisonType: StringComparison.Ordinal)) {
                    break;
                }
                // A stalled bake may never reach its final census. Capture both the groups waiting
                // for work and the GPU service that owns their packets while the World is still live.
                if (progress.NeedsCensus(answer.Text, Stopwatch.GetElapsedTime(started)) &&
                    (!world.Send("world.benchmark settled work") || !world.Send("world.residency") ||
                        !world.Send("world.counters sdf.mesh-gi"))) { break; }
            }

            if (!timedOut && !world.HasExited) {
                var finishMark = world.LineCount;
                var tailSent = world.Send(line: "world.residency")
                    && world.Send(line: "host.memory")
                    && world.Send(line: "world.counters sdf.mesh-cache")
                    && world.Send(line: "world.counters sdf.mesh-gi")
                    && world.Send(line: "world.counters sdf.collapse")
                    && world.Send(line: "wire.errors");

                if (tailSent) {
                    var remaining = Remaining();
                    var verdict = ((remaining > TimeSpan.Zero)
                        ? world.WaitFor(from: finishMark, accept: static line => ((line.Stream == CliProcessOutputStream.Stdout) && line.Text.StartsWith(value: "[wire.errors: ", comparisonType: StringComparison.Ordinal)), timeout: remaining)
                        : null);

                    if (verdict is null) { timedOut = !world.HasExited; }
                    else { _ = world.Quit(); }
                }
            }
        }

        int exitCode;

        if (timedOut) {
            world.Kill();
            exitCode = -1;
        } else {
            var shutdownBudget = Remaining();
            var exited = world.WaitForExit(timeout: ((shutdownBudget > TimeSpan.Zero) ? shutdownBudget : TimeSpan.FromSeconds(seconds: 5)));

            if (exited is { } code) {
                exitCode = code;
            } else {
                timedOut = true;
                exitCode = -1;
            }
        }

        var recorded = world.LinesFrom(from: 0);
        var outputLines = new CliProcessOutputLine[recorded.Count];
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();

        for (var i = 0; (i < recorded.Count); i++) {
            var line = recorded[i];

            outputLines[i] = new CliProcessOutputLine(ElapsedMilliseconds: line.ElapsedMilliseconds, Line: line.Text, Sequence: (line.Index + 1), Stream: line.Stream);
            if (line.Stream == CliProcessOutputStream.Stdout) { _ = stdout.AppendLine(value: line.Text); }
            else { _ = stderr.AppendLine(value: line.Text); }
        }
        return new CliProcessResult(ExitCode: exitCode, OutputLines: outputLines, Stderr: stderr.ToString(), Stdout: stdout.ToString(), TimedOut: timedOut);
    }

    private static bool IsCaptureCompletion(CliProcessOutputLine line, string capture) =>
        ((line.Stream == CliProcessOutputStream.Stderr) &&
        line.Line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[capture] ") &&
        Puck.Abstractions.PuckPaths.Slashed(path: line.Line).EndsWith($" -> {Puck.Abstractions.PuckPaths.Slashed(path: capture)}", StringComparison.Ordinal));

    private static readonly (string Name, string Unit, Func<StartupSample, double?> Read)[] BakeFigureSpecs = [
        ("bake.admission-wait", "s", static row => row.BakeMemory?.AdmissionWaitSeconds),
        ("bake.host-refusals", "count", static row => row.BakeMemory?.Refusals),
        ("bake.overrun", "bytes", static row => row.BakeMemory?.Overrun),
        ("bake.allocated", "MiB", static row => ((row.BakeMemory?.ManagedAllocatedBytes is { } bytes)
            ? (bytes / (double)(1L << 20))
            : ((row.BakeStages?.ManagedAllocatedGigabytes is { } gb) ? ((gb * 1e9) / (1L << 20)) : null))),
        ("bake.gc-pause", "s", static row => row.BakeStages?.GcPauseSeconds),
        ("bake.samples-dispatched", "count", static row => row.BakeStages?.DispatchedSamples),
        ("bake.field-rows", "count", static row => row.BakeStages?.FieldRows),
        ("bake.fine-samples", "count", static row => row.BakeStages?.FineSamples),
        ("bake.total-samples-granted", "count", static row => CacheCount(row, "samples-granted")),
        ("bake.total-field-rows", "count", static row => CacheCount(row, "field-rows")),
        ("bake.total-fine-samples", "count", static row => CacheCount(row, "fine-samples")),
        ("bake.crossings-contour-cpu-share", "ratio", static row => row.BakeStages?.CrossingsContourCpuShare),
        ("bake.allocator-committed", "MiB", static row => Mebibytes(bytes: row.BakeMemory?.AllocatorCommittedBytes)),
        ("bake.allocator-committed-peak", "MiB", static row => Mebibytes(bytes: row.BakeMemory?.AllocatorCommittedPeakBytes)),
        ("bake.private-resident", "MiB", static row => Mebibytes(bytes: row.BakeMemory?.PrivateResidentBytes)),
        ("bake.private-resident-peak", "MiB", static row => Mebibytes(bytes: row.BakeMemory?.PrivateResidentPeakBytes)),
        ("bake.private-commit-peak", "MiB", static row => Mebibytes(bytes: row.BakeMemory?.PrivateCommitPeakBytes)),
        ("bake.driver-nonresident", "MiB", static row => Mebibytes(bytes: row.BakeMemory?.DriverNonresidentBytes)),
        ("bake.census-driver-nonresident", "MiB", static row => Mebibytes(bytes: row.BakeCensus?.DriverNonresidentBytes)),
        ("bake.census-committed", "MiB", static row => Mebibytes(bytes: row.BakeCensus?.AllocatorCommittedBytes)),
        ("bake.census-owned", "MiB", static row => Mebibytes(bytes: (row.BakeCensus is { } census) ? (census.HostOwnedBytes + census.OmittedOwnedBytes) : null)),
        ("bake.census-residual", "MiB", static row => Mebibytes(bytes: row.BakeCensus?.ResidualBytes)),
        ("bake.census-account", "MiB", static row => Mebibytes(bytes: row.BakeCensus?.AccountBytes)),
        ("bake.collapse-runs", "levels", static row => CollapseCount(row.BakeCollapse, "runs")),
        ("bake.collapse-kept", "levels", static row => CollapseCount(row.BakeCollapse, "kept")),
        ("bake.collapse-dropped", "levels", static row => row.BakeCollapse?.Dropped),
        ("bake.collapse-stopped", "levels", static row => CollapseCount(row.BakeCollapse, "stopped")),
        ("bake.collapse-passes", "passes", static row => CollapseCount(row.BakeCollapse, "passes")),
        ("bake.collapse-dropped-passes", "passes", static row => CollapseCount(row.BakeCollapse, "dropped-passes")),
        ("bake.collapse-priced", "places", static row => CollapseCount(row.BakeCollapse, "priced")),
        ("bake.collapse-quiet", "places", static row => CollapseCount(row.BakeCollapse, "quiet")),
        ("bake.collapse-tried", "edges", static row => CollapseCount(row.BakeCollapse, "tried")),
        ("bake.collapse-taken", "edges", static row => CollapseCount(row.BakeCollapse, "taken")),
        ("bake.collapse-listed", "samples", static row => CollapseCount(row.BakeCollapse, "listed")),
        ("bake.collapse-measured", "samples", static row => CollapseCount(row.BakeCollapse, "measured")),
        ("bake.estimate-ratio.p50", "ratio", static row => row.BakeEstimates?.P50),
        ("bake.estimate-ratio.p90", "ratio", static row => row.BakeEstimates?.P90),
        ("bake.estimate-ratio.p99", "ratio", static row => row.BakeEstimates?.P99),
        ("bake.estimate-ratio.max", "ratio", static row => row.BakeEstimates?.Max),
    ];

    /// <summary>The prefix of per-stage worker wall-time metrics a <c>--bake</c> report emits.</summary>
    public const string BakeStageMetricPrefix = "bake.stage.";

    /// <summary>The bake figure set's metrics beside the stage walls: its seconds, allocation and held bytes.</summary>
    public static readonly string[] BakeScalarMetrics = [
        "cold-bake",
        "bake.allocated",
        "bake.gc-pause",
        "bake.private-resident-peak",
        "bake.private-commit-peak",
        "bake.driver-nonresident",
        "bake.census-driver-nonresident",
        "bake.private-resident",
        "bake.allocator-committed-peak",
        "bake.allocator-committed",
        "bake.census-account",
        "bake.census-owned",
    ];

    /// <summary>Returns whether <paramref name="name"/> is a metric key emitted by <c>bench startup --bake</c>.</summary>
    /// <param name="name">The metric key under <c>/metrics/</c>.</param>
    /// <returns><see langword="true"/> for <c>cold-bake</c>, every <c>bake.*</c> summary figure and any
    /// <c>bake.stage.&lt;stage&gt;</c> wall time.</returns>
    public static bool IsBakeMetricName(string name) =>
        (name == "cold-bake") ||
        ((name.Length > BakeStageMetricPrefix.Length) && name.StartsWith(value: BakeStageMetricPrefix, comparisonType: StringComparison.Ordinal)) ||
        BakeFigureSpecs.Any(predicate: spec => (spec.Name == name));

    private static long? CacheCount(StartupSample row, string name) => row.BakeCacheCounters?.TryGetValue(name, out var value) == true ? value : null;
    private static double? CollapseCount(StartupBakeCollapse? collapse, string name) => ((collapse is not null) && collapse.Counts.TryGetValue(key: name, value: out var value) ? value : null);
    private static double? Mebibytes(long? bytes) => ((bytes is { } value) ? (value / (double)(1L << 20)) : null);

    // The bake's host memory, stage wall, allocation and estimate figures as metrics, each over the samples that read it:
    // what puck measure compares across builds beside the bake's time.
    public static IEnumerable<KeyValuePair<string, BenchMetric>> BakeMetrics(IReadOnlyList<StartupSample> rows) {
        foreach (var (name, unit, read) in BakeFigureSpecs) {
            var values = rows.Select(selector: read).OfType<double>().Where(predicate: double.IsFinite).ToArray();

            if (values.Length > 0) { yield return new(key: name, value: BenchMetric.Of(samples: values, unit: unit)); }
        }

        if (rows.Count > 0 && rows[0].BakeGpuMilliseconds is { } gpu) {
            foreach (var name in gpu.Keys) {
                var times = rows.Select(row => row.BakeGpuMilliseconds?.TryGetValue(name, out var time) == true ? (double?)time : null)
                    .OfType<double>().ToArray();
                if (times.Length == rows.Count) { yield return new($"bake.gpu.{name}", BenchMetric.Of(samples: times, unit: "ms")); }
            }
        }
        var stages = new SortedSet<string>(comparer: StringComparer.Ordinal);

        foreach (var row in rows) {
            if (row.BakeStages is null) { continue; }
            foreach (var stage in row.BakeStages.StageWallSeconds.Keys) { _ = stages.Add(item: stage); }
        }
        foreach (var stage in stages) {
            var values = rows.Select(selector: row => ((row.BakeStages is not null) && row.BakeStages.StageWallSeconds.TryGetValue(key: stage, value: out var seconds) ? (double?)seconds : null))
                .OfType<double>().Where(predicate: double.IsFinite).ToArray();

            if (values.Length > 0) { yield return new(key: $"{BakeStageMetricPrefix}{stage}", value: BenchMetric.Of(samples: values, unit: "s")); }
            var cpu = rows.Select(row => row.BakeStages?.StageCpuSeconds is { } times && times.TryGetValue(stage, out var time) ? (double?)time : null)
                .OfType<double>().ToArray();
            if (cpu.Length == rows.Count) { yield return new(key: $"{BakeStageMetricPrefix}cpu.{stage}", value: BenchMetric.Of(samples: cpu, unit: "s")); }
        }
    }
    // Every sample of every world, or null until all of them passed.
    public static BenchMetric? Summarize(IReadOnlyList<StartupSample> rows, int expected, bool headless, bool bake = false) {
        if ((rows.Count != expected) || (rows.Count == 0) || rows.Any(predicate: row => (row.Error is not null))) { return null; }
        var values = rows.Select(selector: row => (bake ? row.BakeMilliseconds : headless ? row.ConsoleMilliseconds : row.CaptureMilliseconds)).ToArray();

        if (values.Any(predicate: value => ((value is null) || !double.IsFinite(d: value.Value) || (value.Value < 0)))) { return null; }
        return BenchMetric.Of(samples: [.. values.Select(selector: static value => value!.Value)], unit: "ms");
    }
}
public sealed record StartupSample(string World, int Sample, double? ConsoleMilliseconds, double? CaptureMilliseconds, int? ExitCode, string? Error) {
    /// <summary>Gets the interval between bake endpoints before the wait releases under paused lockstep scheduling,
    /// in milliseconds. Authority and presentation clocks are pinned; this is not ordinary windowed startup.</summary>
    public double? BakeMilliseconds { get; init; }
    /// <summary>Gets each reported residency's identity and observed bake endpoints, relative to process launch.</summary>
    public IReadOnlyList<StartupBakeResidency>? BakeResidencies { get; init; }
    /// <summary>The verified empty, private device cache, with no package or player fallback.</summary>
    public string? EmptyCacheAtLaunch { get; init; }
    /// <summary>The host's mesh cache counters across all residencies in this sample.</summary>
    public IReadOnlyDictionary<string, long>? BakeCacheCounters { get; init; }
    /// <summary>GPU milliseconds by bake kernel at completion and by host lighting operation at the settled census.</summary>
    public IReadOnlyDictionary<string, double>? BakeGpuMilliseconds { get; init; }
    /// <summary>Gets the host memory the bake left and the most it held, or <see langword="null"/> without a bake or
    /// without the World's <c>host.memory</c> answer.</summary>
    public StartupBakeMemory? BakeMemory { get; init; }
    /// <summary>Gets each CPU stage's summed worker wall time and managed allocation/GC pause from
    /// <c>[sdf.mesh-bake] done</c> lines, or <see langword="null"/> when absent.</summary>
    public StartupBakeStages? BakeStages { get; init; }
    /// <summary>Gets how far the bake's GPU job estimates landed from what the jobs measured, or <see langword="null"/>
    /// when no job line was written.</summary>
    public StartupBakeEstimates? BakeEstimates { get; init; }
    public StartupBakeSurface? BakeSurface { get; init; }
    /// <summary>Gets who held the host's memory when the native allocator's committed bytes stood highest among the owner
    /// censuses the sample read during the bake, or <see langword="null"/> without a bake or a census.</summary>
    public StartupBakeCensus? BakeCensus { get; init; }
    /// <summary>Gets the collapse's work counters (<c>sdf.collapse</c>) the World answered once the bakes settled, or
    /// <see langword="null"/> without a bake or an answer.</summary>
    public StartupBakeCollapse? BakeCollapse { get; init; }
}

[JsonSerializable(typeof(string))]
internal sealed partial class StartupJsonContext : JsonSerializerContext;
