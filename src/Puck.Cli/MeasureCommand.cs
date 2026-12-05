using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using Puck.Hosting;
using System.Text.Json.Serialization;
using Puck.Abstractions;
using Puck.Assets.Documents;
using Puck.Cli.Bench;
using Puck.Confinement;
using Puck.Maths;

namespace Puck.Cli;

/// <summary>The shared queue of timing questions, drained under one priority quiet window.</summary>
public static class MeasureCommand {
    public static Command Create(TimeProvider clock, LeaseSettle settleWait) {
        var name = new Option<string>("--name") { Description = "The timing question's name.", Required = true };
        var before = new Option<string?>("--before-world-artifact") { Description = "Before Puck.World.dll; its entire output directory is copied into the request." };
        var after = new Option<string?>("--after-world-artifact") { Description = "After Puck.World.dll; its entire output directory is copied into the request." };
        var beforeCommit = new Option<string?>("--before-commit") { Description = "Commit to export and freeze with the existing World build store instead of --before-world-artifact." };
        var afterCommit = new Option<string?>("--after-commit") { Description = "Commit to export and freeze instead of --after-world-artifact." };
        var beforeTree = new Option<string?>("--before-input-tree") { Description = "Input tree paired with --before-world-artifact: worlds and plan inputs at their repository-relative paths. Copied when filed." };
        var afterTree = new Option<string?>("--after-input-tree") { Description = "Input tree paired with --after-world-artifact. Required for an artifact side; commit sides use their own whole tree." };
        var metrics = new Option<string[]>("--metric") { Description = "Numeric JSON pointer in the command's report, repeatable: /metrics/idle-tick/median for bench world; /metrics/startup/median for bench startup (/metrics/cold-bake/median or /metrics/bake.*/median with --bake); /metrics/boot.frames.p99/median for bench frames; /metrics/<backend>.<cold|warm|steady>.<chapter-slug>.frames.interval.p99/median for benchmark; /signals/0/metrics/<key> for sweep. Combine with or replace by --figures." };
        var figures = new Option<string?>("--figures") { Description = $"Vector figure preset instead of or beside --metric: '{MeasureFigures.GpuPasses}' (every GPU pass from benchmark or windowed bench frames) or '{MeasureFigures.Bake}' (seconds, stage walls, managed allocation and held bytes from bench startup --bake)." };
        var decides = new Option<string>("--decides") { Description = "What result decides the question, including units and tolerance. Kept with the answer for the lead's judgement.", Required = true };
        var command = CliOptions.ForwardedCommand(description: "A puck bench world, bench startup, bench frames, benchmark or sweep command after -- (omit puck). Output and World artifact are supplied by the runner.");
        var request = new Command(description: "Freeze before and after builds and queue a timing question in the main checkout's ignored scratch.", name: "request") { name, before, after, beforeCommit, afterCommit, beforeTree, afterTree, metrics, figures, decides, command };

        request.SetAction(async (parse, token) => {
            var root = RepositoryPaths.RequireRoot();
            var queue = await QueueAsync(root, token).ConfigureAwait(continueOnCapturedContext: false);
            var arguments = parse.GetValue(argument: command)!;
            var figureSet = parse.GetValue(option: figures);

            ValidateCommand(arguments: arguments);
            arguments = MeasureFigures.NormalizeCommand(command: arguments, figures: figureSet);
            // The frozen command carries its inner sample count explicitly, so a default above one never replicates inside a pair.
            arguments = PinInnerSamples(arguments: arguments);
            var selected = (parse.GetValue(option: metrics) ?? []);

            if (((selected.Length == 0) && (figureSet is null)) || selected.Any(predicate: static metric => !metric.StartsWith(value: '/')) || (selected.Distinct(comparer: StringComparer.Ordinal).Count() != selected.Length)) {
                return CliExit.Refuse(verb: "measure request", what: "--metric", why: "pass --figures (gpu-passes or bake) or distinct JSON pointers starting with /.");
            }
            foreach (var metric in selected) { ValidateMetric(command: arguments, pointer: metric); }
            if (string.IsNullOrWhiteSpace(value: parse.GetValue(option: name)) || string.IsNullOrWhiteSpace(value: parse.GetValue(option: decides))) {
                return CliExit.Refuse(verb: "measure request", what: "question", why: "--name and --decides must be nonempty.");
            }
            var id = Guid.NewGuid().ToString(format: "N");
            var directory = Path.Combine(queue, id);

            Directory.CreateDirectory(path: directory);
            // request.json is the publication point: a half-frozen request is never runnable.
            var buildStore = Path.Combine(path1: queue, path2: "build-store");
            var a = Freeze(root, directory, "before", parse.GetValue(option: before), parse.GetValue(option: beforeCommit), parse.GetValue(option: beforeTree), buildStoreRoot: buildStore);
            var b = Freeze(root, directory, "after", parse.GetValue(option: after), parse.GetValue(option: afterCommit), parse.GetValue(option: afterTree), buildStoreRoot: buildStore);

            arguments = FreezeCommand(arguments: arguments, checkout: root);
            var item = new MeasurementRequest(id, parse.GetValue(option: name)!, PuckPaths.Normalize(path: root), clock.GetUtcNow(), a, b, arguments, selected, parse.GetValue(option: decides)!, null, Figures: figureSet);

            Write(Path.Combine(path1: directory, path2: "request.json"), item, MeasureJsonContext.Default.MeasurementRequest);
            Console.WriteLine(value: $"measure: queued {id} {item.Name}; frozen builds and request at {PuckPaths.Normalize(path: directory)}");
            return 0;
        });
        request.Detail(detail: "Use: puck measure request --name <question> --before-commit <revision> --after-commit <revision> [--figures gpu-passes|bake] [--metric <JSON-pointer>...] --decides <criterion> -- <command>\nA commit side freezes its entire tree and build. An artifact side requires --before-input-tree or --after-input-tree to declare the worlds and plan inputs it pairs with; git input trees copy tracked and nonignored untracked files as they are on disk. Standalone trees copy their contents. Commands use repository-relative input paths and run inside each side's frozen tree, independently of later edits or checkout removal. Pass --figures gpu-passes (for benchmark or windowed bench frames; adds --all-gpu-passes when bench frames names no passes), --figures bake (for bench startup --bake: cold-bake time, every stage wall, managed allocation and held bytes), explicit --metric pointers, or both. Replication is the run's paired ABAB rounds alone: a bench command's own sample count (--samples for bench startup and bench frames, --repeats for bench world) must be 1 or absent, and an absent one is frozen as 1. Requests contain no timing claim.");
        var list = new Command(description: "List pending, withdrawn, failed and answered timing questions, their criteria and answer files.", name: "list");

        list.SetAction(action: async (_, token) => {
            var queue = await QueueAsync(checkout: RepositoryPaths.RequireRoot(), token: token).ConfigureAwait(continueOnCapturedContext: false);

            // What a window drained from here would stamp each sample with, besides its frozen build and its own load.
            Console.WriteLine(value: $"measure: provenance here: cli={Puck.Hosting.BuildStamp.Running} checkout={(Puck.Hosting.CheckoutPosition.OfWorkingDirectory?.ToString() ?? "none")} machine={Puck.Hosting.ReadingProvenance.ThisMachine}");
            foreach (var (_, item) in ReadQueue(queue: queue)) {
                var state = ((item.Withdrawn is not null) ? "withdrawn" : ((item.Failure is not null) ? "failed" : ((item.Report is null) ? "pending" : "answered")));

                Console.WriteLine(value: $"{item.Id} {state} {item.Name}: {item.Decides}; before build={StampOf(side: item.Before)} after build={StampOf(side: item.After)}{((item.Report is null) ? "" : $"; {Usable(report: item.Report)}; {item.Report}")}{((item.Failure is null) ? "" : $"; {item.Failure}")}{((item.Withdrawn is null) ? "" : $"; withdrawn: {item.Withdrawn}")}");
            }
            if (MeasureExperiment.CountQueued(queue: queue) is var experiments and > 0) {
                Console.WriteLine(value: $"measure: {experiments} factorial experiment(s) in queue; run 'puck measure experiment list' to inspect.");
            }
            return 0;
        });
        var withdrawn = new Argument<string>(name: "request") { Description = "The pending or failed request's ID." };
        var reason = new Option<string>("--reason") { Description = "Why the question is withdrawn; recorded in the request and shown by list.", Required = true };
        var withdraw = new Command(description: "Take back a request that is no longer wanted: it is never drained again, and its frozen builds are deleted.", name: "withdraw") { withdrawn, reason };

        withdraw.SetAction(action: async (parse, token) => {
            var queue = await QueueAsync(checkout: RepositoryPaths.RequireRoot(), token: token).ConfigureAwait(continueOnCapturedContext: false);
            var why = parse.GetValue(option: reason);

            if (string.IsNullOrWhiteSpace(value: why)) { return CliExit.Refuse(verb: "measure withdraw", what: "--reason", why: "must be nonempty."); }
            Directory.CreateDirectory(path: queue);
            // A drain rewrites request.json from its own snapshot; holding the runner's guard keeps the two writers apart.
            using var runner = FileLock.TryAcquire(path: Path.Combine(path1: queue, path2: "run.guard"));

            if (runner is null) { return CliExit.Refuse(verb: "measure withdraw", what: "queue", why: "a measurement window is draining it; withdraw after it closes."); }
            var id = parse.GetValue(argument: withdrawn)!;
            var rows = ReadQueue(queue: queue).Where(predicate: row => (row.Item.Id == id)).ToArray();

            if (rows.Length == 0) { return CliExit.Refuse(verb: "measure withdraw", what: "request", why: $"no request {id}."); }
            var (path, item) = rows[0];

            if (item.Report is not null) { return CliExit.Refuse(verb: "measure withdraw", what: "request", why: "it is already answered."); }
            if (item.Withdrawn is not null) { return CliExit.Refuse(verb: "measure withdraw", what: "request", why: $"it is already withdrawn: {item.Withdrawn}"); }
            Write(path, item with { Withdrawn = why }, MeasureJsonContext.Default.MeasurementRequest);
            // The frozen builds are about a gigabyte a side and nothing runs them again; answers/ keeps any partial evidence.
            foreach (var side in new[] { "before", "after" }) {
                var frozen = Path.Combine(path1: Path.GetDirectoryName(path: path)!, path2: side);

                if (Directory.Exists(path: frozen)) {
                    try { Directory.Delete(path: frozen, recursive: true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(value: $"measure: could not delete {PuckPaths.Normalize(path: frozen)}: {error.Message}"); }
                }
            }
            Console.WriteLine(value: $"measure: withdrew {item.Id} {item.Name}: {why}");
            return 0;
        });
        withdraw.Detail(detail: "Use: puck measure withdraw <request-id> --reason <text>\nRecords the reason in the request, so list shows it as withdrawn and no drain, named or unfiltered, picks it up again; deletes its frozen before and after directories (answers/ is kept). Refuses an answered request, and refuses while a window is draining the queue.");
        var repeats = CliOptions.Count(defaultValue: 5, description: $"Number of paired A/B rounds per request ({MinimumPairs}..100, default 5), run ABAB; an answer needs {MinimumPairs} usable pairs, since a lone pair is no comparison.", maximum: 100, minimum: MinimumPairs, name: "--repeats");
        var wait = CliOptions.Count(name: "--wait", description: "Total seconds to acquire the priority quiet window (default 600).", minimum: 0, defaultValue: 600);
        var settle = CliOptions.Count(name: "--settle", description: "Idle seconds before measurement (default 30); zero explicitly skips settling.", minimum: 0, defaultValue: 30);
        var timeout = CliOptions.Count(defaultValue: 600, description: "Bound per command sample, including shutdown (1..7200, default 600).", maximum: 7200, minimum: 1, name: "--timeout-seconds");
        var window = CliOptions.Count(defaultValue: 600, description: "Window deadline in seconds, including acquisition and settling (1..7200, default 600). Stops the active sample and leaves incomplete requests pending.", maximum: 7200, minimum: 1, name: "--window-seconds");
        var holder = new Option<string>("--holder") { DefaultValueFactory = _ => "measure", Description = "Quiet lease holder/lane (default measure)." };
        var confidence = CliOptions.Amount(defaultValue: JointComparisonOptions.DefaultConfidence, description: $"Confidence level for per-figure intervals and the joint verdict, strictly between 0 and 1 (default {JointComparisonOptions.DefaultConfidence}).", maximum: 1.0, minimum: 0.0, name: "--confidence");
        var shrinkage = CliOptions.Amount(defaultValue: JointComparisonOptions.DefaultShrinkage, description: $"Diagonal covariance shrinkage intensity in 0..1 for the regularized Hotelling test (0 unregularized, 1 diagonal; default {JointComparisonOptions.DefaultShrinkage}).", maximum: 1.0, minimum: 0.0, name: "--shrinkage");
        var resamples = CliOptions.Count(defaultValue: JointComparisonOptions.DefaultResamples, description: $"Bootstrap and null-calibration resamples (100..100000, default {JointComparisonOptions.DefaultResamples}).", maximum: 100000, minimum: 100, name: "--resamples");
        var blockLength = CliOptions.Count(defaultValue: JointComparisonOptions.DefaultBlockLength, description: $"Circular block bootstrap length and batch size in units (1 paired, >1 serially correlated blocks; 1..100, default {JointComparisonOptions.DefaultBlockLength}).", maximum: 100, minimum: 1, name: "--block-length");
        var unit = new Option<string>("--unit") { DefaultValueFactory = _ => "run", Description = "Resampling unit: run (each alternating AB pair, default) or chapter (each paired chapter/stop across usable pairs)." };
        var resampleSeed = CliOptions.Count(defaultValue: JointComparisonOptions.DefaultSeed, description: $"Seed for the Pcg32XshRr resampling streams (default {JointComparisonOptions.DefaultSeed}).", minimum: 0UL, name: "--resample-seed");
        var ids = new Argument<string[]>(name: "requests") { Arity = ArgumentArity.ZeroOrMore, Description = "Pending request IDs; omitted drains the pending snapshot in arrival order." };
        var run = new Command(description: "Drain queued questions in one bounded quiet window; report a joint Hotelling verdict, per-figure resampled intervals, medians and IQR.", name: "run") { repeats, wait, settle, timeout, window, holder, confidence, shrinkage, resamples, blockLength, unit, resampleSeed, ids };

        run.SetAction(action: async (parse, token) => {
            var rounds = parse.GetValue(option: repeats);
            var waiting = parse.GetValue(option: wait);
            var settling = parse.GetValue(option: settle);
            var bound = parse.GetValue(option: timeout);
            var budget = parse.GetValue(option: window);
            var confidenceValue = (parse.GetValue(option: confidence) ?? JointComparisonOptions.DefaultConfidence);
            var shrinkageValue = (parse.GetValue(option: shrinkage) ?? JointComparisonOptions.DefaultShrinkage);
            var resampleCount = parse.GetValue(option: resamples);
            var block = parse.GetValue(option: blockLength);
            var seedValue = parse.GetValue(option: resampleSeed);

            if ((rounds is < MinimumPairs or > 100) || (waiting < 0) || (settling < 0) || (bound is < 1 or > 7200) || (budget is < 1 or > 7200)) {
                return CliExit.Refuse(verb: "measure run", what: "limits", why: $"repeats must be {MinimumPairs}..100, wait/settle nonnegative, timeout/window 1..7200 seconds.");
            }
            if (!TryParseStatisticalOptions(verb: "measure run", confidence: confidenceValue, shrinkage: shrinkageValue, resamples: resampleCount, blockLength: block, unitToken: (parse.GetValue(option: unit) ?? "run"), seed: seedValue, options: out var analysis, refusalExitCode: out var refusal)) {
                return refusal;
            }
            var checkout = RepositoryPaths.RequireRoot();
            var queue = await QueueAsync(checkout: checkout, token: token).ConfigureAwait(continueOnCapturedContext: false);

            Directory.CreateDirectory(path: queue);
            using var runner = FileLock.TryAcquire(path: Path.Combine(path1: queue, path2: "run.guard"));

            if (runner is null) { return CliExit.Refuse(verb: "measure run", what: "queue", why: "another measurement window is already draining it."); }
            var selected = (parse.GetValue(argument: ids) ?? []);
            var pending = ReadQueue(queue: queue).Where(predicate: row => ((row.Item.Report is null) && (row.Item.Withdrawn is null) && ((selected.Length == 0)
                ? (row.Item.Failure is null) : selected.Contains(row.Item.Id, StringComparer.Ordinal))))
                .Select(selector: row => (row.Path, Item: row.Item with { Failure = null })).ToArray();

            if (selected.Any(predicate: id => !pending.Any(predicate: row => (row.Item.Id == id)))) { return CliExit.Refuse(verb: "measure run", what: "requests", why: "an ID is missing, withdrawn or already answered."); }
            if (pending.Length == 0) { Console.WriteLine(value: "measure: no pending questions."); return 0; }
            foreach (var line in MeasureEstimate.Lines(pending: pending.Select(selector: row => row.Item).ToArray(), rounds: rounds, timeoutSeconds: bound, settleSeconds: settling, windowSeconds: budget, history: MeasureEstimate.History(queue: queue))) { Console.WriteLine(value: line); }
            using var deadline = new OperationDeadline(TimeSpan.FromSeconds(seconds: budget), clock, token);

            try {
                var (quiet, quietRefusal) = await AcquireQuietWindowAsync(verb: "measure run", checkout: checkout, holder: parse.GetValue(option: holder)!, waitSeconds: waiting, settleSeconds: settling, clock: clock, settleWait: settleWait, deadline: deadline, token: token).ConfigureAwait(continueOnCapturedContext: false);

                if (quietRefusal is { } exit) { return exit; }
                using (quiet!) {
                    return await DrainAsync(pending: pending, rounds: rounds, sampleAsync: (item, side, round, directory, cancellation) => SampleAsync(directory: directory, item: item, round: round, side: side, timeout: bound, token: cancellation), token: token, windowDeadline: deadline, clock: clock, analysis: analysis).ConfigureAwait(continueOnCapturedContext: false);
                }
            } catch (OperationCanceledException) when (deadline.IsExpired && !token.IsCancellationRequested) {
                return CliExit.Success;
            } finally {
                // The quiet hold is disposed before announcing what the next window can pick up.
                if (deadline.IsExpired) { Console.WriteLine(value: "measure: window deadline reached; quiet priority released."); }
                var left = ReadQueue(queue: queue).Where(row => pending.Any(p => p.Item.Id == row.Item.Id) && row.Item.Report is null && row.Item.Failure is null).ToArray();
                Console.WriteLine(value: $"measure: {left.Length} request(s) left pending.");
                foreach (var (_, item) in left) { Console.WriteLine(value: $"measure: pending {item.Id} {item.Name}"); }
            }
        });
        run.Detail(detail: "Use: puck measure run [request-ids...] [--window-seconds 600] [--repeats 5] [--wait 600] [--settle 30] [--confidence 0.95] [--shrinkage 0.5] [--resamples 2000] [--block-length 1] [--unit run|chapter] [--resample-seed 1]\nPrints an estimate of the drain's sampling time before it takes the lease (from the wall time earlier samples of the same command recorded; a command with none shows its --timeout-seconds ceiling), and each completed pair's wall time as it finishes. Takes one priority quiet lease for the pending snapshot. The window deadline includes acquisition and settling; expiry stops the active sample through process cleanup, releases quiet priority and lists pending requests. Incomplete requests stay pending with partial evidence retained for inspection; the next window retries them from the first pair. Each request runs before, after in repeated pairs. Failed commands or missing/nonfinite metrics mark that request failed and continue the queue; partial evidence stays. Explicitly name failed IDs to retry unchanged frozen inputs into a new answer directory; an unselected drain skips failures. Re-file to correct inputs. Each sample is stamped with its provenance: its frozen build, the CPU every process outside the sample's own tree used across it, and the settled ends and device its command's report states. A pair with a partial side (foreign load past the limit or unknown, or not settled at both ends) is excluded and named; a pair whose sides differ in anything but the build (machine, device, checkout) fails the request; an answer needs at least two usable pairs, and the regularized Hotelling joint verdict needs at least three effective units (more than the varying figures when --shrinkage is 0), saying so rather than guessing when fewer are usable. Reports record raw samples with their provenance, excluded pairs, per-figure medians, IQR and paired or circular-block bootstrap intervals over runs or chapters, and the joint Hotelling verdict naming which figures carry a detected change. This is the one comparison of timings; puck benchmark compare and --against compare counts only. --decides remains a human criterion.");
        var experiment = MeasureExperiment.Create(clock: clock, settleWait: settleWait);

        return new Command(description: "Queue frozen before/after timing questions and factorial experiments and answer them in a priority quiet window.", name: "measure") { request, list, withdraw, run, experiment };
    }
    /// <summary>The fewest usable pairs an answer is drawn from: one pair is no comparison, since its difference carries
    /// no spread to judge it by.</summary>
    public const int MinimumPairs = 2;

    // One request owns its failure boundary: only a complete set of paired samples can publish an answer, drawn from the
    // pairs whose provenance is usable and alike in everything but the build under test.
    public static async Task<int> DrainAsync(IEnumerable<(string Path, MeasurementRequest Item)> pending, int rounds,
        Func<MeasurementRequest, string, int, string, CancellationToken, Task<MeasurementSample>> sampleAsync, CancellationToken token, OperationDeadline windowDeadline, TimeProvider? clock = null, MeasurementAnalysisOptions? analysis = null) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: rounds, other: MinimumPairs);
        var failed = false;
        var analysisOptions = (analysis ?? MeasurementAnalysisOptions.Default);

