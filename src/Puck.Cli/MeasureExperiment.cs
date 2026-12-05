using System.CommandLine;
using System.CommandLine.Parsing;
using System.Globalization;
using System.Text.Json;
using Puck.Abstractions;
using Puck.Cli.Bench;
using Puck.Hosting;
using Puck.Maths;

namespace Puck.Cli;

/// <summary>
/// Designed-experiments mode (<c>puck measure experiment</c>): freezes one build plus named two-level factors
/// (<c>--factor</c>, applied via <c>--setting</c> console lines or CLI flags), lays them out as a full or
/// fractional-factorial <c>2^(k-p)</c> design via <see cref="FractionalFactorial"/>, executes randomized replicate
/// blocks in one priority quiet window, excludes any replicate block with a partial run whole so orthogonality and
/// balance stay intact, and reports each estimable effect's alias chain, joint Hotelling verdict, carriers and
/// per-figure bootstrap intervals.
/// </summary>
public static class MeasureExperiment {
    /// <summary>The fewest replicate blocks a run-unit experiment requires so effects carry spread across blocks.</summary>
    public const int MinimumRunReplicates = 2;

    /// <summary>The default replicate block count: three blocks give three independent contrast vectors per effect, the
    /// minimum for <see cref="JointComparison"/> to reach a verdict at run granularity.</summary>
    public const int DefaultReplicates = 3;

    /// <summary>Creates the <c>puck measure experiment</c> subcommand tree.</summary>
    public static Command Create(TimeProvider clock, LeaseSettle settleWait) {
        var name = new Option<string>("--name") { Description = "The factorial experiment's name.", Required = true };
        var artifact = new Option<string?>("--world-artifact") { Description = "Puck.World.dll to freeze; its entire output directory is copied into the experiment." };
        var commit = new Option<string?>("--commit") { Description = "Commit to export and freeze with the existing World build store instead of --world-artifact." };
        var inputTree = new Option<string?>("--input-tree") { Description = "Input tree paired with --world-artifact: worlds and plan inputs at their repository-relative paths. Copied when filed." };
        var factorsOption = new Option<string[]>("--factor") { Description = "Two-level factor <name>=<low>|<high> (repeatable). Each side is a console setting line (passed via --setting for benchmark or bench frames), CLI options starting with --, or empty for the baseline level.", Required = true };
        var fractionOption = CliOptions.Count(defaultValue: 0, description: "Fraction exponent p of a 2^(k-p) design (0 for full factorial, default 0). Uses standard minimum-aberration generators unless --generator names custom ones.", maximum: (FractionalFactorialDesign.MaxFactors - 1), minimum: 0, name: "--fraction");
        var generatorsOption = new Option<string[]>("--generator") { Description = "Explicit generator <generated>=<base1>*<base2>[*...] (repeatable, one per generated factor q..k-1). Overrides the standard catalog; refuses resolution below III." };
        var maxOrderOption = CliOptions.Count(defaultValue: 2, description: "Largest interaction order to estimate (1 for main effects only, 2 for main effects and two-factor interactions, default 2).", maximum: FractionalFactorialDesign.MaxFactors, minimum: 1, name: "--max-order");
        var metrics = new Option<string[]>("--metric") { Description = "Numeric JSON pointer in the command's report, repeatable (combine with or replace by --figures)." };
        var figures = new Option<string?>("--figures") { Description = $"Vector figure preset instead of or beside --metric: '{MeasureFigures.GpuPasses}' or '{MeasureFigures.Bake}'." };
        var decides = new Option<string>("--decides") { Description = "What result decides the experiment, including units and tolerance. Kept with the answer for the lead's judgement.", Required = true };
        var command = CliOptions.ForwardedCommand(description: "A puck bench world, bench startup, bench frames, benchmark or sweep command after -- (omit puck). Output, World artifact and each treatment run's factor arguments are supplied by the runner.");
        var request = new Command(description: "Freeze one build and queue a full or fractional-factorial experiment in the shared measurement queue.", name: "request") {
            name, artifact, commit, inputTree, factorsOption, fractionOption, generatorsOption, maxOrderOption, metrics, figures, decides, command,
        };

        request.SetAction(async (parse, token) => {
            var root = RepositoryPaths.RequireRoot();
            var queue = await MeasureCommand.QueueAsync(checkout: root, token: token).ConfigureAwait(continueOnCapturedContext: false);
            var experiments = ExperimentQueue(queue: queue);
            var arguments = parse.GetValue(argument: command)!;
            var figureSet = parse.GetValue(option: figures);
            var selected = (parse.GetValue(option: metrics) ?? []);
            var rawFactors = (parse.GetValue(option: factorsOption) ?? []);
            var fractionValue = parse.GetValue(option: fractionOption);
            var rawGenerators = (parse.GetValue(option: generatorsOption) ?? []);
            var maxOrder = parse.GetValue(option: maxOrderOption);

            if (string.IsNullOrWhiteSpace(value: parse.GetValue(option: name)) || string.IsNullOrWhiteSpace(value: parse.GetValue(option: decides))) {
                return CliExit.Refuse(verb: "measure experiment request", what: "question", why: "--name and --decides must be nonempty.");
            }
            if (((selected.Length == 0) && (figureSet is null)) || selected.Any(predicate: static metric => !metric.StartsWith(value: '/')) || (selected.Distinct(comparer: StringComparer.Ordinal).Count() != selected.Length)) {
                return CliExit.Refuse(verb: "measure experiment request", what: "--metric", why: "pass --figures (gpu-passes or bake) or distinct JSON pointers starting with /.");
            }

            MeasureCommand.ValidateCommand(arguments: arguments);
            arguments = MeasureFigures.NormalizeCommand(command: arguments, figures: figureSet);
            arguments = MeasureCommand.PinInnerSamples(arguments: arguments);

            var factors = ParseFactors(specs: rawFactors, baseCommand: arguments, checkout: root);
            var (design, resolvedFraction, generatorMasks) = BuildDesign(factors: factors, fraction: fractionValue, generatorSpecs: rawGenerators);
            var cappedOrder = Math.Min(val1: maxOrder, val2: factors.Length);

            arguments = MeasureCommand.FreezeCommand(checkout: root, arguments: arguments);

            // Validate every treatment run's expanded command and every selected metric before freezing the build.
            for (var treatment = 0; (treatment < design.RunCount); treatment++) {
                var expanded = ExpandCommand(baseCommand: arguments, factors: factors, design: design, treatment: treatment);

                MeasureCommand.ValidateCommand(arguments: expanded);
                MeasureFigures.Validate(command: expanded, figures: figureSet);
                foreach (var metric in selected) { MeasureCommand.ValidateMetric(command: expanded, pointer: metric); }
            }

            var id = Guid.NewGuid().ToString(format: "N");
            var directory = Path.Combine(path1: experiments, path2: id);

            Directory.CreateDirectory(path: directory);
            var buildStore = Path.Combine(path1: queue, path2: "build-store");
            var frozenBuild = MeasureCommand.Freeze(
                checkout: root,
                directory: directory,
                side: "build",
                artifact: parse.GetValue(option: artifact),
                commit: parse.GetValue(option: commit),
                inputTree: parse.GetValue(option: inputTree),
                buildStoreRoot: buildStore,
                optionPrefix: string.Empty
            );
            var item = new ExperimentRequest(
                Id: id,
                Name: parse.GetValue(option: name)!,
                Checkout: PuckPaths.Normalize(path: root),
                Created: clock.GetUtcNow(),
                Build: frozenBuild,
                Command: arguments,
                Factors: factors,
                Fraction: resolvedFraction,
                Generators: generatorMasks,
                MaxOrder: cappedOrder,
                Metrics: selected,
                Decides: parse.GetValue(option: decides)!,
                Report: null,
                Figures: figureSet
            );

            MeasureCommand.Write(Path.Combine(path1: directory, path2: "experiment.json"), item, MeasureJsonContext.Default.ExperimentRequest);
            Console.WriteLine(value: $"measure experiment: queued {id} {item.Name} ({DescribeDesign(design: design)}); frozen build and experiment at {PuckPaths.Normalize(path: directory)}");
            foreach (var effect in design.Effects(maxOrder: cappedOrder)) {
                Console.WriteLine(value: $"measure experiment:   effect {FormatEffectHeading(effect: effect, factors: factors)}");
            }
            return CliExit.Success;
        });
        request.Detail(detail: "Use: puck measure experiment request --name <name> --commit <rev> --factor <name>=<low>|<high> [--factor ...] [--fraction <p>] [--generator <gen>=<a*b>...] [--max-order 2] [--figures gpu-passes|bake] [--metric <JSON-pointer>...] --decides <criterion> -- <command>\nFreezes one build (--commit, or --world-artifact with --input-tree) and lays out named two-level factors as a 2^(k-p) full or fractional-factorial design (Puck.Maths.FractionalFactorial). Each factor side is either a console setting line (forwarded via --setting for benchmark or bench frames), explicit CLI tokens starting with -- (double-quoted when a value holds spaces), or empty for the baseline level. Standard minimum-aberration generators are chosen from --fraction, or explicit --generator specs override them; resolution below III is refused before freezing.");

        var list = new Command(description: "List queued, withdrawn, failed and answered factorial experiments, their designs and verdict summaries.", name: "list");

        list.SetAction(async (_, token) => {
            var queue = await MeasureCommand.QueueAsync(checkout: RepositoryPaths.RequireRoot(), token: token).ConfigureAwait(continueOnCapturedContext: false);

            Console.WriteLine(value: $"measure experiment: provenance here: cli={BuildStamp.Running} checkout={(CheckoutPosition.OfWorkingDirectory?.ToString() ?? "none")} machine={ReadingProvenance.ThisMachine}");
            foreach (var (_, item) in ReadQueue(experiments: ExperimentQueue(queue: queue))) {
                var state = ((item.Withdrawn is not null) ? "withdrawn" : ((item.Failure is not null) ? "failed" : ((item.Report is null) ? "pending" : "answered")));
                var design = ReconstructDesign(request: item);

                Console.WriteLine(value: $"{item.Id} {state} {item.Name} ({DescribeDesign(design: design)}): {item.Decides}; build={MeasureCommand.StampOf(side: item.Build)}{((item.Report is null) ? "" : $"; {SummarizeAnswer(reportPath: item.Report)}; {item.Report}")}{((item.Failure is null) ? "" : $"; {item.Failure}")}{((item.Withdrawn is null) ? "" : $"; withdrawn: {item.Withdrawn}")}");
            }
            return CliExit.Success;
        });

        var withdrawnId = new Argument<string>(name: "experiment") { Description = "The pending or failed experiment's ID." };
        var reasonOption = new Option<string>("--reason") { Description = "Why the experiment is withdrawn; recorded in the experiment and shown by list.", Required = true };
        var withdraw = new Command(description: "Take back a queued experiment that is no longer wanted and delete its frozen build.", name: "withdraw") { withdrawnId, reasonOption };

        withdraw.SetAction(async (parse, token) => {
            var queue = await MeasureCommand.QueueAsync(checkout: RepositoryPaths.RequireRoot(), token: token).ConfigureAwait(continueOnCapturedContext: false);
            var why = parse.GetValue(option: reasonOption);

            if (string.IsNullOrWhiteSpace(value: why)) { return CliExit.Refuse(verb: "measure experiment withdraw", what: "--reason", why: "must be nonempty."); }
            Directory.CreateDirectory(path: queue);
            using var runner = FileLock.TryAcquire(path: Path.Combine(path1: queue, path2: "run.guard"));

            if (runner is null) { return CliExit.Refuse(verb: "measure experiment withdraw", what: "queue", why: "a measurement window is draining the queue; withdraw after it closes."); }
            var id = parse.GetValue(argument: withdrawnId)!;
            var rows = ReadQueue(experiments: ExperimentQueue(queue: queue)).Where(predicate: row => (row.Item.Id == id)).ToArray();

            if (rows.Length == 0) { return CliExit.Refuse(verb: "measure experiment withdraw", what: "experiment", why: $"no experiment {id}."); }
            var (path, item) = rows[0];

            if (item.Report is not null) { return CliExit.Refuse(verb: "measure experiment withdraw", what: "experiment", why: "it is already answered."); }
            if (item.Withdrawn is not null) { return CliExit.Refuse(verb: "measure experiment withdraw", what: "experiment", why: $"it is already withdrawn: {item.Withdrawn}"); }
            MeasureCommand.Write(path, item with { Withdrawn = why }, MeasureJsonContext.Default.ExperimentRequest);
            var frozen = Path.Combine(path1: Path.GetDirectoryName(path: path)!, path2: "build");

            if (Directory.Exists(path: frozen)) {
                try { Directory.Delete(path: frozen, recursive: true); } catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(value: $"measure experiment: could not delete {PuckPaths.Normalize(path: frozen)}: {error.Message}"); }
            }
            Console.WriteLine(value: $"measure experiment: withdrew {item.Id} {item.Name}: {why}");
            return CliExit.Success;
        });
        withdraw.Detail(detail: "Use: puck measure experiment withdraw <experiment-id> --reason <text>\nRecords the reason in experiment.json, so list shows it as withdrawn and no drain picks it up again; deletes its frozen build directory (answers/ is kept). Refuses an answered experiment and refuses while a window is draining.");

