using System.CommandLine;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Puck.Cli.Counters;
using System.Text.Json;
using Puck.World;

namespace Puck.Cli.Bench;

/// <summary><c>puck bench counters</c> — the work-counter collector. It boots the authored counters workload
/// (a world document and the console script that reads its counters, both named by <c>--world</c> and <c>--script</c>) offscreen once per
/// backend through the shared leg machinery, reads the one <c>world.counters --json</c> response the script asks for,
/// and writes a <c>puck.counters.report.v1</c> report: per backend the device identity, the offscreen resolution, the
/// shader toolchain, the GC mode, and every count tagged with its class. The deterministic counts and the passes'
/// states must agree across the two backends (<see cref="BenchComparison.AcrossBackends"/>). <c>puck bench compare</c>
/// holds two reports to each other.</summary>
public static class CountersBench {
    /// <summary>The file a run writes its report to when no <c>--output</c> names one.</summary>
    public const string ReportFileName = "counters.report.json";
    private const string ScratchPrefix = "puck-counters-";
    private const string Verb = "bench counters";
    private const int LegBackstopSeconds = 600;

    // The World build and both legs.
    private static readonly TimeSpan SuiteBudget = TimeSpan.FromSeconds(value: 1800);

    /// <summary>Reads a report, refusing one that is not a well-formed <c>puck.counters.report.v1</c>
    /// document.</summary>
    /// <param name="path">The report's path.</param>
    /// <param name="report">The report, or <see langword="null"/> when the method returns <see langword="false"/>.</param>
    /// <param name="reason">Why the file is not a report, or empty.</param>
    /// <returns><see langword="true"/> when the file is a report.</returns>
    public static bool TryReadReport(string path, [NotNullWhen(returnValue: true)] out WorldCountersReport? report, out string reason) {
        report = null;

        try {
            report = JsonSerializer.Deserialize(
                jsonTypeInfo: WorldJsonContext.Default.WorldCountersReport,
                utf8Json: File.ReadAllBytes(path: path)
            );
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException)) {
            reason = $"unreadable: {exception.Message.ReplaceLineEndings(replacementText: " ")}";

            return false;
        } catch (JsonException exception) {
            reason = $"not a {WorldCountersReport.SchemaVersion} report: {exception.Message.ReplaceLineEndings(replacementText: " ")}";

            return false;
        }

        if (report is null) {
            reason = $"not a {WorldCountersReport.SchemaVersion} report: the document is null";

            return false;
        }
        if (!string.Equals(
            a: report.Schema,
            b: WorldCountersReport.SchemaVersion,
            comparisonType: StringComparison.Ordinal
        )) {
            reason = $"a foreign report: its schema is '{report.Schema}', not '{WorldCountersReport.SchemaVersion}'";
            report = null;

            return false;
        }

        reason = string.Empty;

