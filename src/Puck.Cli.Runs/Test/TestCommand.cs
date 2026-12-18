using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Cli.Canary;
using Puck.Cli.Transpiler;
using Puck.World;
using Puck.World.Transpiler.Lowering;

namespace Puck.Cli.Test;

/// <summary>
/// <c>puck test</c> — the one verb that proves behaviour by booting the real <c>Puck.World</c> executable: test worlds
/// (a <c>.puck</c> source's <c>test</c> blocks, an authored scheduled verdict world, or a test-world document), canary
/// proofs (a directory holding a <c>canary.json</c>) and disclosure fixtures (a <c>&lt;stem&gt;.disclosure.json</c>
/// beside its world). Every World process the run starts goes through one scheduler, under one <c>--jobs</c>.
/// </summary>
/// <remarks>
/// A test world boots headless and unpaced to the tick its own <c>schedule</c> section declares its state export at, and
/// the verdict rows of that export are its answer. Each collected world owns a numbered directory, independent of its
/// filename, so parallel worlds never share persistence, transcripts or verdict exports, and each worker process boots
/// its scenarios one after another, each in a fresh native host.
/// </remarks>
public static partial class TestCommand {
    private const string ScratchPrefix = "puck-test-";
    private const string Verb = "test";

    /// <summary>Everything one invocation was asked.</summary>
    private sealed record TestOptions(
        IReadOnlyList<string> Paths,
        string[] Filters,
        int Jobs,
        int GpuJobs,
        string? Keep,
        string? WorldArtifact,
        string? CacheDirectory,
        bool Reproduce,
        string? Workers,
        string? Record,
        string? Compare,
        bool CompileWork,
        bool Json,
        bool Plan,
        ulong? Seed,
        int? Lines,
        int? Actions
    ) {
        // The options that judge test worlds alone.
        public string? WorldOnly => (Reproduce ? "--reproduce" : ((Workers is not null) ? "--workers" : ((Record is not null) ? "--record" : ((Compare is not null) ? "--compare" : null))));
        // The options that draw a disclosure fixture's fuzz alone.
        public string? FixtureOnly => ((Seed is not null) ? "--seed" : ((Lines is not null) ? "--lines" : ((Actions is not null) ? "--actions" : null)));
    }