        var repeats = CliOptions.Count(defaultValue: DefaultReplicates, description: $"Number of randomized replicate blocks per experiment (1..100, default {DefaultReplicates}; at least {MinimumRunReplicates} for --unit run).", maximum: 100, minimum: 1, name: "--repeats");
        var wait = CliOptions.Count(defaultValue: 600, description: "Total seconds to acquire the priority quiet window (default 600).", minimum: 0, name: "--wait");
        var settle = CliOptions.Count(defaultValue: 30, description: "Idle seconds before measurement (default 30); zero explicitly skips settling.", minimum: 0, name: "--settle");
        var timeout = CliOptions.Count(defaultValue: 600, description: "Bound per command run, including shutdown (1..7200, default 600).", maximum: 7200, minimum: 1, name: "--timeout-seconds");
        var window = CliOptions.Count(defaultValue: 600, description: "Window deadline in seconds, including acquisition and settling (1..7200, default 600). Stops the active run and leaves incomplete experiments pending.", maximum: 7200, minimum: 1, name: "--window-seconds");
        var holder = new Option<string>("--holder") { DefaultValueFactory = _ => "measure", Description = "Quiet lease holder/lane (default measure)." };
        var confidence = CliOptions.Amount(defaultValue: JointComparisonOptions.DefaultConfidence, description: $"Confidence level for per-figure intervals and each effect's joint verdict, strictly between 0 and 1 (default {JointComparisonOptions.DefaultConfidence}).", maximum: 1.0, minimum: 0.0, name: "--confidence");
        var shrinkage = CliOptions.Amount(defaultValue: JointComparisonOptions.DefaultShrinkage, description: $"Diagonal covariance shrinkage intensity in 0..1 for the regularized Hotelling test (0 unregularized, 1 diagonal; default {JointComparisonOptions.DefaultShrinkage}).", maximum: 1.0, minimum: 0.0, name: "--shrinkage");
        var resamples = CliOptions.Count(defaultValue: JointComparisonOptions.DefaultResamples, description: $"Bootstrap and null-calibration resamples (100..100000, default {JointComparisonOptions.DefaultResamples}).", maximum: 100000, minimum: 100, name: "--resamples");
        var blockLength = CliOptions.Count(defaultValue: JointComparisonOptions.DefaultBlockLength, description: $"Circular block bootstrap length and batch size in units (1 independent blocks, >1 serially correlated blocks; 1..100, default {JointComparisonOptions.DefaultBlockLength}).", maximum: 100, minimum: 1, name: "--block-length");
        var unit = new Option<string>("--unit") { DefaultValueFactory = _ => "run", Description = "Resampling unit: run (each randomized replicate block, default) or chapter (each aligned chapter/stop within each replicate block)." };
        var seed = CliOptions.Count(defaultValue: JointComparisonOptions.DefaultSeed, description: $"Seed for per-replicate treatment order randomization (Pcg32XshRr.Shuffle) and resampling streams (default {JointComparisonOptions.DefaultSeed}).", minimum: 0UL, name: "--seed");
        var ids = new Argument<string[]>(name: "experiments") { Arity = ArgumentArity.ZeroOrMore, Description = "Pending experiment IDs; omitted drains the pending snapshot in arrival order." };
        var run = new Command(description: "Drain queued factorial experiments in one bounded quiet window; report each effect's alias chain, joint Hotelling verdict and resampled intervals.", name: "run") {
            repeats, wait, settle, timeout, window, holder, confidence, shrinkage, resamples, blockLength, unit, seed, ids,
        };