        return true;
    }
    /// <summary>Writes a report as indented UTF-8 JSON ending in one line feed.</summary>
    /// <param name="path">The file to write.</param>
    /// <param name="report">The report.</param>
    public static void WriteReport(string path, WorldCountersReport report) {
        var directory = Path.GetDirectoryName(path: path);

        if (directory is { Length: > 0 }) {
            _ = Directory.CreateDirectory(path: directory);
        }

        Puck.Confinement.AtomicFile.WriteAllText(
            contents: $"{JsonSerializer.Serialize(value: report, jsonTypeInfo: WorldJsonContext.Default.WorldCountersReport)}\n",
            path: path
        );
    }
    /// <summary>Names every deterministic count and pass state a report's two backends disagree on: the counters
    /// lane's own check, made by <see cref="BenchComparison.AcrossBackends"/>.</summary>
    /// <param name="report">The report.</param>
    /// <returns>One line per disagreement, naming its class, kind, pass, detail, node and source; empty when the backends
    /// agree or the report holds other than two.</returns>
    public static IReadOnlyList<string> Disagreements(WorldCountersReport report) => ((report.Runs.Count == 2)
        ? BenchComparison.AcrossBackends(
            left: BenchComparison.OfCounters(run: report.Runs[0], script: report.Script, workload: report.Workload),
            right: BenchComparison.OfCounters(run: report.Runs[1], script: report.Script, workload: report.Workload)
        )
        : []);
    private static int Report(IReadOnlyList<string> differences) {
        foreach (var difference in differences) {
            Console.Out.WriteLine(value: $"{Verb}: {difference}");
        }

        return ((differences.Count == 0)
            ? CliExit.Success
            : CliExit.Failed
        );
    }
    private static int Run(string? output, string world, string scriptPath, CancellationToken cancellationToken) {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repositoryRoot)) {
            return CliExit.Refused;
        }

        var worldPath = Path.GetFullPath(path: world);
        var workloadScriptPath = Path.GetFullPath(path: scriptPath);
        string script;
        int width;
        int height;

        try {
            script = File.ReadAllText(path: workloadScriptPath).ReplaceLineEndings(replacementText: "\n");

            if (!CliWorldDocuments.TryLoad(definition: out var workload, fullPath: out _, path: worldPath, reason: out var worldError)) {
                return CliExit.Refuse(verb: Verb, what: "the counters workload", why: worldError.ReplaceLineEndings(replacementText: " "));
            }

            width = workload.Host.Width;
            height = workload.Host.Height;
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException)) {
            return CliExit.Refuse(verb: Verb, what: "the counters workload", why: exception.Message.ReplaceLineEndings(replacementText: " "));
        }

        if (!script.EndsWith(value: '\n')) {
            script += "\n";
        }

        var commit = (CliGit.TryResolveCommit(
            repository: repositoryRoot,
            resolved: out var resolved,
            revision: "HEAD"
        )
            ? resolved
            : "unknown"
        );
        var compiler = new Puck.Shaders.ShaderToolchain().Identity;
        var suiteClock = Stopwatch.StartNew();

        using var scratch = RunDirectory.Create(prefix: ScratchPrefix);
        var runDirectory = scratch.Path;

        Console.Error.WriteLine(value: $"{Verb}: artifacts {CliPaths.ToDisplay(fullPath: runDirectory)}");

        if (!WorldOffscreenLeg.TryResolveWorld(
            build: out var artifact,
            cancellationToken: cancellationToken,
            repositoryRoot: repositoryRoot,
            runDirectory: runDirectory,
            verb: Verb
        )) {
            return CliExit.Refused;
        }

        // The suite's budget measures its legs; the wait for the build lease and the build are their own limits.
        suiteClock.Restart();

        using var lease = artifact;
        var runs = new List<WorldCountersRun>(capacity: WorldOffscreenLeg.Backends.Count);

        foreach (var backend in WorldOffscreenLeg.Backends) {
            var stateDirectory = WorldOffscreenLeg.StateDirectoryOf(backend: backend, runDirectory: runDirectory);

            var leg = WorldOffscreenLeg.Run(
                cancellationToken: cancellationToken,
                arguments: [],
                artifact: artifact.Path,
                backend: backend,
                budget: SuiteBudget,
                // A safety net, not the leg length: it outlasts the script's 180-second world.wait ready deadline, which
                // a pipeline cache the kernels have outgrown spends building in the driver, and a workload's ticks
                // after it at a rendered frame each, so a build that never finishes is named by that wait.
                exitAfterSeconds: LegBackstopSeconds,
                process: out var process,
                runDirectory: runDirectory,
                script: script,
                suiteClock: suiteClock,
                verb: Verb,
                world: worldPath
            );

            if (leg != CliExit.Success) {
                return leg;
            }
            if (!CountersReading.TryRead(
                backend: backend,
                compiler: compiler,
                height: height,
                reason: out var reason,
                run: out var run,
                stdout: process!.OutputLines.Where(predicate: static line => (line.Stream == CliProcessOutputStream.Stdout)).Select(selector: static line => line.Line),
                width: width
            )) {
                return CliExit.Refuse(verb: Verb, what: $"the {backend} leg's counters", why: reason);
            }

            runs.Add(item: run);
        }

        var report = new WorldCountersReport(
            Revision: new WorldCountersRevision(
                Commit: commit,
                SourceState: artifact.Key!
            ),
            Runs: runs,
            Script: CliPaths.ToDisplay(fullPath: workloadScriptPath, relativeTo: repositoryRoot),
            Workload: CliPaths.ToDisplay(fullPath: worldPath, relativeTo: repositoryRoot)
        );
        var reportPath = ((output is null)
            ? Path.Combine(
                path1: runDirectory,
                path2: ReportFileName
            )
            : Path.GetFullPath(path: output)
        );

        WriteReport(
            path: reportPath,
            report: report
        );
        Console.Out.WriteLine(value: $"{Verb}: report {CliPaths.ToDisplay(fullPath: reportPath)}");

        var exit = Report(differences: Disagreements(report: report));

        // With no --output the report is written into the run directory, which is then the run's product and kept.
        scratch.Conclude(passed: ((exit == CliExit.Success) && (output is not null)));

        return exit;
    }

    public static Command Create() {
        var outputOption = CliOptions.Output(description: "Where the report is written; the run's scratch directory when omitted.");
        var worldOption = new Option<string>(name: "--world") {
            Description = "The authored workload world: a document that fixes the camera and the offscreen resolution the script's reading is taken at.",
            Required = true,
        };
        var scriptOption = new Option<string>(name: "--script") {
            Description = "The console script containing one counters reading, written for the workload world.",
            Required = true,
        };
        var command = new Command(
            description: "Collect the counters workload's work counts offscreen once per backend and check the two agree.",
            name: "counters"
        ) { outputOption, worldOption, scriptOption };

        command.Detail(detail: $"""
            Boots --world offscreen once per backend (vulkan, then directx; no window
            is shown) from the World build of the checkout's current sources, runs --script
            on its console, and reads the one 'world.counters --json' response the script asks for. Writes a
            {WorldCountersReport.SchemaVersion} report (schema: tests/Puck.Counters/{WorldCountersReport.SchemaVersion}.schema.json)
            holding, per backend, the device identity, the offscreen resolution, the shader toolchain identity,
            the World's GC mode, every count tagged with its class (deterministic, per-backend-deterministic,
            pacing, allocation-zero-nonzero), and each render node's pass states. Prints the report's path, then
            one line per deterministic count or pass state the two backends disagree on, naming its kind, pass
            and node. Standard error carries progress; transcripts stay in the run's scratch directory.

            --world and --script name an authored workload and its script, such as the seated-avatar
            workload (tests/Puck.Counters/avatar.puck, run by avatar.script.txt). The report carries both paths. To judge a
            change, collect a report before and after it and compare them with 'puck bench compare'.

            These counts judge whether a change altered the work done, never how long it took. A timing
            change is judged by 'puck measure', which compares interleaved runs of a timed bench lane
            before and after it.

            Exit codes: 0 the backends agree, 1 a deterministic count or pass state differs, 2 a build, leg or
            reading refusal (a missing device or shader tool included).
            """);
        command.SetAction(action: (parseResult, cancellationToken) => Task.FromResult(result: Run(
            cancellationToken: cancellationToken,
            output: parseResult.GetValue(option: outputOption),
            scriptPath: parseResult.GetRequiredValue(option: scriptOption),
            world: parseResult.GetRequiredValue(option: worldOption)
        )));

        return command;
    }
}