        clock ??= TimeProvider.System;

        foreach (var (path, item) in pending) {
            token.ThrowIfCancellationRequested();
            if (windowDeadline.IsExpired) { break; }
            var directory = Path.Combine(path1: Path.GetDirectoryName(path: path)!, path2: "answers", path3: Guid.NewGuid().ToString(format: "N"));

            Directory.CreateDirectory(path: directory);
            var samples = new List<MeasurementSample>();
            var excluded = new List<string>();
            var excludedRounds = new HashSet<int>();
            var report = Path.Combine(path1: directory, path2: "report.json");

            try {
                for (var round = 0; (round < rounds); round++) {
                    foreach (var side in new[] { "before", "after" }) {
                        windowDeadline.Token.ThrowIfCancellationRequested();
                        var started = clock.GetTimestamp();
                        var sample = await sampleAsync(item, side, round, directory, windowDeadline.Token).ConfigureAwait(continueOnCapturedContext: false);

                        samples.Add(item: sample with { WallSeconds = clock.GetElapsedTime(startingTimestamp: started).TotalSeconds });
                        Write(report, new MeasurementReport(item, rounds, samples.ToArray(), [], PairWallSeconds: PairWalls(samples: samples), Excluded: [.. excluded]), MeasureJsonContext.Default.MeasurementReport);
                    }
                    var pairs = PairWalls(samples: samples);

                    Console.WriteLine(value: MeasureEstimate.PairLine(item.Name, round, rounds, pairs, samples[^2].WallSeconds, samples[^1].WallSeconds));
                    if (PairPartial(before: samples[^2], after: samples[^1]) is { } partial) {
                        excluded.Add(item: $"pair #{(round + 1)}: {partial}");
                        _ = excludedRounds.Add(item: round);
                        Console.WriteLine(value: $"measure: {item.Name} pair #{(round + 1)}: {Puck.Hosting.ReadingProvenance.PartialMark}, excluded from the answer: {partial}");
                    }
                }
                windowDeadline.Token.ThrowIfCancellationRequested();
                var usable = samples.Where(predicate: sample => !excludedRounds.Contains(item: sample.Round)).ToArray();

                if ((usable.Length / 2) < MinimumPairs) {
                    throw new InvalidDataException(message: $"only {(usable.Length / 2)} of {rounds} pairs were usable, and an answer needs {MinimumPairs}: {string.Join(separator: " | ", values: excluded)}");
                }
                var (summaries, joint) = Analyze(request: item, usableSamples: usable, options: analysisOptions);

                Write(report, new MeasurementReport(item, rounds, samples.ToArray(), summaries, PairWallSeconds: PairWalls(samples: samples), Excluded: [.. excluded], Joint: joint), MeasureJsonContext.Default.MeasurementReport);
                foreach (var line in FormatVerdictLines(name: item.Name, rounds: rounds, summaries: summaries, joint: joint)) { Console.WriteLine(value: line); }
                Write(path, item with { Report = PuckPaths.Normalize(path: report) }, MeasureJsonContext.Default.MeasurementRequest);
                Console.WriteLine(value: $"measure: answered {item.Id}; {item.Decides}; report {PuckPaths.Normalize(path: report)}");
            } catch (OperationCanceledException) when (windowDeadline.IsExpired && !token.IsCancellationRequested) {
                Write(report, new MeasurementReport(item, rounds, samples.ToArray(), [], "Window deadline reached; request remains pending.", PairWalls(samples: samples), [.. excluded]), MeasureJsonContext.Default.MeasurementReport);
                Write(path, item, MeasureJsonContext.Default.MeasurementRequest);
                break;
            } catch (Exception error) when ((error is InvalidDataException or InvalidOperationException or ArgumentException or IOException)) {
                failed = true;
                var reason = $"measure {item.Name} ({item.Id}): {error.Message}";

                Write(report, new MeasurementReport(item, rounds, samples.ToArray(), [], reason, PairWalls(samples: samples), [.. excluded]), MeasureJsonContext.Default.MeasurementReport);
                Write(path, item with { Failure = reason }, MeasureJsonContext.Default.MeasurementRequest);
                Console.Error.WriteLine(value: $"measure: failed {reason}; evidence {PuckPaths.Normalize(path: report)}");
            }
        }
        return (failed ? CliExit.Refused : CliExit.Success);
    }

    internal static bool TryParseStatisticalOptions(string verb, double confidence, double shrinkage, int resamples, int blockLength, string unitToken, ulong seed, out MeasurementAnalysisOptions options, out int refusalExitCode) {
        options = MeasurementAnalysisOptions.Default;
        refusalExitCode = CliExit.Success;
        if (!(confidence > 0.0) || !(confidence < 1.0) || !double.IsFinite(d: confidence) || !(shrinkage >= 0.0) || !(shrinkage <= 1.0) || !double.IsFinite(d: shrinkage)) {
            refusalExitCode = CliExit.Refuse(verb: verb, what: "statistics", why: "--confidence must lie strictly between 0 and 1, and --shrinkage in 0..1.");
            return false;
        }
        if ((resamples is < 100 or > 100000) || (blockLength is < 1 or > 100)) {
            refusalExitCode = CliExit.Refuse(verb: verb, what: "statistics", why: "--resamples must be 100..100000 and --block-length 1..100.");
            return false;
        }
        if (!MeasureFigures.TryParseUnit(token: unitToken, unit: out var parsedUnit)) {
            refusalExitCode = CliExit.Refuse(verb: verb, what: "--unit", why: "use 'run' or 'chapter'.");
            return false;
        }
        options = new MeasurementAnalysisOptions(
            Joint: new JointComparisonOptions(BlockLength: blockLength, Confidence: confidence, Resamples: resamples, Seed: seed, Shrinkage: shrinkage),
            Unit: parsedUnit
        );
        return true;
    }

    internal static async Task<(CliLease? Quiet, int? RefusalExitCode)> AcquireQuietWindowAsync(string verb, string checkout, string holder, int waitSeconds, int settleSeconds, TimeProvider clock, LeaseSettle settleWait, OperationDeadline deadline, CancellationToken token) {
        var leases = await CliLease.RootAsync(cancellationToken: token, checkout: checkout).ConfigureAwait(continueOnCapturedContext: false);
        var quiet = await CliLease.AcquireQuietAsync(leases, holder, TimeSpan.FromSeconds(seconds: waitSeconds), clock, checkout, deadline.Token, ProcessInspection.IsAncestor).ConfigureAwait(continueOnCapturedContext: false);

        if (settleSeconds > 0) {
            var settled = await settleWait(TimeSpan.FromSeconds(seconds: settleSeconds), TimeSpan.FromSeconds(value: (waitSeconds + ((double)settleSeconds))), Console.Error, deadline.Token).ConfigureAwait(continueOnCapturedContext: false);

            if (settled.Refusal is { } reason) {
                quiet.Dispose();
                return (null, CliExit.Refuse(verb: verb, what: "settle", why: reason));
            }
            quiet.RecordBaseline(baseline: settled.Baseline);
        }
        return (quiet, null);
    }

    internal static async Task<string> QueueAsync(string checkout, CancellationToken token) => Path.Combine(path1: Path.GetDirectoryName(path: await CliLease.RootAsync(cancellationToken: token, checkout: checkout).ConfigureAwait(continueOnCapturedContext: false))!, path2: "scratch/measure");
    private static IEnumerable<(string Path, MeasurementRequest Item)> ReadQueue(string queue) => (!Directory.Exists(path: queue) ? [] :
        Directory.EnumerateDirectories(path: queue).Select(selector: directory => Path.Combine(path1: directory, path2: "request.json")).Where(predicate: File.Exists)
            .Select(path => (Path: path, Item: (JsonSerializer.Deserialize(File.ReadAllText(path: path), MeasureJsonContext.Default.MeasurementRequest) ?? throw new InvalidDataException(message: $"Empty request: {path}"))))
            .OrderBy(row => row.Item.Created).ThenBy(row => row.Item.Id, StringComparer.Ordinal));
    internal static MeasurementSide Freeze(string checkout, string directory, string side, string? artifact, string? commit, string? inputTree, string? buildStoreRoot = null, string? optionPrefix = null) {
        var prefix = (optionPrefix ?? $"{side}-");
        var verb = ((prefix.Length == 0) ? "measure experiment request" : "measure request");

        if ((artifact is null) == (commit is null)) { throw new ArgumentException(message: $"Supply exactly one of --{prefix}world-artifact and --{prefix}commit."); }
        if ((commit is null) == (inputTree is null)) { throw new ArgumentException(message: $"An artifact side requires --{prefix}input-tree; a commit side uses that commit's tree."); }
        var tree = FreezeTree(checkout, Path.Combine(path1: directory, path2: side, path3: "tree"), commit, inputTree);

        if (commit is not null) {
            if (!CliGit.TryResolveCommit(repository: checkout, resolved: out var revision, revision: commit)) { throw new ArgumentException(message: $"No commit {commit}."); }
            var storePath = (buildStoreRoot ?? Path.Combine(path1: Path.GetDirectoryName(path: directory)!, path2: "build-store"));
            if (!WorldArtifactBuild.TryResolve(verb, tree, new WorldArtifactStore(root: storePath), null,
                directory, TimeSpan.FromMinutes(minutes: 30), out var built, out var error,
                leaseRoot: () => CliLease.RootAsync(checkout).GetAwaiter().GetResult(), spirv: true)) { throw new InvalidOperationException(message: error); }
            using (built) { return new(CopyBuild(built.Path, directory, side), tree, revision); }
        }
        // Retain a managed-store input against pruning while copying it.
        if (!WorldArtifactBuild.TryResolveNamed(artifact, verb, checkout, directory, TimeSpan.FromMinutes(minutes: 30), out var source, out var lease, out var refusal)) { throw new ArgumentException(message: refusal); }
        using (lease) { return new(CopyBuild(directory: directory, side: side, source: source), tree, null); }
    }

    public static string FreezeTree(string checkout, string target, string? commit, string? inputTree) {
        if ((commit is null) == (inputTree is null)) { throw new ArgumentException(message: "Supply one commit or input tree."); }
        if (commit is not null) {
            if (!CliGit.TryResolveCommit(repository: checkout, resolved: out var revision, revision: commit)) { throw new ArgumentException(message: $"No commit {commit}."); }
            using var export = RevisionExport.Create(checkout, revision, ["."]);

            CliFiles.CopyDirectory(export.Root, target);
        } else {
            var source = PuckPaths.Normalize(path: inputTree!);

            if (!Directory.Exists(path: source)) { throw new ArgumentException(message: $"Input tree {source} does not exist."); }
            if (CliGit.HasOwnGitEntry(repositoryRoot: source)) {
                if (!CliGit.TryListFiles(paths: out var paths, reason: out var reason, repository: source)) { throw new InvalidOperationException(message: $"Cannot freeze input tree {source}: {reason}"); }
                CliFiles.CopyDirectory(source, target, paths.Distinct(comparer: StringComparer.Ordinal).Select(selector: p => Path.Combine(path1: source, path2: p)).Where(predicate: File.Exists));
            } else {
                if (ConfinedDirectory.Contains(root: source, path: target)) { throw new ArgumentException(message: "A standalone input tree cannot contain its frozen destination."); }
                CliFiles.CopyDirectory(source, target);
            }
        }
        return PuckPaths.Normalize(path: Path.GetFullPath(path: target));
    }
    public static string[] FreezeCommand(string checkout, string[] arguments) {
        var frozen = new string[arguments.Length];

        for (var i = 0; (i < arguments.Length); i++) {
            var argument = arguments[i];

            // --setting carries a World console line rather than a repository path.
            if (((i > 0) && (arguments[i - 1] == "--setting")) || argument.StartsWith(value: "--setting=", comparisonType: StringComparison.Ordinal)) {
                frozen[i] = argument;
                continue;
            }
            var equals = (argument.StartsWith(comparisonType: StringComparison.Ordinal, value: "--") ? argument.IndexOf(value: '=') : -1);
            var value = ((equals >= 0) ? argument[(equals + 1)..] : argument);

            if (Path.IsPathRooted(path: value)) {
                if (!PuckPaths.IsWithin(path: value, root: checkout)) { throw new ArgumentException(message: $"Input {PuckPaths.Normalize(path: value)} is outside the requesting checkout; place inputs in the declared tree and use relative paths."); }
                value = Puck.Abstractions.PuckPaths.Relative(path: value, relativeTo: checkout);
            } else if (!value.StartsWith(comparisonType: StringComparison.Ordinal, value: "--") && !PuckPaths.IsWithin(checkout, Path.GetFullPath(basePath: checkout, path: value))) {
                throw new ArgumentException(message: $"Input {value} escapes the frozen input tree.");
            }
            frozen[i] = ((equals >= 0) ? (argument[..(equals + 1)] + value) : value);
        }
        return frozen;
    }

    private static string CopyBuild(string source, string directory, string side) {
        var target = Path.Combine(path1: directory, path2: side, path3: "build");

        CliFiles.CopyDirectory(Path.GetDirectoryName(path: Path.GetFullPath(path: source))!, target);
        return PuckPaths.Normalize(path: Path.Combine(path1: target, path2: Path.GetFileName(path: source)));
    }
    /// <summary>Gets the bench command's own replication option, which a measurement pins to one so the run's paired rounds are the only replication.</summary>
    /// <param name="arguments">The command after <c>--</c>.</param>
    /// <returns>The option name, or <see langword="null"/> for a command with none (sweep).</returns>
    private static string? InnerSampleOption(string[] arguments) => arguments switch {
        ["bench", "world", ..] => "--repeats",
        ["bench", "startup", ..] or ["bench", "frames", ..] => "--samples",
        _ => null,
    };
    /// <summary>Returns the command with its inner sample count made explicit: an absent count is appended as 1, because bench startup defaults to 3.</summary>
    /// <param name="arguments">The command after <c>--</c>.</param>
    /// <returns>The command, carrying its replication option set to 1 where it has one.</returns>
    /// <exception cref="ArgumentException">The command sets its replication option above 1, or to something other than a count.</exception>
    public static string[] PinInnerSamples(string[] arguments) {
        if (InnerSampleOption(arguments: arguments) is not { } option) { return arguments; }
        for (var index = 0; (index < arguments.Length); index++) {
            var token = arguments[index];
            var value = ((token == option) ? ((index + 1 < arguments.Length) ? arguments[index + 1] : "") : (token.StartsWith(comparisonType: StringComparison.Ordinal, value: (option + "=")) ? token[(option.Length + 1)..] : null));

            if (value is null) { continue; }
            if (!(int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) && (count == 1))) {
                throw new ArgumentException(message: $"{option} {value} replicates inside every pair, so the window pays it twice over. Replication is `puck measure run --repeats` (ABAB pairs); pass {option} 1 or omit it.");
            }
            return arguments;
        }
        return [.. arguments, option, "1"];
    }
    /// <summary>Sums each completed round's before and after wall seconds.</summary>
    /// <param name="samples">The samples taken so far, before then after for each round.</param>
    /// <returns>One total per round that has both sides.</returns>
    public static double[] PairWalls(IReadOnlyList<MeasurementSample> samples) => samples.GroupBy(keySelector: sample => sample.Round).Where(predicate: pair => (pair.Count() == 2)).OrderBy(keySelector: pair => pair.Key).Select(selector: pair => pair.Sum(selector: sample => sample.WallSeconds)).ToArray();
    internal static void ValidateCommand(string[] arguments) {
        if (!(arguments is ["bench", "world", ..] or ["bench", "startup", ..] or ["bench", "frames", ..] or ["benchmark", ..] or ["sweep", ..])) { throw new ArgumentException(message: "Measurement commands are bench world, bench startup, bench frames, benchmark or sweep (including headless frame-signal plans)."); }
        _ = PinInnerSamples(arguments: arguments);
        if (arguments.Any(predicate: static value => ((value is "--world-artifact" or "--output") || value.StartsWith(comparisonType: StringComparison.Ordinal, value: "--world-artifact=") || value.StartsWith(comparisonType: StringComparison.Ordinal, value: "--output=")))) {
            throw new ArgumentException(message: "The measurement runner supplies --world-artifact and --output.");
        }
        ValidateConsoleSettingTokens(arguments: arguments);
    }

    private static void ValidateConsoleSettingTokens(string[] arguments) {
        var lines = new List<string>();

        for (var i = 0; (i < arguments.Length); i++) {
            if (arguments[i] == "--setting") {
                if ((i + 1) >= arguments.Length) { throw new ArgumentException(message: "--setting requires a console command argument."); }
                lines.Add(item: arguments[++i]);
            } else if (arguments[i].StartsWith(value: "--setting=", comparisonType: StringComparison.Ordinal)) {
                lines.Add(item: arguments[i]["--setting=".Length..]);
            }
        }
        if (lines.Count > 0) {
            if (!MeasureExperiment.SupportsConsoleSettings(command: arguments)) {
                throw new ArgumentException(message: "--setting is supported only by benchmark and bench frames.");
            }
            _ = BenchmarkCommand.ValidateConsoleSettings(values: [.. lines]);
        }
    }

    private static async Task<MeasurementSample> SampleAsync(MeasurementRequest item, string side, int round, string directory, int timeout, CancellationToken token) {
        var output = Path.Combine(path1: directory, path2: $"{round:D3}-{side}");
        var frozen = ((side == "before") ? item.Before : item.After);
        var (readings, reportPath, provenance, chapters) = await ExecuteSampleAsync(
            name: item.Name,
            label: $"{side} #{(round + 1)}",
            command: item.Command,
            frozen: frozen,
            outputDirectory: output,
            metrics: item.Metrics,
            figures: item.Figures,
            timeout: timeout,
            token: token
        ).ConfigureAwait(continueOnCapturedContext: false);

        return new(side, round, readings, reportPath, Provenance: provenance.ToJson(), Chapters: chapters);
    }

    internal static async Task<(Dictionary<string, double> Readings, string ReportPath, Puck.Hosting.ReadingProvenance Provenance, MeasurementChapter[]? Chapters)> ExecuteSampleAsync(
        string name,
        string label,
        string[] command,
        MeasurementSide frozen,
        string outputDirectory,
        string[] metrics,
        string? figures,
        int timeout,
        CancellationToken token
    ) {
        Directory.CreateDirectory(path: outputDirectory);
        var cli = typeof(MeasureCommand).Assembly.Location;
        // The rest of the machine is read from outside the sample's own tree (this process and the command it starts).
        using var competition = new Puck.Cli.Host.HostCompetitionRecorder();
        var run = await CliProcess.RunCapturedAsync("dotnet", [cli, .. command, "--world-artifact", frozen.Artifact, "--output", outputDirectory], input: string.Empty,
            workingDirectory: frozen.Tree, timeout: TimeSpan.FromSeconds(seconds: timeout), cancellationToken: token, started: process => {
                ChildProcessJob.Assign(process: process);
                Console.Error.WriteLine(value: $"measure: {name} {label} process {process.Id}");
            }).ConfigureAwait(continueOnCapturedContext: false);
        var competing = competition.Finish();

        File.WriteAllText(Path.Combine(path1: outputDirectory, path2: "command.stdout.log"), run.Stdout);
        File.WriteAllText(Path.Combine(path1: outputDirectory, path2: "command.stderr.log"), run.Stderr);
        if ((run.ExitCode != 0) || run.TimedOut) { throw new InvalidOperationException(message: $"measure {name} {label}: command failed ({run.ExitCode}, timedOut={run.TimedOut}); {PuckPaths.Normalize(path: outputDirectory)}"); }
        var reports = Directory.GetFiles(path: outputDirectory, searchOption: SearchOption.AllDirectories, searchPattern: "report.json");

        if (reports.Length != 1) { throw new InvalidDataException(message: $"Expected one command report under {PuckPaths.Normalize(path: outputDirectory)}; found {reports.Length}."); }
        var text = File.ReadAllText(path: reports[0]);
        using var json = JsonDocument.Parse(text);
        var readings = metrics.ToDictionary(metric => metric, metric => ReadMetric(json.RootElement, metric), StringComparer.Ordinal);
        MeasurementChapter[]? chapters = null;

        if (figures is { } figureSet) {
            foreach (var (key, value) in MeasureFigures.Read(command: command, figures: figureSet, root: json.RootElement, chapters: out chapters)) {
                readings[key] = value;
            }
        }
        var provenance = SampleProvenance(competitors: competing.Top, load: competing.Load, report: System.Text.Json.Nodes.JsonNode.Parse(json: text), side: frozen);

        Console.WriteLine(value: $"measure: {name} {label} read {readings.Count} metric(s); provenance: {provenance}");
        return (readings, PuckPaths.Normalize(path: reports[0]), provenance, chapters);
    }

    /// <summary>Stamps one sample: the frozen build it ran (the commit a commit side was frozen from when the build, made
    /// outside any checkout, recorded none), the foreign load the runner read around it, and the settled ends and device
    /// the command's own report states (every <c>provenance</c> object in it; an unsettled one wins).</summary>
    /// <param name="side">The frozen side the sample ran.</param>
    /// <param name="load">The CPU other processes used across the sample.</param>
    /// <param name="report">The command's report.</param>
    /// <param name="competitors">The programs that used most CPU across the sample, named when its window was not quiet;
    /// <see langword="null"/> names none.</param>
    /// <returns>The provenance, stamped as a timing: usable only when the sample's whole window was quiet.</returns>
    public static Puck.Hosting.ReadingProvenance SampleProvenance(MeasurementSide side, Puck.Hosting.ForeignLoad load, System.Text.Json.Nodes.JsonNode? report, IReadOnlyList<HostCompetitor>? competitors = null) {
        var stated = new List<Puck.Hosting.ReadingProvenance>();
        var pending = new Stack<System.Text.Json.Nodes.JsonNode?>([report]);

        while (pending.TryPop(result: out var node)) {
            if (node is System.Text.Json.Nodes.JsonObject members) {
                foreach (var (key, value) in members) {
                    if ((key == "provenance") && (Puck.Hosting.ReadingProvenance.FromJson(json: value) is { } found)) { stated.Add(item: found); } else { pending.Push(item: value); }
                }
            } else if (node is System.Text.Json.Nodes.JsonArray items) {
                foreach (var value in items) { pending.Push(item: value); }
            }
        }

        var settled = (stated.FirstOrDefault(predicate: static each => !each.Settled.Settled) ?? stated.FirstOrDefault(predicate: static each => each.Settled.Applies))?.Settled ?? Puck.Hosting.SettledEnds.NotApplicable;
        var build = Puck.Hosting.BuildStamp.OfExecutable(entryAssembly: side.Artifact);
        var outer = Puck.Hosting.ReadingProvenance.Of(
            build: ((build.Known || (side.Revision is null)) ? build : new Puck.Hosting.BuildStamp(Revision: side.Revision, Tree: string.Empty)),
            competitors: competitors,
            device: stated.Select(selector: static each => each.Device).FirstOrDefault(predicate: static device => device is not null),
            load: load,
            settled: settled,
            timing: true
        );

        // One quiet verdict, not two: if the child instrument observed a non-quiet window (disturbed load or missing
        // reservation), never mask it with a quiet outer stamp.
        if ((outer.Quiet is { Quiet: true }) && (stated.FirstOrDefault(predicate: static each => (each.Quiet is { Quiet: false })) is { Quiet: { } childQuiet } child)) {
            return (outer with { Load = child.Load, Quiet = childQuiet });
        }
        return outer;
    }

    // A frozen side's build stamp: its own, or the commit it was frozen from when the build recorded none.
    internal static Puck.Hosting.BuildStamp StampOf(MeasurementSide side) => (Puck.Hosting.BuildStamp.OfExecutable(entryAssembly: side.Artifact) is { Known: true } built)
        ? built
        : new Puck.Hosting.BuildStamp(Revision: side.Revision, Tree: string.Empty);
    // How many of an answer's pairs it was drawn from.
    private static string Usable(string report) {
        try {
            var answer = JsonSerializer.Deserialize(File.ReadAllText(path: report), MeasureJsonContext.Default.MeasurementReport);

            if (answer is null) { return "answer unreadable"; }
            var usableText = $"{(answer.Repeats - (answer.Excluded?.Length ?? 0))} of {answer.Repeats} pairs usable";

            return ((answer.Joint is not { } joint) ? usableText : $"{usableText}; {VerdictTag(joint: joint)}");
        } catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) {
            return $"answer unreadable: {error.Message}";
        }
    }
    // Why a pair cannot stand in the answer, or null when both sides are usable. Two sides whose provenance differs in
    // anything but the build under test are two experiments, which refuses the whole request.
    private static string? PairPartial(MeasurementSample before, MeasurementSample after) {
        var a = Puck.Hosting.ReadingProvenance.FromJson(json: before.Provenance);
        var b = Puck.Hosting.ReadingProvenance.FromJson(json: after.Provenance);

        if ((a is null) || (b is null)) { return "a side carries no provenance"; }
        if (a.Differences(other: b).Where(predicate: static part => (part != "build")).ToArray() is { Length: > 0 } unlike) {
            throw new InvalidDataException(message: $"the before and after readings differ in {string.Join(separator: ", ", values: unlike)}, not only in the build under test: {a} against {b}");
        }

        var reasons = a.PartialReasons.Select(selector: static reason => $"before: {reason}").Concat(second: b.PartialReasons.Select(selector: static reason => $"after: {reason}")).ToArray();

        return ((reasons.Length == 0) ? null : string.Join(separator: "; ", values: reasons));
    }

    public static double ReadMetric(JsonElement root, string pointer) {
        var value = root;
        var resolved = pointer.StartsWith(value: '/');

        foreach (var part in pointer.Split('/').Skip(count: 1)) {
            var key = DocumentJsonPointer.Unescape(value: part);

            if ((value.ValueKind == JsonValueKind.Object) && value.TryGetProperty(propertyName: key, value: out var child)) { value = child; } else if ((value.ValueKind == JsonValueKind.Array) && int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && (index < value.GetArrayLength())) { value = value[index]; } else { resolved = false; break; }
        }
        if (resolved && TryNumber(number: out var result, value: value)) { return result; }
        var schema = (root.TryGetProperty(propertyName: "schema", value: out var format) ? format.GetString() : "unspecified");

        throw new InvalidDataException(message: $"Metric {pointer} is missing or not finite numeric data in report schema {schema}; available pointers: {string.Join(separator: ", ", values: NumericPointers(root))}.");
    }

    internal static bool TryNumber(JsonElement value, out double number) {
        number = double.NaN;
        return ((((value.ValueKind == JsonValueKind.Number) && value.TryGetDouble(value: out number)) ||
            ((value.ValueKind == JsonValueKind.String) && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))) && double.IsFinite(d: number));
    }
    private static IEnumerable<string> NumericPointers(JsonElement value, string path = "") {
        if (TryNumber(number: out _, value: value)) { yield return path; } else if (value.ValueKind == JsonValueKind.Object) {
            foreach (var field in value.EnumerateObject()) {
                foreach (var pointer in NumericPointers(field.Value, ((path + "/") + DocumentJsonPointer.Escape(value: field.Name)))) { yield return pointer; }
            }
        } else if (value.ValueKind == JsonValueKind.Array) {
            var index = 0;

            foreach (var child in value.EnumerateArray()) {
                foreach (var pointer in NumericPointers(child, ((path + "/") + index.ToString(provider: CultureInfo.InvariantCulture)))) { yield return pointer; }
                index++;
            }
        }
    }

    public static void ValidateMetric(string[] command, string pointer) {
        ValidateCommand(arguments: command);
        var parts = pointer.Split('/');

        if (command[0] == "bench") {
            var isBake = ((command[1] == "startup") && command.Contains("--bake", StringComparer.Ordinal));
            var startupMetric = (isBake ? "cold-bake" : "startup");
            // Dictionary keys are authored/runtime metric names. Derive numeric members from the report's serializer.
            var frameStops = Array.Empty<string>();
            var allGpuPasses = false;
            var report = BenchReport.Start("schema", new BenchBuild(Path: "", Identity: "", Version: ""), 1, new Dictionary<string, string>()) with {
                Metrics = ((command[1] == "frames") ? FrameBenchmarks.MetricSchema(arguments: command[2..], selectedStops: out frameStops, allGpuPasses: out allGpuPasses) :
                    new Dictionary<string, BenchMetric> { [((command[1] == "startup") ? startupMetric : "<name>")] = BenchMetric.Of(samples: [0], unit: "ms") }),
            };
            using var json = JsonDocument.Parse(report.ToJson());
            var available = NumericPointers(json.RootElement).Where(predicate: p => p.StartsWith(comparisonType: StringComparison.Ordinal, value: "/metrics/")).ToArray();
            var metricKey = ((parts.Length >= 3) ? DocumentJsonPointer.Unescape(value: parts[2]) : string.Empty);
            var suffix = ((parts.Length >= 4) ? string.Join(separator: '/', values: parts.Skip(count: 3).Select(selector: p => (int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out _) ? "0" : p))) : string.Empty);

            if ((command[1] == "frames") && allGpuPasses && (parts.Length >= 4) && (parts[0] == "") && (parts[1] == "metrics") &&
                frameStops.Any(predicate: stop => (metricKey.StartsWith(value: $"{stop}.gpu.", comparisonType: StringComparison.Ordinal) && (metricKey.Length > (stop.Length + 5)))) &&
                (suffix is "median" or "p10" or "p90" or "samples/0")) { return; }

            var canonicalKey = ((command[1] == "world") ? "<name>" : ((isBake && StartupBenchmarks.IsBakeMetricName(name: metricKey)) ? startupMetric : ((parts.Length >= 3) ? parts[2] : string.Empty)));
            var canonical = ((command[1] == "frames") ? pointer : ((parts.Length >= 4) ? $"/metrics/{canonicalKey}/{suffix}" : string.Empty));

            if ((parts.Length >= 4) && (parts[0] == "") && (parts[1] == "metrics") && (parts[2].Length > 0) &&
                ((command[1] != "startup") || (isBake ? StartupBenchmarks.IsBakeMetricName(name: metricKey) : (metricKey == startupMetric))) &&
                available.Contains(canonical, StringComparer.Ordinal)) { return; }
            throw new InvalidDataException(message: $"Metric {pointer} is not numeric data in report schema {BenchReport.SchemaName}; available pointers: {string.Join(", ", available)}.");
        }
        // A benchmark's metric names hold the chapter's slug, known only from the route's source, so the shape is judged here
        // and the name when the report is read, which names every pointer the report holds.
        if ((command[0] == "benchmark") && (parts is ["", "metrics", { Length: > 0 }, "median" or "p10" or "p90"])) { return; }
        if ((command[0] == "benchmark")) { throw new InvalidDataException(message: $"Metric {pointer} is not a benchmark metric: use /metrics/<backend>.<cold|warm|steady>.<chapter-slug>.<name>/median, such as /metrics/directx.cold.my-chapter.frames.interval.p99/median."); }
        if ((parts is ["", "signals", var index, "metrics", var key]) && int.TryParse(index, NumberStyles.None, CultureInfo.InvariantCulture, out _) && (key.Length > 0)) { return; }
        throw new InvalidDataException(message: $"Metric {pointer} is not a signal metric in report schema {Puck.Cli.Sweep.SweepReport.SchemaName}; available pointers: /signals/<index>/metrics/<name> (numeric readings from the plan).");
    }
    public static MeasurementMetric Summarize(string metric, double[] before, double[] after) {
        if ((before.Length == 0) || (before.Length != after.Length) || before.Concat(second: after).Any(predicate: value => !double.IsFinite(d: value))) { throw new ArgumentException(message: "Paired finite samples are required."); }
        return new(metric, Distribution(samples: before), Distribution(samples: after), Distribution(samples: before.Zip(resultSelector: (a, b) => (b - a), second: after).ToArray()));
    }

    /// <summary>Computes per-figure distributions, resampled bootstrap intervals and the regularized Hotelling joint
    /// verdict over usable alternating pairs (or aligned chapters/stops when <see cref="MeasurementUnit.Chapter"/> is
    /// selected).</summary>
    public static (MeasurementMetric[] Summaries, MeasurementJointVerdict Joint) Analyze(
        MeasurementRequest request,
        IReadOnlyList<MeasurementSample> usableSamples,
        MeasurementAnalysisOptions options
    ) {
        var pairs = usableSamples
            .GroupBy(keySelector: static sample => sample.Round)
            .OrderBy(keySelector: static group => group.Key)
            .Select(selector: static group => (
                Before: group.Single(predicate: static sample => (sample.Side == "before")),
                After: group.Single(predicate: static sample => (sample.Side == "after"))
            )).ToArray();

        if (pairs.Length < MinimumPairs) {
            throw new InvalidDataException(message: $"Only {pairs.Length} usable pair(s) were supplied, and an answer needs at least {MinimumPairs}.");
        }

        string[] figureNames;
        double[][] beforeVectors;
        double[][] afterVectors;
        string[]? unmatchedBefore = null;
        string[]? unmatchedAfter = null;

        if (options.Unit == MeasurementUnit.Chapter) {
            (figureNames, beforeVectors, afterVectors, unmatchedBefore, unmatchedAfter) = ExtractChapterUnits(pairs: pairs);
        } else {
            (figureNames, beforeVectors, afterVectors, unmatchedBefore, unmatchedAfter) = ExtractRunUnits(request: request, pairs: pairs);
        }

        var unitCount = beforeVectors.Length;
        var figureCount = figureNames.Length;
        var differences = new double[unitCount * figureCount];

        for (var u = 0; (u < unitCount); u++) {
            for (var j = 0; (j < figureCount); j++) {
                differences[(u * figureCount) + j] = (afterVectors[u][j] - beforeVectors[u][j]);
            }
        }

        var evaluated = JointComparison.Evaluate(differences: differences, figures: figureCount, options: options.Joint, units: unitCount);
        var summaries = new MeasurementMetric[figureCount];

        for (var j = 0; (j < figureCount); j++) {
            var beforeSeries = new double[unitCount];
            var afterSeries = new double[unitCount];

            for (var u = 0; (u < unitCount); u++) {
                beforeSeries[u] = beforeVectors[u][j];
                afterSeries[u] = afterVectors[u][j];
            }
            summaries[j] = SummarizeFigure(metric: figureNames[j], before: beforeSeries, after: afterSeries, figure: evaluated.PerFigure[j]);
        }

        var joint = ToJointVerdict(evaluated: evaluated, figureNames: figureNames, options: options, unmatchedBefore: unmatchedBefore, unmatchedAfter: unmatchedAfter);

        return (summaries, joint);
    }

    internal static MeasurementMetric SummarizeFigure(string metric, double[] before, double[] after, JointFigureSummary figure) =>
        Summarize(after: after, before: before, metric: metric) with {
            CarriesChange = figure.CarriesChange,
            Contribution = figure.Contribution,
            ExactShift = figure.ExactShift,
            IntervalExcludesZero = figure.IntervalExcludesZero,
            IntervalLower = figure.IntervalLower,
            IntervalUpper = figure.IntervalUpper,
            MeanDifference = figure.MeanDifference,
            StandardError = figure.StandardError,
            TStatistic = figure.TStatistic,
        };

    internal static MeasurementJointVerdict ToJointVerdict(
        JointComparisonResult evaluated,
        string[] figureNames,
        MeasurementAnalysisOptions options,
        string[]? unmatchedBefore = null,
        string[]? unmatchedAfter = null
    ) {
        var statusToken = evaluated.Status switch {
            JointComparisonStatus.Decided => "decided",
            JointComparisonStatus.InsufficientUnits => "insufficient-units",
            JointComparisonStatus.SingularCovariance => "singular-covariance",
            _ => "unknown",
        };
        var unitName = MeasureFigures.UnitToken(unit: options.Unit);
        var reason = evaluated.Status switch {
            JointComparisonStatus.InsufficientUnits => string.Create(CultureInfo.InvariantCulture,
                $"need at least {evaluated.RequiredUnits} usable {unitName} unit(s) for the joint verdict at shrinkage={options.Joint.Shrinkage:G4} and block={options.Joint.BlockLength} (have {evaluated.Units}, {evaluated.EffectiveUnits} effective)"),
            JointComparisonStatus.SingularCovariance => string.Create(CultureInfo.InvariantCulture,
                $"regularized covariance is singular at shrinkage={options.Joint.Shrinkage:G4}; raise --shrinkage or remove collinear metrics"),
            _ => (string?)null,
        };
        var carriers = evaluated.CarrierIndices.Select(selector: index => figureNames[index]).ToArray();

        return new MeasurementJointVerdict(
            Status: statusToken,
            Unit: unitName,
            Units: evaluated.Units,
            EffectiveUnits: evaluated.EffectiveUnits,
            RequiredUnits: evaluated.RequiredUnits,
            Figures: evaluated.Figures,
            VaryingFigures: evaluated.VaryingFigures,
            ExactShiftFigures: evaluated.ExactShiftFigures,
            Confidence: options.Joint.Confidence,
            Shrinkage: options.Joint.Shrinkage,
            Resamples: options.Joint.Resamples,
            BlockLength: options.Joint.BlockLength,
            Seed: options.Joint.Seed,
            Statistic: evaluated.Statistic,
            CriticalValue: evaluated.CriticalValue,
            PValue: evaluated.PValue,
            Changed: evaluated.Changed,
            Carriers: carriers,
            Reason: reason,
            UnmatchedBefore: ((unmatchedBefore is { Length: > 0 }) ? unmatchedBefore : null),
            UnmatchedAfter: ((unmatchedAfter is { Length: > 0 }) ? unmatchedAfter : null)
        );
    }

    private static (string[] Figures, double[][] Before, double[][] After, string[]? UnmatchedBefore, string[]? UnmatchedAfter) ExtractRunUnits(
        MeasurementRequest request,
        (MeasurementSample Before, MeasurementSample After)[] pairs
    ) {
        var names = new List<string>(collection: request.Metrics);
        var seen = new HashSet<string>(collection: request.Metrics, comparer: StringComparer.Ordinal);
        string[]? unmatchedBefore = null;
        string[]? unmatchedAfter = null;

        if (request.Figures is not null) {
            var allBefore = new HashSet<string>(comparer: StringComparer.Ordinal);
            var allAfter = new HashSet<string>(comparer: StringComparer.Ordinal);
            HashSet<string>? common = null;

            foreach (var (before, after) in pairs) {
                allBefore.UnionWith(other: before.Metrics.Keys);
                allAfter.UnionWith(other: after.Metrics.Keys);
                if (common is null) { common = new HashSet<string>(collection: before.Metrics.Keys, comparer: StringComparer.Ordinal); }
                else { common.IntersectWith(other: before.Metrics.Keys); }
                common.IntersectWith(other: after.Metrics.Keys);
            }
            common ??= [];
            foreach (var key in common.Order(comparer: StringComparer.Ordinal)) {
                if (seen.Add(item: key)) { names.Add(item: key); }
            }
            unmatchedBefore = allBefore.Where(predicate: key => !common.Contains(item: key)).Order(comparer: StringComparer.Ordinal).ToArray();
            unmatchedAfter = allAfter.Where(predicate: key => !common.Contains(item: key)).Order(comparer: StringComparer.Ordinal).ToArray();
        }
        if (names.Count == 0) {
            throw new InvalidDataException(message: "No common figures were present across every usable before and after sample.");
        }

        var beforeVectors = new double[pairs.Length][];
        var afterVectors = new double[pairs.Length][];

        for (var r = 0; (r < pairs.Length); r++) {
            beforeVectors[r] = names.Select(selector: name => pairs[r].Before.Metrics[name]).ToArray();
            afterVectors[r] = names.Select(selector: name => pairs[r].After.Metrics[name]).ToArray();
        }
        return ([.. names], beforeVectors, afterVectors, unmatchedBefore, unmatchedAfter);
    }

    private static (string[] Figures, double[][] Before, double[][] After, string[]? UnmatchedBefore, string[]? UnmatchedAfter) ExtractChapterUnits(
        (MeasurementSample Before, MeasurementSample After)[] pairs
    ) {
        if (pairs.Any(predicate: static pair => ((pair.Before.Chapters is null or { Length: 0 }) || (pair.After.Chapters is null or { Length: 0 })))) {
            throw new InvalidDataException(message: "--unit chapter requires a benchmark or multi-stop bench frames measurement with per-chapter figures (pass --figures gpu-passes).");
        }

        var chapterNames = pairs[0].Before.Chapters!.Select(selector: static chapter => chapter.Name).ToList();

        foreach (var (before, after) in pairs) {
            var beforeSet = before.Chapters!.Select(selector: static chapter => chapter.Name).ToHashSet(comparer: StringComparer.Ordinal);
            var afterSet = after.Chapters!.Select(selector: static chapter => chapter.Name).ToHashSet(comparer: StringComparer.Ordinal);

            chapterNames = chapterNames.Where(predicate: name => (beforeSet.Contains(item: name) && afterSet.Contains(item: name))).ToList();
        }
        if (chapterNames.Count == 0) {
            throw new InvalidDataException(message: "No common chapters were present across every usable before and after sample.");
        }

        var allBefore = new HashSet<string>(comparer: StringComparer.Ordinal);
        var allAfter = new HashSet<string>(comparer: StringComparer.Ordinal);
        HashSet<string>? commonMetrics = null;

        foreach (var (before, after) in pairs) {
            var beforeMap = before.Chapters!.ToDictionary(keySelector: static c => c.Name, elementSelector: static c => c.Metrics, comparer: StringComparer.Ordinal);
            var afterMap = after.Chapters!.ToDictionary(keySelector: static c => c.Name, elementSelector: static c => c.Metrics, comparer: StringComparer.Ordinal);

            foreach (var chapter in chapterNames) {
                allBefore.UnionWith(other: beforeMap[chapter].Keys);
                allAfter.UnionWith(other: afterMap[chapter].Keys);
                if (commonMetrics is null) { commonMetrics = new HashSet<string>(collection: beforeMap[chapter].Keys, comparer: StringComparer.Ordinal); }
                else { commonMetrics.IntersectWith(other: beforeMap[chapter].Keys); }
                commonMetrics.IntersectWith(other: afterMap[chapter].Keys);
            }
        }
        commonMetrics ??= [];
        var names = commonMetrics.Order(comparer: StringComparer.Ordinal).ToArray();

        if (names.Length == 0) {
            throw new InvalidDataException(message: "No common pass figures were present across every aligned chapter.");
        }

        var totalUnits = (pairs.Length * chapterNames.Count);
        var beforeVectors = new double[totalUnits][];
        var afterVectors = new double[totalUnits][];
        var index = 0;

        foreach (var (before, after) in pairs) {
            var beforeMap = before.Chapters!.ToDictionary(keySelector: static c => c.Name, elementSelector: static c => c.Metrics, comparer: StringComparer.Ordinal);
            var afterMap = after.Chapters!.ToDictionary(keySelector: static c => c.Name, elementSelector: static c => c.Metrics, comparer: StringComparer.Ordinal);

            foreach (var chapter in chapterNames) {
                beforeVectors[index] = names.Select(selector: name => beforeMap[chapter][name]).ToArray();
                afterVectors[index] = names.Select(selector: name => afterMap[chapter][name]).ToArray();
                index++;
            }
        }

        var unmatchedBefore = allBefore.Where(predicate: key => !commonMetrics.Contains(item: key)).Order(comparer: StringComparer.Ordinal).ToArray();
        var unmatchedAfter = allAfter.Where(predicate: key => !commonMetrics.Contains(item: key)).Order(comparer: StringComparer.Ordinal).ToArray();

        return (names, beforeVectors, afterVectors, unmatchedBefore, unmatchedAfter);
    }

    internal static string VerdictTag(MeasurementJointVerdict joint) => ((joint.Status != "decided")
        ? $"NO VERDICT ({joint.Status})"
        : (joint.Changed
            ? string.Create(CultureInfo.InvariantCulture, $"CHANGED (T2={joint.Statistic:G5}, p={joint.PValue:G4}, {joint.Carriers.Length} carrier(s))")
            : string.Create(CultureInfo.InvariantCulture, $"NO CHANGE (T2={joint.Statistic:G5}, p={joint.PValue:G4})")));

    internal static string FormatJointHeadline(string prefix, MeasurementMetric[] summaries, MeasurementJointVerdict joint) {
        if (joint.Status != "decided") {
            return $"{prefix}: NO VERDICT ({joint.Status}): {joint.Reason}";
        }
        var headline = string.Create(CultureInfo.InvariantCulture,
            $"{prefix}: {(joint.Changed ? "CHANGED" : "NO CHANGE")} (T2={joint.Statistic:G6}, critical={joint.CriticalValue:G6}, p={joint.PValue:G4}, confidence={joint.Confidence:G4}, shrinkage={joint.Shrinkage:G4}, resamples={joint.Resamples}, unit={joint.Unit}, block={joint.BlockLength}, {joint.EffectiveUnits} effective of {joint.Units} {joint.Unit} unit(s) over {joint.Figures} figure(s))");

        if (joint.Changed && (joint.Carriers.Length > 0)) {
            var byName = summaries.ToDictionary(keySelector: static m => m.Metric, comparer: StringComparer.Ordinal);
            var details = joint.Carriers.Select(selector: carrier => {
                var metric = byName[carrier];
                var share = ((metric.ExactShift || !(joint.Statistic > 0.0) || (metric.Contribution is not { } contrib))
                    ? (metric.ExactShift ? "exact" : "—")
                    : string.Create(CultureInfo.InvariantCulture, $"{(100.0 * contrib / joint.Statistic):F0}%"));

                return string.Create(CultureInfo.InvariantCulture, $"{carrier} mean={metric.MeanDifference:+G5;-G5;0} CI=[{metric.IntervalLower:G5}, {metric.IntervalUpper:G5}] ({share})");
            });

            headline += $"; carried by: {string.Join(separator: "; ", values: details)}";
        }
        return headline;
    }

    private static IEnumerable<string> FormatVerdictLines(string name, int rounds, MeasurementMetric[] summaries, MeasurementJointVerdict joint) {
        yield return FormatJointHeadline(prefix: $"measure {name} joint", summaries: summaries, joint: joint);
        if (joint.UnmatchedBefore is { Length: > 0 }) { yield return $"measure {name} unmatched before-only figures (excluded from joint vector): {string.Join(separator: ", ", values: joint.UnmatchedBefore)}"; }
        if (joint.UnmatchedAfter is { Length: > 0 }) { yield return $"measure {name} unmatched after-only figures (excluded from joint vector): {string.Join(separator: ", ", values: joint.UnmatchedAfter)}"; }
        foreach (var metric in summaries) {
            var interval = ((metric.IntervalLower is { } lo) && (metric.IntervalUpper is { } hi) && (metric.MeanDifference is { } mean))
                ? string.Create(CultureInfo.InvariantCulture, $"; mean diff={mean:+G6;-G6;0} {joint.Confidence:P0} CI=[{lo:G6}, {hi:G6}]{(metric.CarriesChange ? " [carries]" : string.Empty)}")
                : string.Empty;

            var scope = ((joint.Unit == "run")
                ? $"{metric.Difference.Count} of {rounds} pairs"
                : $"{metric.Difference.Count} chapter unit(s) across {rounds} pair(s)");

            yield return string.Create(CultureInfo.InvariantCulture, $"measure {name} {metric.Metric}: before median={metric.Before.Median:G6} IQR={metric.Before.Iqr:G6}; after median={metric.After.Median:G6} IQR={metric.After.Iqr:G6}; paired difference median={metric.Difference.Median:G6} IQR={metric.Difference.Iqr:G6} range=[{metric.Difference.Minimum:G6}, {metric.Difference.Maximum:G6}] over {scope}{interval}");
        }
    }

    private static MeasurementDistribution Distribution(double[] samples) {
        var ordered = samples.Order().ToArray();

        double Quantile(double fraction) => OrderStatistics.Quantile(ascending: ordered, fraction: fraction);
        return new(Quantile(fraction: .5), (Quantile(fraction: .75) - Quantile(fraction: .25)), ordered[0], ordered[^1], ordered.Length);
    }
    internal static void Write<T>(string path, T item, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) {
        Puck.Confinement.AtomicFile.WriteAllText(path: path, contents: (JsonSerializer.Serialize(jsonTypeInfo: type, value: item) + "\n"));
    }
}
public sealed record MeasurementSide(string Artifact, string Tree, string? Revision);
public sealed record MeasurementChapter(string Name, Dictionary<string, double> Metrics);
public sealed record MeasurementRequest(string Id, string Name, string Checkout, DateTimeOffset Created, MeasurementSide Before, MeasurementSide After, string[] Command, string[] Metrics, string Decides, string? Report, string? Failure = null, string? Withdrawn = null, string? Figures = null);
public sealed record MeasurementSample(string Side, int Round, Dictionary<string, double> Metrics, string SourceReport, double WallSeconds = 0, System.Text.Json.Nodes.JsonObject? Provenance = null, MeasurementChapter[]? Chapters = null);
public sealed record MeasurementDistribution(double Median, double Iqr, double Minimum = double.NaN, double Maximum = double.NaN, int Count = 0);
public sealed record MeasurementMetric(
    string Metric,
    MeasurementDistribution Before,
    MeasurementDistribution After,
    MeasurementDistribution Difference,
    double? MeanDifference = null,
    double? StandardError = null,
    double? IntervalLower = null,
    double? IntervalUpper = null,
    double? TStatistic = null,
    double? Contribution = null,
    bool ExactShift = false,
    bool IntervalExcludesZero = false,
    bool CarriesChange = false
);
public sealed record MeasurementJointVerdict(
    string Status,
    string Unit,
    int Units,
    int EffectiveUnits,
    int RequiredUnits,
    int Figures,
    int VaryingFigures,
    int ExactShiftFigures,
    double Confidence,
    double Shrinkage,
    int Resamples,
    int BlockLength,
    ulong Seed,
    double Statistic,
    double CriticalValue,
    double PValue,
    bool Changed,
    string[] Carriers,
    string? Reason = null,
    string[]? UnmatchedBefore = null,
    string[]? UnmatchedAfter = null
);
public sealed record MeasurementReport(MeasurementRequest Request, int Repeats, MeasurementSample[] Samples, MeasurementMetric[] Metrics, string? Failure = null, double[]? PairWallSeconds = null, string[]? Excluded = null, MeasurementJointVerdict? Joint = null);

[JsonSerializable(typeof(MeasurementRequest))]
[JsonSerializable(typeof(MeasurementReport))]
[JsonSerializable(typeof(ExperimentRequest))]
[JsonSerializable(typeof(ExperimentReport))]
[JsonSourceGenerationOptions(WriteIndented = true, NewLine = "\n")]
internal sealed partial class MeasureJsonContext : JsonSerializerContext;