        run.SetAction(async (parse, token) => {
            var blocks = parse.GetValue(option: repeats);
            var waiting = parse.GetValue(option: wait);
            var settling = parse.GetValue(option: settle);
            var bound = parse.GetValue(option: timeout);
            var budget = parse.GetValue(option: window);
            var confidenceValue = (parse.GetValue(option: confidence) ?? JointComparisonOptions.DefaultConfidence);
            var shrinkageValue = (parse.GetValue(option: shrinkage) ?? JointComparisonOptions.DefaultShrinkage);
            var resampleCount = parse.GetValue(option: resamples);
            var block = parse.GetValue(option: blockLength);
            var seedValue = parse.GetValue(option: seed);

            if ((blocks is < 1 or > 100) || (waiting < 0) || (settling < 0) || (bound is < 1 or > 7200) || (budget is < 1 or > 7200)) {
                return CliExit.Refuse(verb: "measure experiment run", what: "limits", why: "repeats must be 1..100, wait/settle nonnegative, timeout/window 1..7200 seconds.");
            }
            if (!MeasureCommand.TryParseStatisticalOptions(verb: "measure experiment run", confidence: confidenceValue, shrinkage: shrinkageValue, resamples: resampleCount, blockLength: block, unitToken: (parse.GetValue(option: unit) ?? "run"), seed: seedValue, options: out var analysis, refusalExitCode: out var refusal)) {
                return refusal;
            }
            if ((analysis.Unit == MeasurementUnit.Run) && (blocks < MinimumRunReplicates)) {
                return CliExit.Refuse(verb: "measure experiment run", what: "--repeats", why: $"--unit run needs at least {MinimumRunReplicates} replicate blocks (3 for a joint verdict).");
            }
            var checkout = RepositoryPaths.RequireRoot();
            var queue = await MeasureCommand.QueueAsync(checkout: checkout, token: token).ConfigureAwait(continueOnCapturedContext: false);
            var experiments = ExperimentQueue(queue: queue);

            Directory.CreateDirectory(path: queue);
            using var runner = FileLock.TryAcquire(path: Path.Combine(path1: queue, path2: "run.guard"));

            if (runner is null) { return CliExit.Refuse(verb: "measure experiment run", what: "queue", why: "another measurement window is already draining the queue."); }
            var selected = (parse.GetValue(argument: ids) ?? []);
            var pending = ReadQueue(experiments: experiments).Where(predicate: row => ((row.Item.Report is null) && (row.Item.Withdrawn is null) && ((selected.Length == 0)
                ? (row.Item.Failure is null) : selected.Contains(row.Item.Id, StringComparer.Ordinal))))
                .Select(selector: row => (row.Path, Item: row.Item with { Failure = null })).ToArray();

            if (selected.Any(predicate: id => !pending.Any(predicate: row => (row.Item.Id == id)))) { return CliExit.Refuse(verb: "measure experiment run", what: "experiments", why: "an ID is missing, withdrawn or already answered."); }
            if (pending.Length == 0) { Console.WriteLine(value: "measure experiment: no pending experiments."); return CliExit.Success; }

            foreach (var (_, item) in pending) {
                var design = ReconstructDesign(request: item);
                var totalRuns = (blocks * design.RunCount);

                Console.WriteLine(value: $"measure experiment: planned {item.Id} {item.Name}: {DescribeDesign(design: design)}, {blocks} replicate(s) x {design.RunCount} run(s) = {totalRuns} run(s), seed={seedValue}");
            }

            using var deadline = new OperationDeadline(TimeSpan.FromSeconds(seconds: budget), clock, token);

            try {
                var (quiet, quietRefusal) = await MeasureCommand.AcquireQuietWindowAsync(verb: "measure experiment run", checkout: checkout, holder: parse.GetValue(option: holder)!, waitSeconds: waiting, settleSeconds: settling, clock: clock, settleWait: settleWait, deadline: deadline, token: token).ConfigureAwait(continueOnCapturedContext: false);

                if (quietRefusal is { } exit) { return exit; }
                using (quiet!) {
                    return await DrainAsync(
                        pending: pending,
                        repeats: blocks,
                        seed: seedValue,
                        sampleAsync: (item, design, replicate, position, treatment, expanded, directory, cancellation) => SampleAsync(
                            item: item,
                            design: design,
                            replicate: replicate,
                            position: position,
                            treatment: treatment,
                            expandedCommand: expanded,
                            directory: directory,
                            timeout: bound,
                            token: cancellation
                        ),
                        token: token,
                        windowDeadline: deadline,
                        clock: clock,
                        analysis: analysis
                    ).ConfigureAwait(continueOnCapturedContext: false);
                }
            } catch (OperationCanceledException) when (deadline.IsExpired && !token.IsCancellationRequested) {
                return CliExit.Success;
            } finally {
                if (deadline.IsExpired) { Console.WriteLine(value: "measure experiment: window deadline reached; quiet priority released."); }
                var left = ReadQueue(experiments: experiments).Where(row => pending.Any(p => p.Item.Id == row.Item.Id) && row.Item.Report is null && row.Item.Failure is null).ToArray();
                Console.WriteLine(value: $"measure experiment: {left.Length} experiment(s) left pending.");
                foreach (var (_, item) in left) { Console.WriteLine(value: $"measure experiment: pending {item.Id} {item.Name}"); }
            }
        });
        run.Detail(detail: "Use: puck measure experiment run [experiment-ids...] [--window-seconds 600] [--repeats 3] [--wait 600] [--settle 30] [--confidence 0.95] [--shrinkage 0.5] [--resamples 2000] [--block-length 1] [--unit run|chapter] [--seed 1]\nTakes one priority quiet lease for the pending experiment snapshot and runs each experiment's randomized replicate blocks in order (Pcg32XshRr.Shuffle per replicate). Every run's provenance must match on build, machine, device and checkout; any replicate block containing a partial run is excluded whole so the 2^q design stays balanced and orthogonal. Computes grand means and, for every estimable main effect and interaction up to --max-order, its alias chain, orthogonal high-minus-low contrast per replicate (or per aligned chapter), regularized Hotelling joint verdict, carriers and resampled confidence intervals.");