    /// <summary>Runs <c>puck test</c> over the test worlds, canaries and disclosure fixtures under
    /// <paramref name="paths"/> as the verb does, for a host that runs tests in its own process (the local Operator). The
    /// report goes to standard output and error, as the verb's does.</summary>
    /// <param name="paths">The proofs, or directories holding them, all run as one set.</param>
    /// <param name="filters">The <c>--filter</c> globs; empty for every proof.</param>
    /// <param name="reproduce">Whether recorded input must reproduce every test world's authority (<c>--reproduce</c>).</param>
    /// <param name="jobs">The most World processes run at once (<c>--jobs</c>).</param>
    /// <returns>The verb's exit code: 0 pass, 1 fail, 2 refused.</returns>
    public static int Run(IReadOnlyList<string> paths, IReadOnlyList<string> filters, bool reproduce, int jobs) => Run(
        cancellationToken: CancellationToken.None,
        options: new TestOptions(Actions: null, CacheDirectory: null, Compare: null, CompileWork: false, Filters: [.. filters], GpuJobs: CanaryGpuJobs.Default,
            Jobs: jobs, Json: false, Keep: null, Lines: null, Paths: paths, Plan: false, Record: null, Reproduce: reproduce, Seed: null, Workers: null, WorldArtifact: null)
    );
    /// <summary>Creates the <c>test</c> verb.</summary>
    /// <returns>The command.</returns>
    public static Command Create() {
        var pathArgument = new Argument<string[]>(name: "paths") {
            Arity = ArgumentArity.OneOrMore,
            Description = "Each a .puck source (its test blocks, and the disclosure fixture beside it), a test-world document, a <stem>.disclosure.json fixture, a canary directory or its canary.json, or a directory swept for all of them; every path's proofs run as one set.",
        };
        var filterOption = new Option<string[]>(name: "--filter") { Description = "Run only the test worlds whose generated or authored test name, the canaries whose id, and the fixtures whose name matches a glob (* and ?); repeat to select alternatives. Reports the skipped count; no match refuses." };
        var planOption = new Option<bool>(name: "--plan") { Description = "Print what the selection would run — each test world, each canary's legs, World boots and ceiling, each fixture's variants — and build and boot nothing. Every canary manifest is still strictly loaded." };
        var jobsOption = CliOptions.Jobs(defaultValue: TestScheduler.DefaultJobs, description: "Maximum World processes at once across every proof. A test-world worker process stays alive across its scenarios and boots each one fresh. Reports keep authored order.").DescribedDefault(description: "half the logical processors, from 1 to 2");
        var gpuJobsOption = CanaryGpuJobs.Create();
        var keepOption = new Option<string?>(name: "--keep") { Description = "Run in this directory instead of a scratch one and keep it: every generated test world, staged fixture world, canary leg, transcript, export and manifest, so a failing proof is a world the ordinary tools can open." };
        var worldArtifactOption = new Option<string?>(name: "--world-artifact") { Description = "Boot this already-built Puck.World.dll, such as a producer-built package's, instead of the build of src/Puck.World kept for this checkout's sources. Never builds the World." };
        var cacheOption = new Option<string?>(name: "--cache-dir") { Description = "Override the device-cache root every test-world and fixture worker shares. Absent uses the ordinary per-user Puck caches." };
        var reproduceOption = new Option<bool>(name: "--reproduce") { Description = "Test worlds: restore each scenario's starting checkpoint in place and replay its recorded input, requiring identical per-tick authority hashes, machine cores and final state exports without another boot." };
        var workersOption = new Option<string?>(name: "--workers") { Description = "Test worlds: run every scenario once per worker count in this comma-separated list (Puck.World --workers; 0 is the machine's logical processor count), each a full authored host run, and require every count's per-tick authority hashes, delivered snapshot entries, exports and crossing log to match. Example: --workers 1,2,0." };
        var recordOption = new Option<string?>(name: "--record") { Description = "Test worlds: write each world's per-tick authority hashes, delivered snapshot entries, exports and crossing log (from the first worker count) under <dir>/<world>, replacing an earlier recording. A lane-local before-and-after oracle: keep it in scratch, never commit it." };
        var compareOption = new Option<string?>(name: "--compare") { Description = "Test worlds: require each world's per-tick authority hashes, delivered snapshot entries, exports and crossing log to match the recording --record wrote under <dir>/<world>." };
        var compileWorkOption = new Option<bool>(name: "--compile-work") { Description = "Report the compile work, allocation and kept record publication of preparing the selection." };
        var seedOption = CliOptions.OptionalCount(description: "Disclosure fixtures: draw the fuzzer's inputs from this seed instead of the fixture's.", minimum: 0UL, name: "--seed");
        var linesOption = CliOptions.OptionalCount(description: "Disclosure fixtures: draw this many console lines for the observed seat instead of the fixture's count.", minimum: 1, name: "--lines");
        var actionsOption = CliOptions.OptionalCount(description: "Disclosure fixtures: draw this many actions for each observed session instead of the fixture's count.", minimum: 1, name: "--actions");
        var jsonOption = CliOptions.Json(description: "Write one JSON object per proof (kind world, canary or disclosure; its name, path, verdict and artifacts, and each kind's own counts) and one of totals; with --plan, one per planned proof and one of totals. Every text line goes to standard error.");
        var command = new Command(
            description: "Prove behaviour by booting the real World: run test worlds, canary proofs and disclosure fixtures, and exit 1 if any proof fails.",
            name: Verb
        ) {
            pathArgument,
            filterOption,
            planOption,
            jobsOption,
            gpuJobsOption,
            keepOption,
            worldArtifactOption,
            cacheOption,
            reproduceOption,
            workersOption,
            recordOption,
            compareOption,
            compileWorkOption,
            seedOption,
            linesOption,
            actionsOption,
            jsonOption,
        };

        _ = command.Examples(
            "puck test worlds/debug/auction-tests.puck --plan",
            "puck test worlds/debug/auction-tests.puck --filter \"*highest*\""
        );
        command.Detail(detail: """
            A path names proofs of three kinds, and every path's proofs run as one set, under one build of Puck.World (or
            --world-artifact) and one scheduler that starts at most --jobs World processes at once, at most --gpu-jobs
            of them on the GPU:

              test world   a .puck source's test blocks (or an authored world carrying a schedule and verdict rows) or
                           a test-world document. It boots headless and unpaced to the tick its schedule section
                           declares its state export at, and each verdict row of that export prints with the gate it
                           claims and the values it saw. Several sources share one compile session, so the modules
                           they share compose once.
              canary       a directory holding canary.json (or the file). Its positive leg must show a behaviour, its
                           discriminating leg must not, and the positive observations must turn red against the
                           discriminating leg's transcript. Each leg boots the World (or Puck.Launcher.Stub, built
                           once) from fresh state; the runner closes every script with wire.errors and quit, and kills
                           a leg only at its manifest's timeoutSeconds. A manifest declaring exclusive runs each leg
                           alone; a windowed leg or one requiring gpu holds a GPU slot.
              disclosure   a <stem>.disclosure.json fixture, or the .puck world it sits beside. One headless world
                           boots per variant (and the first variant again, the control), identical but for the hidden
                           state each variant's operator steps author; every non-operator principal is driven with the
                           same inputs, and each principal's whole received stream is compared across the variants. A
                           difference is a leak, named by where the streams first part and every door whose answers
                           differ.

            A directory holding canary.json is that canary; any other directory is swept for every kind, skipping worlds
            that carry neither tests nor a schedule. --plan prints what would run and builds nothing. --reproduce,
            --workers, --record and --compare judge test worlds; --seed, --lines and --actions redraw a fixture's fuzz;
            each refuses a selection without its kind.

            Exit codes: 0 every proof passed; 1 a proof failed (a failing verdict, a reproduction, worker count or
            recording that disagreed, a canary that did not hold, a disclosure leak); 2 refused (usage, a selection of
            nothing, a source that does not compile, a manifest or fixture that does not load, a build or boot refusal, a
            leg that did not finish, a disclosure run that set up something other than its fixture or whose control
            disagreed, an environment that could not run a canary, or a missing recording).
            """);
        command.SetAction(action: (parseResult, cancellationToken) => Task.FromResult(result: Run(
            cancellationToken: cancellationToken,
            options: new TestOptions(
                Actions: parseResult.GetValue(option: actionsOption),
                CacheDirectory: parseResult.GetValue(option: cacheOption),
                Compare: parseResult.GetValue(option: compareOption),
                CompileWork: parseResult.GetValue(option: compileWorkOption),
                Filters: (parseResult.GetValue(option: filterOption) ?? []),
                GpuJobs: parseResult.GetValue(option: gpuJobsOption),
                Jobs: parseResult.GetValue(option: jobsOption),
                Json: parseResult.GetValue(option: jsonOption),
                Keep: parseResult.GetValue(option: keepOption),
                Lines: parseResult.GetValue(option: linesOption),
                Paths: (parseResult.GetValue(argument: pathArgument) ?? []),
                Plan: parseResult.GetValue(option: planOption),
                Record: parseResult.GetValue(option: recordOption),
                Reproduce: parseResult.GetValue(option: reproduceOption),
                Seed: parseResult.GetValue(option: seedOption),
                WorldArtifact: parseResult.GetValue(option: worldArtifactOption),
                Workers: parseResult.GetValue(option: workersOption)
            )
        )));

        return command;
    }