        var experiment = new Command(description: "Queue and run full or fractional-factorial designed experiments over named settings in a priority quiet window.", name: "experiment") {
            request, list, withdraw, run,
        };

        experiment.Detail(detail: "Designed experiments over one frozen build and named two-level factors (--factor), laid out as a 2^(k-p) orthogonal design (Puck.Maths.FractionalFactorial) and analyzed with one regularized Hotelling joint verdict per estimable main effect and two-factor interaction (Puck.Maths.JointComparison).");
        return experiment;
    }

    /// <summary>Gets the experiments subdirectory beneath the shared measurement queue.</summary>
    public static string ExperimentQueue(string queue) => Path.Combine(path1: queue, path2: "experiments");

    /// <summary>Counts queued experiment manifests under <paramref name="queue"/>.</summary>
    internal static int CountQueued(string queue) {
        var experiments = ExperimentQueue(queue: queue);

        return (Directory.Exists(path: experiments)
            ? Directory.EnumerateDirectories(path: experiments).Count(predicate: static dir => File.Exists(path: Path.Combine(path1: dir, path2: "experiment.json")))
            : 0);
    }

    /// <summary>Parses repeatable <c>--factor &lt;name&gt;=&lt;low&gt;|&lt;high&gt;</c> definitions against
    /// <paramref name="baseCommand"/> and freezes repository paths in any explicit CLI-option levels.</summary>
    public static ExperimentFactor[] ParseFactors(string[] specs, string[] baseCommand, string checkout) {
        if (specs is not { Length: > 0 }) {
            throw new ArgumentException(message: "Supply at least one --factor <name>=<low>|<high> definition.");
        }

        var factors = new ExperimentFactor[specs.Length];
        var names = new HashSet<string>(comparer: StringComparer.OrdinalIgnoreCase);

        for (var i = 0; (i < specs.Length); i++) {
            var factor = ParseFactor(spec: specs[i], baseCommand: baseCommand, checkout: checkout);

            if (!names.Add(item: factor.Name)) {
                throw new ArgumentException(message: $"Duplicate factor name '{factor.Name}'.");
            }
            factors[i] = factor;
        }
        return factors;
    }

    /// <summary>Parses one <c>&lt;name&gt;=&lt;low&gt;|&lt;high&gt;</c> factor definition.</summary>
    public static ExperimentFactor ParseFactor(string spec, string[] baseCommand, string checkout) {
        if (string.IsNullOrWhiteSpace(value: spec)) {
            throw new ArgumentException(message: "Each --factor must be <name>=<low>|<high>.");
        }

        var equals = spec.IndexOf(value: '=');

        if (equals <= 0) {
            throw new ArgumentException(message: $"Factor '{spec}' must have the form <name>=<low>|<high>.");
        }

        var name = spec[..equals].Trim();

        if (!IsValidFactorName(name: name)) {
            throw new ArgumentException(message: $"Factor name '{name}' must start with an ASCII letter or digit and use only letters, digits, '-', '_' or '.'.");
        }

        var levels = spec[(equals + 1)..];
        var pipe = levels.IndexOf(value: '|');

        if ((pipe < 0) || (levels.IndexOf(value: '|', startIndex: (pipe + 1)) >= 0)) {
            throw new ArgumentException(message: $"Factor '{name}' must separate its low and high levels with exactly one '|'.");
        }

        var low = ParseLevelArguments(raw: levels[..pipe], factorName: name, levelName: "low", baseCommand: baseCommand, checkout: checkout);
        var high = ParseLevelArguments(raw: levels[(pipe + 1)..], factorName: name, levelName: "high", baseCommand: baseCommand, checkout: checkout);

        if (low.SequenceEqual(second: high, comparer: StringComparer.Ordinal)) {
            throw new ArgumentException(message: $"Factor '{name}' has identical low and high levels.");
        }
        return new ExperimentFactor(Name: name, LowArguments: low, HighArguments: high);
    }

    /// <summary>Builds and validates the <see cref="FractionalFactorialDesign"/> from named factors, fraction exponent
    /// and optional explicit <c>--generator</c> definitions.</summary>
    public static (FractionalFactorialDesign Design, int Fraction, uint[]? Generators) BuildDesign(
        ExperimentFactor[] factors,
        int fraction,
        string[]? generatorSpecs
    ) {
        if (factors is not { Length: > 0 }) {
            throw new ArgumentException(message: "At least one factor is required.");
        }

        if (generatorSpecs is { Length: > 0 }) {
            var p = generatorSpecs.Length;

            if ((fraction != 0) && (fraction != p)) {
                throw new ArgumentException(message: $"--fraction {fraction} disagrees with {p} --generator definition(s); omit --fraction or set it to {p}.");
            }
            var q = (factors.Length - p);

            if (q < 1) {
                throw new ArgumentException(message: $"Cannot define {p} generator(s) for {factors.Length} factor(s); at least one base factor is required.");
            }

            var indexByName = new Dictionary<string, int>(comparer: StringComparer.OrdinalIgnoreCase);

            for (var i = 0; (i < factors.Length); i++) { indexByName[factors[i].Name] = i; }

            var masks = new uint[p];
            var assigned = new bool[p];

            foreach (var raw in generatorSpecs) {
                var eq = raw.IndexOf(value: '=');

                if (eq <= 0) { throw new ArgumentException(message: $"Generator '{raw}' must have the form <generated>=<base1>*<base2>[*...]."); }

                var targetName = raw[..eq].Trim();
                var rhs = raw[(eq + 1)..].Trim();

                if (!indexByName.TryGetValue(key: targetName, value: out var targetIndex)) {
                    throw new ArgumentException(message: $"Generator '{raw}' names unknown factor '{targetName}'.");
                }
                if (targetIndex < q) {
                    throw new ArgumentException(message: $"Generator '{raw}' must define one of the last {p} factor(s) ({string.Join(separator: ", ", values: factors[q..].Select(selector: static f => f.Name))}), not base factor '{targetName}'.");
                }

                var slot = (targetIndex - q);

                if (assigned[slot]) { throw new ArgumentException(message: $"Generated factor '{targetName}' is defined more than once."); }

                var terms = rhs.Split(separator: '*', options: StringSplitOptions.TrimEntries);

                if ((terms.Length < 2) || terms.Any(predicate: static t => (t.Length == 0))) {
                    throw new ArgumentException(message: $"Generator '{raw}' must combine at least two base factors with '*'.");
                }

                var mask = 0U;

                foreach (var term in terms) {
                    if (!indexByName.TryGetValue(key: term, value: out var baseIndex)) {
                        throw new ArgumentException(message: $"Generator '{raw}' names unknown base factor '{term}'.");
                    }
                    if (baseIndex >= q) {
                        throw new ArgumentException(message: $"Generator '{raw}' references '{term}', which is a generated factor rather than a base factor ({string.Join(separator: ", ", values: factors[..q].Select(selector: static f => f.Name))}).");
                    }
                    var bit = (1U << baseIndex);

                    if ((mask & bit) != 0U) { throw new ArgumentException(message: $"Generator '{raw}' repeats base factor '{term}'."); }
                    mask |= bit;
                }
                masks[slot] = mask;
                assigned[slot] = true;
            }
            for (var r = 0; (r < p); r++) {
                if (!assigned[r]) { throw new ArgumentException(message: $"Missing --generator for generated factor '{factors[q + r].Name}'."); }
            }

            var custom = FractionalFactorial.Create(factors: factors.Length, generators: masks);

            return (custom, p, masks);
        }

        var standard = FractionalFactorial.Standard(factors: factors.Length, fraction: fraction);

        return (standard, fraction, null);
    }

    /// <summary>Reconstructs the <see cref="FractionalFactorialDesign"/> from a persisted
    /// <see cref="ExperimentRequest"/>.</summary>
    public static FractionalFactorialDesign ReconstructDesign(ExperimentRequest request) =>
        ((request.Generators is { Length: > 0 } generators)
            ? FractionalFactorial.Create(factors: request.Factors.Length, generators: generators)
            : FractionalFactorial.Standard(factors: request.Factors.Length, fraction: request.Fraction));

    /// <summary>Expands a base command with the level arguments of every factor for canonical treatment run
    /// <paramref name="treatment"/>.</summary>
    public static string[] ExpandCommand(string[] baseCommand, ExperimentFactor[] factors, FractionalFactorialDesign design, int treatment) {
        var expanded = new List<string>(collection: baseCommand);

        for (var f = 0; (f < factors.Length); f++) {
            var level = design.Level(run: treatment, factor: f);

            expanded.AddRange(collection: ((level < 0) ? factors[f].LowArguments : factors[f].HighArguments));
        }
        return [.. expanded];
    }

    /// <summary>Formats a factor bitmask as factor names joined by <c>*</c>.</summary>
    public static string FormatEffectName(uint mask, IReadOnlyList<ExperimentFactor> factors) {
        var parts = new List<string>();

        for (var i = 0; (i < factors.Count); i++) {
            if ((mask & (1U << i)) != 0U) { parts.Add(item: factors[i].Name); }
        }
        return string.Join(separator: '*', values: parts);
    }

    /// <summary>Formats an effect with its alias chain (<c>[clear]</c> or <c>(= a*b = c*d)</c>).</summary>
    public static string FormatEffectHeading(FractionalFactorialEffect effect, IReadOnlyList<ExperimentFactor> factors) {
        var primary = FormatEffectName(mask: effect.Mask, factors: factors);

        return (effect.Clear
            ? $"{primary} [clear]"
            : $"{primary} (= {string.Join(separator: " = ", values: effect.Aliases.Select(selector: alias => FormatEffectName(mask: alias, factors: factors)))})");
    }

    /// <summary>Describes a design concisely (e.g. <c>2^3 full, 8 runs/replicate</c> or
    /// <c>2^(4-1) resolution IV, 8 runs/replicate</c>).</summary>
    public static string DescribeDesign(FractionalFactorialDesign design) => ((design.Fraction == 0)
        ? $"2^{design.Factors} full, {design.RunCount} runs/replicate"
        : $"2^({design.Factors}-{design.Fraction}) resolution {RomanResolution(resolution: design.Resolution!.Value)}, {design.RunCount} runs/replicate");

    /// <summary>Executes pending experiments in randomized replicate blocks, excluding any replicate block containing a
    /// partial run whole, verifying identical provenance across every run, and computing grand means and per-effect
    /// joint verdicts.</summary>
    public static async Task<int> DrainAsync(
        IEnumerable<(string Path, ExperimentRequest Item)> pending,
        int repeats,
        ulong seed,
        Func<ExperimentRequest, FractionalFactorialDesign, int, int, int, string[], string, CancellationToken, Task<ExperimentSample>> sampleAsync,
        CancellationToken token,
        OperationDeadline windowDeadline,
        TimeProvider? clock = null,
        MeasurementAnalysisOptions? analysis = null
    ) {
        ArgumentOutOfRangeException.ThrowIfLessThan(value: repeats, other: 1);
        var failed = false;
        var analysisOptions = (analysis ?? MeasurementAnalysisOptions.Default);

        if ((analysisOptions.Unit == MeasurementUnit.Run) && (repeats < MinimumRunReplicates)) {
            throw new ArgumentOutOfRangeException(actualValue: repeats, message: $"--unit run requires at least {MinimumRunReplicates} replicate blocks.", paramName: nameof(repeats));
        }

        clock ??= TimeProvider.System;

        foreach (var (path, item) in pending) {
            token.ThrowIfCancellationRequested();
            if (windowDeadline.IsExpired) { break; }

            var design = ReconstructDesign(request: item);
            var directory = Path.Combine(path1: Path.GetDirectoryName(path: path)!, path2: "answers", path3: Guid.NewGuid().ToString(format: "N"));

            Directory.CreateDirectory(path: directory);
            var samples = new List<ExperimentSample>();
            var excluded = new List<string>();
            var excludedReplicates = new HashSet<int>();
            var replicateWalls = new List<double>();
            var report = Path.Combine(path1: directory, path2: "report.json");
            ReadingProvenance? referenceProvenance = null;

            try {
                for (var replicate = 0; (replicate < repeats); replicate++) {
                    var order = design.RandomizedRunOrder(replicate: replicate, seed: seed);
                    var replicateStart = samples.Count;

                    for (var position = 0; (position < order.Length); position++) {
                        windowDeadline.Token.ThrowIfCancellationRequested();
                        var treatment = order[position];
                        var expanded = ExpandCommand(baseCommand: item.Command, factors: item.Factors, design: design, treatment: treatment);
                        var started = clock.GetTimestamp();
                        var sample = await sampleAsync(item, design, replicate, position, treatment, expanded, directory, windowDeadline.Token).ConfigureAwait(continueOnCapturedContext: false);

                        samples.Add(item: sample with { WallSeconds = clock.GetElapsedTime(startingTimestamp: started).TotalSeconds });
                        MeasureCommand.Write(
                            report,
                            new ExperimentReport(item, repeats, seed, design.RunCount, design.Resolution, new Dictionary<string, double>(), [.. samples], [], ReplicateWallSeconds: [.. replicateWalls], Excluded: [.. excluded]),
                            MeasureJsonContext.Default.ExperimentReport
                        );
                    }

                    var blockSamples = samples.GetRange(index: replicateStart, count: order.Length);
                    var blockWall = blockSamples.Sum(selector: static s => s.WallSeconds);

                    replicateWalls.Add(item: blockWall);
                    var remainingBlocks = (repeats - (replicate + 1));

                    Console.WriteLine(value: string.Create(CultureInfo.InvariantCulture,
                        $"measure experiment {item.Name} replicate #{(replicate + 1)}/{repeats}: wall {blockWall:F1} s over {order.Length} runs; {remainingBlocks} replicate(s) left"));

                    if (ReplicatePartial(samples: blockSamples, reference: ref referenceProvenance) is { } partial) {
                        excluded.Add(item: $"replicate #{(replicate + 1)}: {partial}");
                        _ = excludedReplicates.Add(item: replicate);
                        Console.WriteLine(value: $"measure experiment: {item.Name} replicate #{(replicate + 1)}: {ReadingProvenance.PartialMark}, excluded whole to preserve balance: {partial}");
                    }
                }
                windowDeadline.Token.ThrowIfCancellationRequested();

                var usable = samples.Where(predicate: sample => !excludedReplicates.Contains(item: sample.Replicate)).ToArray();
                var usableReplicates = (repeats - excludedReplicates.Count);
                var requiredReplicates = ((analysisOptions.Unit == MeasurementUnit.Chapter) ? 1 : MinimumRunReplicates);

                if (usableReplicates < requiredReplicates) {
                    throw new InvalidDataException(message: $"only {usableReplicates} of {repeats} replicate block(s) were usable, and an answer needs at least {requiredReplicates}: {string.Join(separator: " | ", values: excluded)}");
                }

                var (grandMean, effects, unmatched) = Analyze(request: item, usableSamples: usable, options: analysisOptions);
                var finalReport = new ExperimentReport(
                    Request: item,
                    Repeats: repeats,
                    Seed: seed,
                    RunsPerReplicate: design.RunCount,
                    Resolution: design.Resolution,
                    GrandMean: grandMean,
                    Samples: [.. samples],
                    Effects: effects,
                    ReplicateWallSeconds: [.. replicateWalls],
                    Excluded: [.. excluded],
                    UnmatchedFigures: ((unmatched is { Length: > 0 }) ? unmatched : null)
                );

                MeasureCommand.Write(report, finalReport, MeasureJsonContext.Default.ExperimentReport);
                foreach (var line in FormatVerdictLines(report: finalReport, design: design, usableReplicates: usableReplicates)) { Console.WriteLine(value: line); }
                MeasureCommand.Write(path, item with { Report = PuckPaths.Normalize(path: report) }, MeasureJsonContext.Default.ExperimentRequest);
                Console.WriteLine(value: $"measure experiment: answered {item.Id}; {item.Decides}; report {PuckPaths.Normalize(path: report)}");
            } catch (OperationCanceledException) when (windowDeadline.IsExpired && !token.IsCancellationRequested) {
                MeasureCommand.Write(
                    report,
                    new ExperimentReport(item, repeats, seed, design.RunCount, design.Resolution, new Dictionary<string, double>(), [.. samples], [], Failure: "Window deadline reached; experiment remains pending.", ReplicateWallSeconds: [.. replicateWalls], Excluded: [.. excluded]),
                    MeasureJsonContext.Default.ExperimentReport
                );
                MeasureCommand.Write(path, item, MeasureJsonContext.Default.ExperimentRequest);
                break;
            } catch (Exception error) when ((error is InvalidDataException or InvalidOperationException or ArgumentException or IOException)) {
                failed = true;
                var reason = $"measure experiment {item.Name} ({item.Id}): {error.Message}";

                MeasureCommand.Write(
                    report,
                    new ExperimentReport(item, repeats, seed, design.RunCount, design.Resolution, new Dictionary<string, double>(), [.. samples], [], Failure: reason, ReplicateWallSeconds: [.. replicateWalls], Excluded: [.. excluded]),
                    MeasureJsonContext.Default.ExperimentReport
                );
                MeasureCommand.Write(path, item with { Failure = reason }, MeasureJsonContext.Default.ExperimentRequest);
                Console.Error.WriteLine(value: $"measure experiment: failed {reason}; evidence {PuckPaths.Normalize(path: report)}");
            }
        }
        return (failed ? CliExit.Refused : CliExit.Success);
    }

    /// <summary>Analyzes complete usable replicate blocks of an experiment via
    /// <see cref="FractionalFactorial.Analyze(FractionalFactorialDesign, ReadOnlySpan{double}, int, int, JointComparisonOptions, int)"/>,
    /// returning grand means, per-effect joint verdicts and any figures absent from at least one treatment run.</summary>
    public static (Dictionary<string, double> GrandMean, ExperimentEffectVerdict[] Effects, string[]? UnmatchedFigures) Analyze(
        ExperimentRequest request,
        IReadOnlyList<ExperimentSample> usableSamples,
        MeasurementAnalysisOptions options
    ) {
        var design = ReconstructDesign(request: request);
        var runCount = design.RunCount;
        var grouped = usableSamples
            .GroupBy(keySelector: static sample => sample.Replicate)
            .OrderBy(keySelector: static group => group.Key)
            .Select(selector: group => {
                var byTreatment = new ExperimentSample?[runCount];

                foreach (var sample in group) {
                    if ((sample.Treatment < 0) || (sample.Treatment >= runCount) || (byTreatment[sample.Treatment] is not null)) {
                        throw new InvalidDataException(message: $"Replicate {group.Key} has duplicate or out-of-range treatment {sample.Treatment}.");
                    }
                    byTreatment[sample.Treatment] = sample;
                }
                if (byTreatment.Any(predicate: static s => s is null)) {
                    throw new InvalidDataException(message: $"Replicate {group.Key} is incomplete ({byTreatment.Count(predicate: static s => s is not null)} of {runCount} treatments); incomplete blocks cannot enter an orthogonal factorial analysis.");
                }
                return byTreatment.Select(selector: static s => s!).ToArray();
            }).ToArray();

        if (grouped.Length == 0) {
            throw new InvalidDataException(message: "At least one complete replicate block is required.");
        }

        string[] figureNames;
        double[] responses;
        int blockCount;
        string[]? unmatched;

        if (options.Unit == MeasurementUnit.Chapter) {
            (figureNames, responses, blockCount, unmatched) = ExtractChapterTensor(replicates: grouped, runCount: runCount);
        } else {
            (figureNames, responses, blockCount, unmatched) = ExtractRunTensor(request: request, replicates: grouped, runCount: runCount);
        }

        var figureCount = figureNames.Length;
        var analyzed = FractionalFactorial.Analyze(
            design: design,
            responses: responses,
            replicates: blockCount,
            figures: figureCount,
            options: options.Joint,
            maxOrder: request.MaxOrder
        );

        var grandMean = new Dictionary<string, double>(capacity: figureCount, comparer: StringComparer.Ordinal);

        for (var j = 0; (j < figureCount); j++) { grandMean[figureNames[j]] = analyzed.GrandMean[j]; }

        var halfRuns = (runCount / 2);
        var invHalf = (1.0 / halfRuns);
        var blockStride = (runCount * figureCount);
        var verdicts = new ExperimentEffectVerdict[analyzed.Effects.Length];

        for (var e = 0; (e < analyzed.Effects.Length); e++) {
            var effectResult = analyzed.Effects[e];
            var effect = effectResult.Effect;
            var summaries = new MeasurementMetric[figureCount];

            for (var j = 0; (j < figureCount); j++) {
                var lowMeans = new double[blockCount];
                var highMeans = new double[blockCount];

                for (var b = 0; (b < blockCount); b++) {
                    var offset = (b * blockStride);
                    var lowSum = 0.0;
                    var highSum = 0.0;

                    for (var t = 0; (t < runCount); t++) {
                        var value = responses[offset + (t * figureCount) + j];

                        if (FractionalFactorialDesign.ContrastSign(run: t, baseMask: effect.BaseMask) > 0) { highSum += value; }
                        else { lowSum += value; }
                    }
                    lowMeans[b] = (lowSum * invHalf);
                    highMeans[b] = (highSum * invHalf);
                }
                summaries[j] = MeasureCommand.SummarizeFigure(metric: figureNames[j], before: lowMeans, after: highMeans, figure: effectResult.Verdict.PerFigure[j]);
            }

            var joint = MeasureCommand.ToJointVerdict(evaluated: effectResult.Verdict, figureNames: figureNames, options: options);
            var aliases = effect.Aliases.Select(selector: alias => FormatEffectName(mask: alias, factors: request.Factors)).ToArray();

            verdicts[e] = new ExperimentEffectVerdict(
                Name: FormatEffectName(mask: effect.Mask, factors: request.Factors),
                Order: effect.Order,
                Mask: effect.Mask,
                BaseMask: effect.BaseMask,
                Clear: effect.Clear,
                Aliases: aliases,
                Metrics: summaries,
                Joint: joint
            );
        }

        return (grandMean, verdicts, unmatched);
    }

    private static async Task<ExperimentSample> SampleAsync(
        ExperimentRequest item,
        FractionalFactorialDesign design,
        int replicate,
        int position,
        int treatment,
        string[] expandedCommand,
        string directory,
        int timeout,
        CancellationToken token
    ) {
        var output = Path.Combine(path1: directory, path2: $"r{replicate:D2}-p{position:D2}-t{treatment:D2}");
        var levels = new int[design.Factors];

        design.Levels(run: treatment, destination: levels);
        var levelTag = string.Join(separator: ' ', values: item.Factors.Select(selector: (factor, index) => $"{factor.Name}={(levels[index] > 0 ? "+" : "-")}"));
        var (readings, reportPath, provenance, chapters) = await MeasureCommand.ExecuteSampleAsync(
            name: item.Name,
            label: $"rep #{(replicate + 1)} run {(position + 1)}/{design.RunCount} (t={treatment}: {levelTag})",
            command: expandedCommand,
            frozen: item.Build,
            outputDirectory: output,
            metrics: item.Metrics,
            figures: item.Figures,
            timeout: timeout,
            token: token
        ).ConfigureAwait(continueOnCapturedContext: false);

        return new ExperimentSample(
            Replicate: replicate,
            Position: position,
            Treatment: treatment,
            Levels: levels,
            Metrics: readings,
            SourceReport: reportPath,
            Provenance: provenance.ToJson(),
            Chapters: chapters
        );
    }

    private static string? ReplicatePartial(IReadOnlyList<ExperimentSample> samples, ref ReadingProvenance? reference) {
        var reasons = new List<string>();

        foreach (var sample in samples) {
            var current = ReadingProvenance.FromJson(json: sample.Provenance);

            if (current is null) {
                reasons.Add(item: $"treatment {sample.Treatment}: carries no provenance");
                continue;
            }
            if (reference is null) {
                reference = current;
            } else if (reference.Differences(other: current) is { Count: > 0 } unlike) {
                throw new InvalidDataException(message: $"experiment runs differ in {string.Join(separator: ", ", values: unlike)}: {reference} against {current}");
            }
            if (current.PartialReasons.Count > 0) {
                reasons.Add(item: $"treatment {sample.Treatment}: {string.Join(separator: "; ", values: current.PartialReasons)}");
            }
        }
        return ((reasons.Count == 0) ? null : string.Join(separator: "; ", values: reasons));
    }

    private static (string[] Figures, double[] Responses, int BlockCount, string[]? Unmatched) ExtractRunTensor(
        ExperimentRequest request,
        ExperimentSample[][] replicates,
        int runCount
    ) {
        var names = new List<string>(collection: request.Metrics);
        var seen = new HashSet<string>(collection: request.Metrics, comparer: StringComparer.Ordinal);
        string[]? unmatched = null;

        if (request.Figures is not null) {
            var all = new HashSet<string>(comparer: StringComparer.Ordinal);
            HashSet<string>? common = null;

            foreach (var replicate in replicates) {
                foreach (var sample in replicate) {
                    all.UnionWith(other: sample.Metrics.Keys);
                    if (common is null) { common = new HashSet<string>(collection: sample.Metrics.Keys, comparer: StringComparer.Ordinal); }
                    else { common.IntersectWith(other: sample.Metrics.Keys); }
                }
            }
            common ??= [];
            foreach (var key in common.Order(comparer: StringComparer.Ordinal)) {
                if (seen.Add(item: key)) { names.Add(item: key); }
            }
            unmatched = all.Where(predicate: key => !common.Contains(item: key)).Order(comparer: StringComparer.Ordinal).ToArray();
        }
        if (names.Count == 0) {
            throw new InvalidDataException(message: "No common figures were present across every usable treatment run.");
        }

        var blockCount = replicates.Length;
        var figureCount = names.Count;
        var tensor = new double[blockCount * runCount * figureCount];

        for (var r = 0; (r < blockCount); r++) {
            for (var t = 0; (t < runCount); t++) {
                var offset = (((r * runCount) + t) * figureCount);

                for (var j = 0; (j < figureCount); j++) {
                    tensor[offset + j] = replicates[r][t].Metrics[names[j]];
                }
            }
        }
        return ([.. names], tensor, blockCount, unmatched);
    }

    private static (string[] Figures, double[] Responses, int BlockCount, string[]? Unmatched) ExtractChapterTensor(
        ExperimentSample[][] replicates,
        int runCount
    ) {
        foreach (var replicate in replicates) {
            if (replicate.Any(predicate: static sample => (sample.Chapters is null or { Length: 0 }))) {
                throw new InvalidDataException(message: "--unit chapter requires a benchmark or multi-stop bench frames experiment with per-chapter figures (pass --figures gpu-passes).");
            }
        }

        var chapterNames = replicates[0][0].Chapters!.Select(selector: static c => c.Name).ToList();

        foreach (var replicate in replicates) {
            foreach (var sample in replicate) {
                var set = sample.Chapters!.Select(selector: static c => c.Name).ToHashSet(comparer: StringComparer.Ordinal);

                chapterNames = chapterNames.Where(predicate: name => set.Contains(item: name)).ToList();
            }
        }
        if (chapterNames.Count == 0) {
            throw new InvalidDataException(message: "No common chapters were present across every usable treatment run.");
        }

        var allMetrics = new HashSet<string>(comparer: StringComparer.Ordinal);
        HashSet<string>? commonMetrics = null;

        foreach (var replicate in replicates) {
            foreach (var sample in replicate) {
                var map = sample.Chapters!.ToDictionary(keySelector: static c => c.Name, elementSelector: static c => c.Metrics, comparer: StringComparer.Ordinal);

                foreach (var chapter in chapterNames) {
                    allMetrics.UnionWith(other: map[chapter].Keys);
                    if (commonMetrics is null) { commonMetrics = new HashSet<string>(collection: map[chapter].Keys, comparer: StringComparer.Ordinal); }
                    else { commonMetrics.IntersectWith(other: map[chapter].Keys); }
                }
            }
        }
        commonMetrics ??= [];
        var names = commonMetrics.Order(comparer: StringComparer.Ordinal).ToArray();

        if (names.Length == 0) {
            throw new InvalidDataException(message: "No common pass figures were present across every aligned chapter.");
        }

        var blockCount = (replicates.Length * chapterNames.Count);
        var figureCount = names.Length;
        var tensor = new double[blockCount * runCount * figureCount];

        for (var r = 0; (r < replicates.Length); r++) {
            var maps = replicates[r].Select(selector: static s => s.Chapters!.ToDictionary(keySelector: static c => c.Name, elementSelector: static c => c.Metrics, comparer: StringComparer.Ordinal)).ToArray();

            for (var c = 0; (c < chapterNames.Count); c++) {
                var block = ((r * chapterNames.Count) + c);
                var chapter = chapterNames[c];

                for (var t = 0; (t < runCount); t++) {
                    var offset = (((block * runCount) + t) * figureCount);

                    for (var j = 0; (j < figureCount); j++) {
                        tensor[offset + j] = maps[t][chapter][names[j]];
                    }
                }
            }
        }

        var unmatched = allMetrics.Where(predicate: key => !commonMetrics.Contains(item: key)).Order(comparer: StringComparer.Ordinal).ToArray();

        return (names, tensor, blockCount, unmatched);
    }

    private static IEnumerable<string> FormatVerdictLines(ExperimentReport report, FractionalFactorialDesign design, int usableReplicates) {
        yield return $"measure experiment {report.Request.Name} design: {DescribeDesign(design: design)}; {usableReplicates} of {report.Repeats} replicate block(s) usable; seed={report.Seed}";
        if (report.UnmatchedFigures is { Length: > 0 }) {
            yield return $"measure experiment {report.Request.Name} unmatched figures (absent in at least one treatment run, excluded from joint vector): {string.Join(separator: ", ", values: report.UnmatchedFigures)}";
        }
        foreach (var effect in report.Effects) {
            var aliasNote = (effect.Clear ? "[clear]" : $"(= {string.Join(separator: " = ", values: effect.Aliases)})");

            yield return MeasureCommand.FormatJointHeadline(
                prefix: $"measure experiment {report.Request.Name} effect {effect.Name} {aliasNote}",
                summaries: effect.Metrics,
                joint: effect.Joint
            );
            foreach (var metric in effect.Metrics) {
                var interval = ((metric.IntervalLower is { } lo) && (metric.IntervalUpper is { } hi) && (metric.MeanDifference is { } mean))
                    ? string.Create(CultureInfo.InvariantCulture, $"; OLS effect={mean:+G6;-G6;0} {effect.Joint.Confidence:P0} CI=[{lo:G6}, {hi:G6}]{(metric.CarriesChange ? " [carries]" : string.Empty)}")
                    : string.Empty;

                yield return string.Create(CultureInfo.InvariantCulture,
                    $"measure experiment {report.Request.Name} effect {effect.Name} {metric.Metric}: low median={metric.Before.Median:G6} IQR={metric.Before.Iqr:G6}; high median={metric.After.Median:G6} IQR={metric.After.Iqr:G6}; contrast median={metric.Difference.Median:G6} IQR={metric.Difference.Iqr:G6}{interval}");
            }
        }
    }

    private static IEnumerable<(string Path, ExperimentRequest Item)> ReadQueue(string experiments) => (!Directory.Exists(path: experiments) ? [] :
        Directory.EnumerateDirectories(path: experiments).Select(selector: directory => Path.Combine(path1: directory, path2: "experiment.json")).Where(predicate: File.Exists)
            .Select(path => (Path: path, Item: (JsonSerializer.Deserialize(File.ReadAllText(path: path), MeasureJsonContext.Default.ExperimentRequest) ?? throw new InvalidDataException(message: $"Empty experiment: {path}"))))
            .OrderBy(row => row.Item.Created).ThenBy(row => row.Item.Id, StringComparer.Ordinal));

    private static string SummarizeAnswer(string reportPath) {
        try {
            var answer = JsonSerializer.Deserialize(File.ReadAllText(path: reportPath), MeasureJsonContext.Default.ExperimentReport);

            if (answer is null) { return "answer unreadable"; }
            var usable = (answer.Repeats - (answer.Excluded?.Length ?? 0));
            var changed = answer.Effects.Where(predicate: static e => ((e.Joint.Status == "decided") && e.Joint.Changed)).Select(selector: static e => e.Name).ToArray();
            var undecided = answer.Effects.Count(predicate: static e => (e.Joint.Status != "decided"));
            var summary = ((undecided == answer.Effects.Length)
                ? "NO VERDICT"
                : ((changed.Length > 0) ? $"CHANGED: {string.Join(separator: ", ", values: changed)}" : "NO CHANGE"));

            return $"{usable} of {answer.Repeats} replicates usable; {summary}";
        } catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException) {
            return $"answer unreadable: {error.Message}";
        }
    }

    private static string[] ParseLevelArguments(string raw, string factorName, string levelName, string[] baseCommand, string checkout) {
        var trimmed = raw.Trim();

        if (trimmed.Length == 0) { return []; }
        if (trimmed.Contains(value: '\n') || trimmed.Contains(value: '\r')) {
            throw new ArgumentException(message: $"Factor '{factorName}' {levelName} level must be single-line.");
        }
        if (trimmed.StartsWith(value: "--", comparisonType: StringComparison.Ordinal)) {
            var tokens = CommandLineParser.SplitCommandLine(commandLine: trimmed).ToArray();

            if (tokens.Any(predicate: static token => ((token is "--world-artifact" or "--output") || token.StartsWith(value: "--world-artifact=", comparisonType: StringComparison.Ordinal) || token.StartsWith(value: "--output=", comparisonType: StringComparison.Ordinal)))) {
                throw new ArgumentException(message: $"Factor '{factorName}' cannot supply --world-artifact or --output.");
            }
            return MeasureCommand.FreezeCommand(checkout: checkout, arguments: tokens);
        }
        if (!SupportsConsoleSettings(command: baseCommand)) {
            throw new ArgumentException(message: $"Factor '{factorName}' {levelName} level '{trimmed}' is a console setting line, which requires 'benchmark' or 'bench frames' (commands accepting --setting); prefix CLI options with '--'.");
        }

        var normalized = BenchmarkCommand.ValidateConsoleSettings(values: [trimmed]);

        return ["--setting", normalized[0]];
    }

    internal static bool SupportsConsoleSettings(string[] command) => (command is ["benchmark", ..] or ["bench", "frames", ..]);

    private static bool IsValidFactorName(string name) {
        if ((name.Length == 0) || !char.IsAsciiLetterOrDigit(c: name[0])) { return false; }
        foreach (var ch in name) {
            if (!char.IsAsciiLetterOrDigit(c: ch) && (ch is not ('-' or '_' or '.'))) { return false; }
        }
        return true;
    }

    private static string RomanResolution(int resolution) => resolution switch {
        3 => "III",
        4 => "IV",
        5 => "V",
        6 => "VI",
        7 => "VII",
        8 => "VIII",
        _ => resolution.ToString(provider: CultureInfo.InvariantCulture),
    };
}

/// <summary>One named two-level factor of a <see cref="ExperimentRequest"/>.</summary>
/// <param name="Name">The factor's name (shown in effect names and alias chains).</param>
/// <param name="LowArguments">Command-line arguments appended when this factor is at level <c>-1</c>.</param>
/// <param name="HighArguments">Command-line arguments appended when this factor is at level <c>+1</c>.</param>
public sealed record ExperimentFactor(string Name, string[] LowArguments, string[] HighArguments);

/// <summary>A queued factorial or fractional-factorial experiment manifest (<c>experiment.json</c>).</summary>
public sealed record ExperimentRequest(
    string Id,
    string Name,
    string Checkout,
    DateTimeOffset Created,
    MeasurementSide Build,
    string[] Command,
    ExperimentFactor[] Factors,
    int Fraction,
    uint[]? Generators,
    int MaxOrder,
    string[] Metrics,
    string Decides,
    string? Report,
    string? Failure = null,
    string? Withdrawn = null,
    string? Figures = null
);

/// <summary>One treatment run recorded inside a replicate block of an experiment.</summary>
public sealed record ExperimentSample(
    int Replicate,
    int Position,
    int Treatment,
    int[] Levels,
    Dictionary<string, double> Metrics,
    string SourceReport,
    double WallSeconds = 0,
    System.Text.Json.Nodes.JsonObject? Provenance = null,
    MeasurementChapter[]? Chapters = null
);

/// <summary>One estimable main effect or interaction with its alias chain, per-figure contrast summaries and
/// multivariate joint verdict.</summary>
public sealed record ExperimentEffectVerdict(
    string Name,
    int Order,
    uint Mask,
    uint BaseMask,
    bool Clear,
    string[] Aliases,
    MeasurementMetric[] Metrics,
    MeasurementJointVerdict Joint
);

/// <summary>The published report of a replicated factorial experiment (<c>report.json</c>).</summary>
public sealed record ExperimentReport(
    ExperimentRequest Request,
    int Repeats,
    ulong Seed,
    int RunsPerReplicate,
    int? Resolution,
    Dictionary<string, double> GrandMean,
    ExperimentSample[] Samples,
    ExperimentEffectVerdict[] Effects,
    string? Failure = null,
    double[]? ReplicateWallSeconds = null,
    string[]? Excluded = null,
    string[]? UnmatchedFigures = null
);