    private static int Run(TestOptions options, CancellationToken cancellationToken) {
        using var records = CliJsonLines.Open(json: options.Json);

        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var repositoryRoot)) {
            return CliExit.Refuse(verb: Verb, what: Environment.CurrentDirectory, why: "is not inside the Puck repository.");
        }
        if (!TryParseLegs(legs: out var legs, reason: out var legsReason, workers: options.Workers)) {
            return CliExit.Refuse(verb: Verb, what: "--workers", why: legsReason!);
        }
        if (options.Keep is null) {
            using var run = RunDirectory.Create(prefix: ScratchPrefix);

            return run.Conclude(exitCode: RunIn(cancellationToken: cancellationToken, legs: legs, options: options, records: records, repositoryRoot: repositoryRoot, runDirectory: run.Path));
        }

        var kept = Path.GetFullPath(path: options.Keep);

        try {
            _ = Directory.CreateDirectory(path: kept);
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)) {
            return CliExit.Refuse(verb: Verb, what: $"--keep {kept}", why: $"could not be created: {exception.Message.ReplaceLineEndings(replacementText: " ")}");
        }

        try {
            return RunIn(cancellationToken: cancellationToken, legs: legs, options: options, records: records, repositoryRoot: repositoryRoot, runDirectory: kept);
        } finally {
            Console.WriteLine(value: $"test: every generated world, leg, transcript, export and manifest kept under {kept}");
        }
    }
    // One run of the verb inside runDirectory: the --keep directory, or a run directory the caller concludes with the exit
    // code this returns.
    private static int RunIn(TestOptions options, IReadOnlyList<TestLeg> legs, string repositoryRoot, string runDirectory, CliJsonLines? records, CancellationToken cancellationToken) {
        var preparation = new WorldBootWork();
        using var attribution = WorldBootWork.Attribute(work: preparation);
        TestSelection selection;
        var disclosures = new List<TestDisclosure>();

        using ((options.CompileWork ? new CompilationMeasurement() : null)) {
            if (!TrySelect(filters: [.. options.Filters.Select(selector: static pattern => new CliGlob(glob: pattern))], generatedDirectory: Path.Combine(path1: runDirectory, path2: "generated"),
                paths: options.Paths, repositoryRoot: repositoryRoot, selection: out selection, what: out var what, why: out var why)) {
                return CliExit.Refuse(verb: Verb, what: what, why: why);
            }

            foreach (var fixture in selection.Disclosures) {
                if (!TryPrepareDisclosure(actions: options.Actions, disclosure: out var disclosure, fixturePath: fixture, lines: options.Lines, runDirectory: runDirectory, seed: options.Seed, why: out var unprepared)) {
                    return CliExit.Refuse(verb: Verb, what: CliPaths.ToDisplay(fullPath: fixture), why: unprepared);
                }

                disclosures.Add(item: disclosure!);
            }
        }

        Console.WriteLine(value: $"test: selected {selection.Worlds.Count} test world(s), {selection.Canaries.Count} canar{((selection.Canaries.Count == 1) ? "y" : "ies")} and {disclosures.Count} disclosure fixture(s); skipped {selection.Filtered} by --filter.");
        if (selection.IsEmpty) {
            return CliExit.Empty(selection: ((options.Filters.Length > 0) ? "--filter" : string.Join(separator: " ", values: options.Paths)), verb: Verb, why: "selects no test world, canary or disclosure fixture");
        }
        if ((options.WorldOnly is { } worldOnly) && (selection.Worlds.Count == 0)) {
            return CliExit.Refuse(verb: Verb, what: worldOnly, why: "judges test worlds, and the selection holds none.");
        }
        if ((options.FixtureOnly is { } fixtureOnly) && (disclosures.Count == 0)) {
            return CliExit.Refuse(verb: Verb, what: fixtureOnly, why: "redraws a disclosure fixture's fuzz, and the selection holds none.");
        }
        if (selection.Worlds.Count > 0) {
            Console.WriteLine(value: $"test: preparation worlds={selection.Worlds.Count} compiles={preparation.Read(kind: WorldBootWork.Compiles)} compositions={preparation.Read(kind: WorldBootWork.Compositions)} shared={preparation.Read(kind: WorldBootWork.CompositionsShared)}");
        }

        var costs = selection.Canaries.Select(selector: CanaryRun.Cost).ToArray();
        var parallelism = Math.Max(val1: 1, val2: Math.Min(val1: options.Jobs, val2: selection.Worlds.Count));
        var batches = Enumerable.Range(start: 0, count: selection.Worlds.Count).GroupBy(keySelector: index => (index % parallelism)).Select(selector: static chunk => chunk.ToArray()).ToArray();

        if (options.Plan) {
            return Plan(batches: batches.Length, costs: costs, disclosures: disclosures, legs: legs, records: records, selection: selection, worldArtifact: options.WorldArtifact);
        }
        if (!TryResolveArtifact(artifact: out var artifact, lease: out var lease, repositoryRoot: repositoryRoot, runDirectory: runDirectory, spirv: selection.Canaries.Any(predicate: static manifest => (manifest.BootShape == CanaryBootShape.Windowed)), worldArtifact: options.WorldArtifact)) {
            return CliExit.Refused;
        }

        // The build stays pinned against pruning while the run's processes boot from it.
        using var held = lease;
        string? stub = null;

        if (selection.Canaries.Any(predicate: static manifest => (manifest.BootShape == CanaryBootShape.Stub)) && !CanaryRun.TryBuildStub(artifact: out stub, error: out var stubError, repositoryRoot: repositoryRoot, runDirectory: runDirectory)) {
            return CliExit.Refuse(verb: Verb, what: "Puck.Launcher.Stub", why: stubError);
        }

        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token: cancellationToken);
        var tally = new CanaryRun.CanaryTally();
        var context = new CanaryRun.CanaryContext(Cancellation: cancellation.Token, RunDirectory: runDirectory, StubArtifact: stub, Tally: tally, WorldArtifact: artifact!);
        // A leg is recorded for comparison whenever something compares it: another worker count, or a recording.
        var recorded = ((legs.Count > 1) || (legs[0].Workers is not null) || (options.Record is not null) || (options.Compare is not null));
        // WorldLaunch holds heavy work only across live workers, after admission; parallel workers share that hold.
        var heavy = (selection.Worlds.Count > 1);
        var batchPassed = new bool[legs.Count, batches.Length];
        var disclosureRan = new bool[disclosures.Count];
        var canaryLegs = new CanaryRun.CanaryLegRun?[selection.Canaries.Count, 2];
        // Each worker count's window, from its first batch's start to its last batch's end.
        var phases = new (long Started, long Ended)[legs.Count];
        var batchPhases = new Dictionary<TestWork, int>();
        var work = new List<TestWork>();

        // Each worker count is its own phase, so a count's wall time is its own; the canaries and fixtures run beside the
        // first.
        for (var legIndex = 0; (legIndex < legs.Count); legIndex++) {
            var (leg, phase) = (legs[legIndex], legIndex);

            for (var batch = 0; (batch < batches.Length); batch++) {
                var (chunk, indices) = (batch, batches[batch]);
                var item = new TestWork {
                    Name = $"test worlds batch {chunk} ({leg.Label})",
                    Phase = phase,
                    Run = () => batchPassed[phase, chunk] = RunBatch(artifact: artifact!, cacheDirectory: options.CacheDirectory, cancellationToken: cancellation.Token, chunk: chunk, heavy: heavy, indices: indices, leg: leg,
                        record: recorded, reproduce: options.Reproduce, runDirectory: runDirectory, verifyHash: ((phase == 0) && (leg.Workers is not null)), worlds: selection.Worlds),
                };

                batchPhases[item] = phase;
                work.Add(item: item);
            }
        }
        for (var index = 0; (index < selection.Canaries.Count); index++) {
            var (manifest, proof) = (selection.Canaries[index], index);

            foreach (var side in ((int[])[0, 1])) {
                work.Add(item: new TestWork {
                    Exclusive = manifest.Exclusive,
                    Gpu = manifest.UsesGpu,
                    Name = $"canary {manifest.Id} {((side == 0) ? manifest.Positive : manifest.Discriminating).Name}",
                    Run = () => canaryLegs[proof, side] = CanaryRun.RunLeg(context: context, discriminating: (side == 1), manifest: manifest),
                });
            }
        }
        for (var index = 0; (index < disclosures.Count); index++) {
            var (disclosure, fixture) = (disclosures[index], index);

            work.Add(item: new TestWork {
                Name = $"disclosure {disclosure.Name}",
                Run = () => disclosureRan[fixture] = RunDisclosure(artifact: artifact!, cacheDirectory: options.CacheDirectory, cancellationToken: cancellation.Token, disclosure: disclosure),
            });
        }

        var canaries = new TestCanaryReport(costs: costs, legs: canaryLegs, records: records);

        Console.WriteLine(value: $"test: {work.Count} piece(s) of World work, up to {options.Jobs} World process(es) and {options.GpuJobs} on the GPU at once.");
        _ = Puck.Hosting.ReadingHistory.Start();
        try {
            TestScheduler.Run(
                cancellation: cancellation,
                capacity: new TestCapacity(GpuLegs: options.GpuJobs, Processes: options.Jobs),
                completed: (item, elapsed) => {
                    Console.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"test: {item.Name} ended in {elapsed.TotalSeconds:0.0}s"));
                    if (batchPhases.TryGetValue(key: item, value: out var phase)) {
                        phases[phase].Ended = Stopwatch.GetTimestamp();
                    }

                    canaries.ReportReady();
                },
                started: item => {
                    if (batchPhases.TryGetValue(key: item, value: out var phase) && (phases[phase].Started == 0)) {
                        phases[phase].Started = Stopwatch.GetTimestamp();
                    }
                },
                work: work
            );
        } catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            return CliExit.Refuse(verb: Verb, what: "the run", why: "was cancelled; every World process it started has been stopped.");
        }

        if (cancellation.IsCancellationRequested) {
            return CliExit.Refuse(verb: Verb, what: "the run", why: "was cancelled; every World process it started has been stopped.");
        }
        foreach (var (leg, index) in legs.Select(selector: static (leg, index) => (leg, index)).Where(predicate: static pair => (pair.leg.Workers is not null))) {
            Console.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"test: {leg.Label} ran {selection.Worlds.Count} world(s) in {Stopwatch.GetElapsedTime(startingTimestamp: phases[index].Started, endingTimestamp: phases[index].Ended).TotalSeconds:F1} s ({Puck.Hosting.QuietWindow.Since(from: phases[index].Started, to: phases[index].Ended).Stamp})"));
        }

        var worlds = ReportWorlds(batches: batches.Length, batchPassed: batchPassed, compare: options.Compare, legs: legs, recorded: recorded, records: records, record: options.Record, reproduce: options.Reproduce, runDirectory: runDirectory, worlds: selection.Worlds);
        var fixtures = ReportDisclosures(disclosures: disclosures, ran: disclosureRan, records: records);

        if (selection.Canaries.Count > 0) {
            CanaryRun.PrintCounts(costs: costs, legs: [.. canaryLegs.Cast<CanaryRun.CanaryLegRun?>().OfType<CanaryRun.CanaryLegRun>()], tally: tally);
        }

        return Conclude(canaries: canaries, compare: options.Compare, fixtures: fixtures, legs: legs, records: records, reproduce: options.Reproduce, selection: selection, worlds: worlds);
    }

    // What one kind of proof concluded: whether any refused, failed or (for test worlds) diverged, and what it counted.
    private readonly record struct TestOutcome(int Count, bool Refused, bool Failed, bool Diverged = false, int Boots = 0, ulong Ticks = 0UL, int Leaks = 0);

    // Each test world's report, in authored order, from the batch legs its workers wrote.
    private static TestOutcome ReportWorlds(IReadOnlyList<TestWorld> worlds, IReadOnlyList<TestLeg> legs, int batches, bool[,] batchPassed, string runDirectory, bool reproduce, bool recorded, string? record, string? compare, CliJsonLines? records) {
        var boots = 0;
        var ticks = 0UL;
        var refused = batchPassed.Cast<bool>().Any(predicate: static passed => !passed);
        var failed = false;
        var diverged = false;

        for (var index = 0; (index < worlds.Count); index++) {
            var worldDirectory = WorldDirectory(index: index, runDirectory: runDirectory);
            var verdict = RunWorld(boots: out var worldBoots, error: Console.Error, leg: legs[0].Name, output: Console.Out, reproduce: reproduce, test: worlds[index], ticks: out var worldTicks, worldDirectory: worldDirectory);
            var comparedVerdict = 0;

            boots += worldBoots;
            ticks += worldTicks;
            refused |= (verdict == CliExit.Refused);
            failed |= (verdict == CliExit.Failed);
            if (recorded && (verdict != CliExit.Refused)) {
                comparedVerdict = CompareAndRecord(compare: compare, error: Console.Error, legs: legs, output: Console.Out, record: record, test: worlds[index], worldDirectory: worldDirectory);
                refused |= (comparedVerdict == CliExit.Refused);
                diverged |= (comparedVerdict == CliExit.Failed);
            }

            records?.Write(record: new JsonObject {
                ["kind"] = "world",
                ["world"] = worlds[index].Name,
                ["path"] = CliPaths.ToDisplay(fullPath: worlds[index].Path),
                ["verdict"] = Verdict(code: verdict),
                ["comparison"] = (recorded ? Verdict(code: comparedVerdict) : null),
                ["hostBoots"] = worldBoots,
                ["exportedTicks"] = worldTicks,
                ["artifacts"] = CliPaths.ToDisplay(fullPath: worldDirectory),
            });
        }

        if (worlds.Count > 0) {
            Console.WriteLine(value: $"test: work processes={(batches * legs.Count)} host-boots={boots} world-runs={worlds.Count} exported-authority-ticks={ticks}");
        }

        return new TestOutcome(Boots: boots, Count: worlds.Count, Diverged: diverged, Failed: failed, Refused: refused, Ticks: ticks);
    }
    // Each fixture's verdict, in authored order.
    private static TestOutcome ReportDisclosures(IReadOnlyList<TestDisclosure> disclosures, bool[] ran, CliJsonLines? records) {
        var refused = false;
        var failed = false;
        var leaks = 0;

        for (var index = 0; (index < disclosures.Count); index++) {
            var verdict = JudgeDisclosure(disclosure: disclosures[index], leaks: out var told, ran: ran[index]);

            leaks += told;
            refused |= (verdict == CliExit.Refused);
            failed |= (verdict == CliExit.Failed);
            records?.Write(record: new JsonObject {
                ["kind"] = "disclosure",
                ["fixture"] = disclosures[index].Name,
                ["path"] = CliPaths.ToDisplay(fullPath: disclosures[index].Fixture),
                ["verdict"] = Verdict(code: verdict),
                ["variants"] = (disclosures[index].Variants.Count - 1),
                ["leaks"] = told,
                ["artifacts"] = CliPaths.ToDisplay(fullPath: disclosures[index].Directory),
            });
        }

        return new TestOutcome(Count: disclosures.Count, Failed: failed, Leaks: leaks, Refused: refused);
    }

    // Prints each canary proof whole, in authored order, as soon as both its legs and every proof before it are in, so a
    // long run shows its progress while reports keep their order.
    private sealed class TestCanaryReport(IReadOnlyList<CanaryRun.CanaryCost> costs, CanaryRun.CanaryLegRun?[,] legs, CliJsonLines? records) {
        private readonly List<string> m_failed = [];
        private readonly List<string> m_unsupported = [];

        private int m_reported;

        public int Count => costs.Count;
        public IReadOnlyList<string> Failed => m_failed;
        public bool Refused { get; private set; }
        public IReadOnlyList<string> Unsupported => m_unsupported;

        public void ReportReady() {
            while ((m_reported < costs.Count) && (legs[m_reported, 0] is { } positive) && (legs[m_reported, 1] is { } discriminating)) {
                var manifest = costs[m_reported].Manifest;
                var verdict = CanaryRun.Report(discriminating: discriminating, manifest: manifest, positive: positive);

                Refused |= verdict.Refused;
                if (verdict.Unsupported is { } unsupported) {
                    m_unsupported.Add(item: $"{manifest.Id}: {unsupported}");
                } else if (!verdict.Passed && !verdict.Refused) {
                    m_failed.Add(item: manifest.Id);
                }

                records?.Write(record: new JsonObject {
                    ["kind"] = "canary",
                    ["canary"] = manifest.Id,
                    ["path"] = CliPaths.ToDisplay(fullPath: manifest.DirectoryPath),
                    ["verdict"] = (verdict.Refused ? "refused" : (verdict.Passed ? "pass" : "fail")),
                    ["positive"] = CanaryRun.Outcome(leg: positive),
                    ["discriminating"] = CanaryRun.Outcome(leg: discriminating),
                    ["artifacts"] = CliPaths.ToDisplay(fullPath: Path.GetDirectoryName(path: positive.RunDirectory)!),
                });
                m_reported++;
            }
        }
    }

    // The closing lines and totals: refused when any proof refused, failed when any failed, otherwise a pass naming what
    // held.
    private static int Conclude(TestSelection selection, IReadOnlyList<TestLeg> legs, TestOutcome worlds, TestOutcome fixtures, TestCanaryReport canaries, bool reproduce, string? compare, CliJsonLines? records) {
        var refused = (worlds.Refused || fixtures.Refused || canaries.Refused);
        var failed = (worlds.Failed || worlds.Diverged || fixtures.Failed || (canaries.Failed.Count > 0));

        records?.Write(record: new JsonObject {
            ["worlds"] = worlds.Count,
            ["canaries"] = canaries.Count,
            ["disclosures"] = fixtures.Count,
            ["verdict"] = (refused ? "refused" : (failed ? "fail" : "pass")),
            ["diverged"] = worlds.Diverged,
            ["hostBoots"] = worlds.Boots,
            ["exportedTicks"] = worlds.Ticks,
            ["leaks"] = fixtures.Leaks,
        });
        foreach (var reason in canaries.Unsupported) {
            Console.Error.WriteLine(value: $"UNSUPPORTED: {reason}");
        }
        if (worlds.Diverged) {
            Console.Error.WriteLine(value: "FAIL: a world's authority hashes, snapshot entries, exports or crossing log differed between worker counts or from its recording.");
        }
        if (worlds.Failed) {
            Console.Error.WriteLine(value: "FAIL: one or more test worlds did not pass — a failing verdict, or a step whose recorded outcome was not the one it declared.");
        }
        if (canaries.Failed.Count > 0) {
            Console.Error.WriteLine(value: $"FAIL: {canaries.Failed.Count} canar{((canaries.Failed.Count == 1) ? "y" : "ies")} did not prove both their green leg and executable red leg: {string.Join(separator: ", ", values: canaries.Failed)}.");
        }
        if (fixtures.Failed) {
            Console.Error.WriteLine(value: $"FAIL: {fixtures.Leaks} principal stream(s) told a disclosure fixture's variants apart.");
        }
        if (refused) {
            return CliExit.Refuse(verb: Verb, what: "the run", why: ((canaries.Unsupported.Count > 0)
                ? "this environment could not exercise every selected canary, so the selection is not green."
                : "one or more proofs could not run or be judged; each refusal is named above."));
        }
        if (failed) {
            return CliExit.Failed;
        }

        if (selection.Worlds.Count > 0) {
            Console.WriteLine(value: (reproduce
                ? $"PASS: every verdict in {selection.Worlds.Count} test world(s) passed, and recorded inputs reproduced every authority from its checkpoint."
                : $"PASS: every verdict in {selection.Worlds.Count} test world(s) passed."));
            if (legs.Count > 1) {
                Console.WriteLine(value: $"PASS: every world's authority hashes, snapshot entries, exports and crossing log agreed at {string.Join(separator: ", ", values: legs.Select(selector: static leg => leg.Label))}.");
            }
            if (compare is { }) {
                Console.WriteLine(value: $"PASS: every world matched its recording under {Path.GetFullPath(path: compare)}.");
            }
        }
        if (canaries.Count > 0) {
            Console.WriteLine(value: $"PASS: all {canaries.Count} canary proof(s) held.");
        }
        if (fixtures.Count > 0) {
            Console.WriteLine(value: $"PASS: no observed principal could tell any variant of {fixtures.Count} disclosure fixture(s) apart.");
        }

        return CliExit.Success;
    }
    private static string Verdict(int code) => code switch { CliExit.Success => "pass", CliExit.Failed => "fail", _ => "refused" };
    // The authored run supplies verdicts; reproduction replays captured input inside its worker.
    private static int RunWorld(TestWorld test, string worldDirectory, string leg, TextWriter output, TextWriter error, bool reproduce, out int boots, out ulong ticks) {
        boots = 0;
        ticks = 0;
        var name = test.Name;
        var world = test.Path;

        output.WriteLine(value: $"test {name}: {world}");
        output.WriteLine(value: $"  artifacts: {Puck.Abstractions.PuckPaths.Slashed(path: worldDirectory)}");
        if (!TryReadSchedule(reason: out var scheduleReason, schedule: out var schedule, world: world)) {
            error.WriteLine(value: $"  REFUSED: {scheduleReason}");
            return CliExit.Refused;
        }
        var legDirectory = Path.Combine(path1: worldDirectory, path2: leg);
        var bootCount = Path.Combine(path1: legDirectory, path2: "host-boots");

        if (File.Exists(path: bootCount)) { boots = int.Parse(File.ReadAllText(path: bootCount), CultureInfo.InvariantCulture); }
        if (!TryReadBatchLeg(error: error, legDirectory: legDirectory, reading: out var reading, world: world)) { return CliExit.Refused; }
        ticks = reading!.Worlds.Aggregate(0UL, (total, row) => (total + row.ExportTick));
        var verdict = TestReconciliation.Judge(name: name, reading: reading, reason: out var judged, schedule: schedule!);

        if (verdict == TestReconciliationVerdict.Unmeasured) { error.WriteLine(value: $"  REFUSED: {judged}"); return CliExit.Refused; }
        if (verdict == TestReconciliationVerdict.Unexpected) { error.WriteLine(value: $"  OUTCOME: {judged}"); }
        if (reproduce) {
            var proof = Path.Combine(path1: legDirectory, path2: AuthoritiesFile);

            if (!File.Exists(path: proof) || (JsonNode.Parse(File.ReadAllText(path: proof)) is not JsonArray { Count: > 0 } rows) ||
                reading.Worlds.Any(predicate: world => !rows.Any(predicate: row => (row?["world"]?.GetValue<string>() == world.World)))) {
                error.WriteLine(value: "  REFUSED: missing checkpoint reproduction.");
                return CliExit.Refused;
            }
            if (rows.Any(predicate: row => (row?["divergence"]?.GetValue<int>() != -1))) {
                error.WriteLine(value: "  FAIL: recorded input did not reproduce the authority from its checkpoint.");
                return CliExit.Failed;
            }
        }
        var reported = Report(name, reading, test.Expectations, output, error);

        return ((reported != CliExit.Success) ? reported : ((verdict == TestReconciliationVerdict.Unexpected) ? CliExit.Failed : CliExit.Success));
    }
    private static int Report(string name, TestReading reading, IReadOnlyList<WorldTestForeign> expectations, TextWriter output, TextWriter error) {
        // An expectation about a sibling document is judged by the instance a crossing started. A run that started none
        // has nothing to read it from, and the claim failed: the crossing it judges never happened.
        var unjudged = expectations
            .Where(predicate: expectation => !reading.Worlds.Any(predicate: world => (world.Document == expectation.Document)))
            .ToList();
        var total = (reading.Worlds.Sum(selector: static world => world.Verdicts.Count) + unjudged.Count);

        if (total == 0) {
            error.WriteLine(value: $"  REFUSED: {name} declares no verdict row — a test world with nothing to answer is a usage error, not a pass.");

            return CliExit.Refused;
        }

        var failures = unjudged.Count;

        foreach (var expectation in unjudged) {
            error.WriteLine(value: $"  {expectation.Document}/{expectation.Row}: fail gate=\"{expectation.Gate}\" — the run started no instance of '{expectation.Document}', so the crossing this claim judges never happened.");
        }

        foreach (var (world, verdict) in reading.Verdicts) {
            var line = $"  {world.Label}{verdict.Name}: {WorldVerdict.Describe(status: verdict.Judged)} gate=\"{verdict.Gate}\" saw=[{string.Join(
                separator: " ",
                values: verdict.Saw
            )}]{Stamp(verdict: verdict)}";

            if (WorldVerdict.IsPass(status: verdict.Judged)) {
                output.WriteLine(value: line);
            } else {
                failures++;

                error.WriteLine(value: line);
            }
        }

        foreach (var submission in reading.Submissions) {
            if (submission.Outcome != WorldScheduleSection.OutcomeSubmitted) {
                error.WriteLine(value: $"  submission tick={submission.Tick} {submission.Principal}: {submission.Outcome} {submission.Command}{((submission.Detail is { } detail)
                    ? $" — {detail}"
                    : string.Empty)}");
            }
        }

        foreach (var echo in reading.Echoes) {
            if (echo.Rejected) {
                error.WriteLine(value: $"  refusal: {echo.Message}");
            }
        }

        output.WriteLine(value: $"  {(total - failures)}/{total} verdict(s) passed at export tick {reading.ExportTick}{((reading.Worlds.Count > 1)
            ? $" across {reading.Worlds.Count} world(s)"
            : string.Empty)}.");

        return ((failures == 0)
            ? CliExit.Success
            : CliExit.Failed
        );
    }
    // The firing stamp, named on the verdict's own line: the tick a rule wrote the row, or the status that reached a
    // verdict cell without one.
    private static string Stamp(TestVerdict verdict) => (verdict.Fired
        ? string.Create(
            provider: CultureInfo.InvariantCulture,
            handler: $" firedTick={verdict.FiredTick!.Value}"
        )
        : ((verdict.Status == WorldVerdict.NotEvaluated)
            ? string.Empty
            : string.Create(
                provider: CultureInfo.InvariantCulture,
                handler: $" (status {verdict.Status} with no firing stamp — no rule effect ever wrote this row)"
            )
        )
    );
    // The export tick and the simulation rate come from the document's own text rather than a composed load: the
    // schedule and the rate are the two things this verb needs before it can boot anything, and composing a document
    // that names a basis is the host's job, not the runner's.
    private static bool TryReadSchedule(string world, out TestSchedule? schedule, out string? reason) {
        var rateHz = WorldDefinition.UnauthoredSimulationRateHz;

        schedule = null;
        reason = null;

        JsonNode? document;

        try {
            document = JsonNode.Parse(utf8Json: File.ReadAllBytes(path: world));
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or JsonException)) {
            reason = $"{world} could not be read: {exception.Message.ReplaceLineEndings(replacementText: " ")}";

            return false;
        }

        if (document is not JsonObject root) {
            reason = $"{world} is not a JSON object.";

            return false;
        }

        if (root[propertyName: "simulation"]?[propertyName: "rateHz"] is { } authoredRate) {
            rateHz = authoredRate.GetValue<int>();
        }

        if (root[propertyName: "schedule"] is not JsonObject section) {
            reason = $"{world} authors no schedule section — puck test boots a world to the export tick its own schedule declares, so a world without one has nothing for this verb to do.";

            return false;
        }

        var settle = (section[propertyName: "settleTicks"]?.GetValue<int>() ?? 0);
        var declared = new List<TestScheduleRow>();
        var last = 0UL;

        if (section[propertyName: "rows"] is JsonArray rows) {
            foreach (var row in rows) {
                if (row is not JsonObject entry) {
                    continue;
                }

                var tick = (entry[propertyName: "tick"]?.GetValue<ulong>() ?? 0UL);

                if (!Enum.TryParse(
                    ignoreCase: true,
                    result: out WorldScheduleExpectation expect,
                    value: (entry[propertyName: "expect"]?.GetValue<string>() ?? nameof(WorldScheduleExpectation.Submitted))
                )) {
                    reason = $"{world} schedule.rows declares an expect the runner does not know — the host would have refused it at boot.";

                    return false;
                }

                // The submitted line, not the authored one: a row addressing a sibling world carries that world as
                // the trailing token its verb reads, and the manifest records what was submitted.
                declared.Add(item: new TestScheduleRow(
                    Command: WorldScheduleCommands.EffectiveCommand(row: new WorldScheduleRow(
                        Command: (entry[propertyName: "command"]?.GetValue<string>() ?? string.Empty),
                        Principal: (entry[propertyName: "principal"]?.GetValue<string>() ?? string.Empty),
                        Tick: tick,
                        World: entry[propertyName: "world"]?.GetValue<string>()
                    )),
                    Expect: expect,
                    Principal: (entry[propertyName: "principal"]?.GetValue<string>() ?? string.Empty),
                    Refusal: entry[propertyName: "refusal"]?.GetValue<string>(),
                    Tick: tick
                ));
                last = Math.Max(
                    val1: last,
                    val2: tick
                );
            }
        }

        schedule = new TestSchedule(
            ExportTick: (last + ((ulong)Math.Max(
                val1: settle,
                val2: 1
            ))),
            RateHz: rateHz,
            Rows: declared
        );

        return true;
    }
}
