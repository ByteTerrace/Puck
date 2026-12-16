using System.CommandLine;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Abstractions;
using Puck.Abstractions.Counting;
using Puck.Cli.Host;
using Puck.Cli.Sweep;
using Puck.Commands;
using Puck.Hosting.Telemetry;
using Puck.Maths;
using Puck.World;

namespace Puck.Cli.Bench;

/// <summary>
/// <c>puck bench route</c>: what a world costs to play, chapter by chapter. It boots fresh Worlds on each backend asked for
/// and plays a route through each in real time: a route the World plays itself (<c>world.benchmark</c>: a <c>routes</c> row
/// or a <c>.puck</c> source's test blocks, each a chapter), a sweep plan's tour, whose stops are its chapters and which this
/// verb walks, or the boot alone as one chapter. It writes one report (<c>report.json</c>, <c>puck.bench.v1</c>) whose runs,
/// loops and chapters every route shares, and for a World-played route its human-readable page (<c>summary.md</c>);
/// <c>puck bench compare</c> compares two reports, and <c>puck measure</c> judges a timing change over interleaved pairs.
/// </summary>
/// <remarks>Without <c>--route</c> it runs the standing set (<see cref="StandingLegs"/>). A leg the World cannot play (a
/// seat count past its seats) is reported unrun with the World's own reason.</remarks>
public static partial class RouteBenchmarks {
    private const string Verb = "bench route";
    private const string ServeVerb = "bench serve";
    private const string FoldVerb = "bench fold";
    /// <summary>The route that is the World's own boot, measured as one chapter.</summary>
    public const string BootRoute = "boot";
    // Seconds the verb's own budget outlasts the run's wall-time limit: the boot, the renderer's readiness and the
    // collection, so a run that passes its limit ends itself and leaves its partial report before this verb gives up.
    private const int BudgetGraceSeconds = 240;
    private const int DefaultTimeoutSeconds = 600;
    // The most loops world.benchmark plays; the World refuses more.
    private const int MaxLoops = 16;
    private const int MaxSeats = 4;
    private const string GalleryRoute = "gallery";
    private const string GalleryQuickRoute = "gallery-quick";
    // What world.benchmark answers while a route waits for the navigation it plans over, and while a run plays.
    private const string PreparingPrefix = "[world.benchmark: preparing";
    private const string PlayingPrefix = "[world.benchmark: playing";
    // What world.benchmark answers for a seat count it cannot play.
    private const string SeatsMarker = " seats needs seat ";
    internal static readonly TimeSpan BootTimeout = TimeSpan.FromSeconds(seconds: 120);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(seconds: 1);
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(seconds: 15);
    // How long a client of a remote authority may take for its seat's body to be handed over and delivered.
    private static readonly TimeSpan RemoteTimeout = TimeSpan.FromSeconds(seconds: 120);

    // One route a leg plays in its World: the name its run is reported under, and the route.
    private sealed record Play(string Name, string Route);

    // One World a run boots, and the routes it plays one after another: the backend (null headless), the remote
    // authority its seat joins (null in process, "local" or "issued" for a listening World this verb starts beside it, or an
    // ip:port), and the seats it plays on.
    private sealed record Leg(string Name, WorldBackendPreference? Backend, string? Remote, int Seats, IReadOnlyList<Play> Plays);

    private sealed class RouteOptions {
        public readonly Option<string> World = new("--world") { DefaultValueFactory = _ => CliPaths.OfficialWorld, Description = $"The world's asset package folder, .puck source or .world.json document (default {CliPaths.OfficialWorld}). A player install's package (its world folder) and its Puck.World.dll (--world-artifact) run the release a player runs." };
        public readonly Option<string?> Route = new("--route") { Description = $"The route: the name of a `routes` row of the world's document, or a .puck source whose test blocks are the route, which the World plays itself; a sweep plan (.json) whose tour's stops are the chapters, which this verb walks; or {BootRoute}, the boot alone as one chapter. Omitted runs the standing set." };
        public readonly Option<string[]> Chapters = new("--chapter") { AllowMultipleArgumentsPerToken = true, Description = "Play only the chapters whose names start with this prefix; a tour takes several. Omitted plays every chapter in declaration order." };
        public readonly Option<string[]> Backends = new("--backend") { AllowMultipleArgumentsPerToken = true, Description = "Windowed graphics backends to play on, each in its own fresh World: directx and vulkan. Omitted plays both on Windows and vulkan elsewhere. Ignored with --headless." };
        public readonly Option<bool> Headless = new("--headless") { Description = "Play without a window or renderer: a World-played route reports the arrival, state hash and host iterations, and every reading that needs a renderer is absent. A tour plays headless only with --window." };
        public readonly Option<string[]> ConsoleSettings = new("--setting") { Description = "Console line applied before settling (repeatable), e.g. 'world.shadows low'; after the device profile on a World-played route. Recorded in conditions so comparisons never mix unlike settings." };
        public readonly Option<int> Samples = CliOptions.Count("--samples", "Fresh runs of every leg, each in its own World (1..100, default 1); each metric's median, p10 and p90 are taken over them.", 1, 1, 100);
        public readonly Option<int> Timeout = CliOptions.Count("--timeout-seconds", $"Each run's wall-time limit (1..7200, default {DefaultTimeoutSeconds}): a World-played run that passes it ends itself and keeps a partial report, and a route whose navigation is still baking after as long reports it never started and fails the verb; the verb waits a further {BudgetGraceSeconds} s for the boot and collection. A tour's World process is bounded by it alone.", 1, DefaultTimeoutSeconds, 7200);
        public readonly Option<int?> Width = CliOptions.OptionalCount<int>("--width", "Window width. Omitted with --height, the window opens at the device profile's frame bar (--frame-bar): 2560 by 1440 on the RTX 4070, 1920 by 1080 on the RTX 2060.", 1);
        public readonly Option<int?> Height = CliOptions.OptionalCount<int>("--height", "Window height; see --width.", 1);
        public readonly Option<string?> Cache = new("--cache-dir") { Description = "The mesh cache directory the World uses: a player install's prewarmed store plays as a player's does." };
        public readonly Option<string?> Artifact = new(MeasuredCommand.ArtifactOption) { Description = "A World build's Puck.World.dll to play in place of the checkout's own build, such as a player install's." };
        public readonly Option<string?> Output = new(MeasuredCommand.OutputOption) { Description = "Parent of a unique run directory that receives report.json (puck.bench.v1) and, for a World-played route, summary.md and each run's run.json and frames.csv; and every World's logs." };
        public readonly Option<bool> Json = new("--json") { Description = "Print the report (puck.bench.v1) on standard output, with the progress on standard error." };
        // A World-played route's.
        public readonly Option<string> Profile = new("--profile") { DefaultValueFactory = _ => "auto", Description = "The device profile a World-played route plays under, applied before the first chapter (`world.device-profile`): a name of the world's render.devices, auto (the one matching the adapter, the default) or none. Its quality table, memory bars and frame bar are the run's conditions, and the report names them. Its frame bar sizes every window --width and --height leave unsized." };
        public readonly Option<string?> Remote = new("--remote") { Description = "Play against a remote authority: local starts a listening World on this machine from a copy of the world staged in the run directory (its own federation key, admitting one remote player) and boots the measured World with --connect to it, signing with a key and a subject of its own; issued starts the same authority with an issuer and the measured World signs in through it, as a hosted world's player does; an ip:port connects to an authority already listening there, signing in with --authentication-config-file. Omitted plays with the authority in process." };
        public readonly Option<string?> Authentication = new("--authentication-config-file") { Description = "The sign-in configuration (the deployment's published world-authentication.json) the measured World joins --remote <ip:port> with." };
        public readonly Option<string?> Bundle = new("--pair-bundle") { Description = "The directory `puck bench serve` wrote on the authority's machine, copied here: with --remote <ip:port>, the measured World joins that authority with the bundle's delta, staged over this machine's copy of the world in the run directory, and the bundle's client key and the namespace it proves." };
        public readonly Option<int> Jitter = CliOptions.Count("--jitter-ms", "Delay, bunch and jitter every peer stream's delivery by up to this many milliseconds (0..2000, default 0) on a seeded schedule, on both the measured World and a local authority, reproducing a loaded host's or a WAN's delivery. Requires --remote.", 0, 0, 2000);
        public readonly Option<ulong> JitterSeed = CliOptions.Count("--jitter-seed", "The seed of --jitter-ms's schedule (default 1), so a delivery schedule and any failure under it reproduces.", 0UL, 1UL);
        public readonly Option<int> Seats = CliOptions.Count("--seats", $"Play the route on this many seats of one client at once (1..{MaxSeats}, default 1): the world is staged with that many local seats seated at boot, and every seat walks the route in one world, its own or the remote authority's. A world that cannot seat them reports the leg unrun with its reason.", 1, 1, MaxSeats);
        public readonly Option<int?> At = CliOptions.OptionalCount<int>("--at", "The tick the run is armed at: its first chapter's first line lands at this tick, or four ticks after the boot when that is later. Omitted starts four ticks after the boot.", 1);
        public readonly Option<int> Loops = CliOptions.Count("--loops", $"Play the route this many times from one boot, each loop from the state the one before left (1..{MaxLoops}, default 1). Reported as cold (the first), warm (the second) and steady (the rest).", 1, 1, MaxLoops);
        public readonly Option<bool> Uncapped = new("--uncapped") { Description = "Measure windowed throughput with immediate presentation, no host timer and no refresh wait. The report distinguishes these runs from paced play." };
        public readonly Option<double?> Budget = CliOptions.Amount("--budget", "The host work, in milliseconds, past which an iteration is over (default the period of the device profile's frame bar, else 16.667).", 0.1);
        public readonly Option<int> Settle = CliOptions.Count("--settle-seconds", $"How long a booted World may take to settle before its route is armed (1..7200, default {DefaultSettleSeconds}): a cold store bakes every mesh first, which a slow device may take longer than the default for. A World that has not settled by then fails the leg.", 1, DefaultSettleSeconds, 7200);
        // A tour's.
        public readonly Option<int> Ticks = CliOptions.Count("--ticks", "Simulation ticks in each settled tour chapter's frame window (1..600, default 120).", 1, 120, 600);
        public readonly Option<string[]> Passes = new("--gpu-pass") { AllowMultipleArgumentsPerToken = true, Description = "Exact node/pass names from world.gpu-timing a tour requires a full timestamp window for and reports, e.g. world/sdf.world$glass-shade." };
        public readonly Option<bool> AllPasses = new("--all-gpu-passes") { Description = "Require a complete timestamp window for, and report, every GPU pass world.gpu-timing all prints at each tour chapter." };
        public readonly Option<bool> Window = new("--window") { Description = "Read each tour chapter's own timeline as a player takes it: display-paced, nothing settled first, from the stop's window-opening tick to its end, each chapter in a World of its own reading the first crossing after boot. Reports the slowest frame, the counters' change across the window and its presented bursts; a reading with no source today is named absent." };

        public MeasuredCommand Command { get; }

        // The options only one way of playing reads, so a route of the other refuses them by name.
        public Option[] WorldPlayedOnly => [Profile, Remote, Authentication, Bundle, Jitter, JitterSeed, Seats, At, Loops, Uncapped, Budget, Settle];
        public Option[] TourOnly => [Ticks, Passes, AllPasses, Window];

        public RouteOptions() => Command = new MeasuredCommand("route", "Play a route through a world in fresh Worlds, on each backend and topology, and report every chapter's frame statistics, GPU passes, counted work, memory census and the machine's conditions.", new MeasuredLane(Pointer: Pointer) {
            ConsoleLines = [ConsoleSettings],
            Figures = new Dictionary<string, MeasuredFigures>(comparer: StringComparer.Ordinal) {
                [MeasuredFigures.GpuPasses] = new(Arguments: GpuPassArguments, Read: static (_, report) => BenchFigures.GpuPasses(report: report)),
            },
            Replication = Samples,
        }) {
            World, Route, Chapters, Backends, Headless, ConsoleSettings, Samples, Timeout, Width, Height, Cache, Artifact, Output, Json,
            Profile, Remote, Authentication, Bundle, Jitter, JitterSeed, Seats, At, Loops, Uncapped, Budget, Settle,
            Ticks, Passes, AllPasses, Window,
        };

        // Whether the route is one this verb walks (a tour or the boot) rather than one the World plays.
        public bool Toured(ParseResult parse) => IsTour(route: parse.GetValue(Route));

        // The figures of every GPU pass need a renderer; a tour names its passes, or reads them all.
        private string[] GpuPassArguments(ParseResult parse) {
            if (parse.GetValue(Headless)) {
                throw new ArgumentException(message: $"--figures {MeasuredFigures.GpuPasses} requires a windowed route; omit --headless.");
            }

            return ((Toured(parse: parse) && !parse.GetValue(AllPasses) && ((parse.GetValue(Passes) ?? []).Length == 0)) ? ["--all-gpu-passes"] : []);
        }

        // A World-played route's metric names hold the chapter's slug, known only from the route's source, so its shape is
        // judged here and its name when the report is read, which names every pointer the report holds. A tour's are known
        // from the plan: every backend, chapter and reading it reports.
        private void Pointer(ParseResult parse, string pointer) {
            var samples = parse.GetValue(Samples);

            if (!Toured(parse: parse)) {
                BenchFigures.Pointer(pointer: pointer, named: static name => (name.Split('.').Length >= 5), samples: samples,
                    described: "<leg>.<backend>.<cold|warm|steady>.<chapter-slug>.<metric>, such as gallery-quick.directx.cold.my-chapter.frames.interval.p99");

                return;
            }

            var root = RepositoryPaths.RequireRoot();
            var (tour, passes, all) = TourSelection(options: this, parse: parse, root: root);
            var kind = (parse.GetValue(Window) ? WindowKind : SettledKind);
            var prefixes = BackendsOf(headless: parse.GetValue(Headless), named: parse.GetValue(Backends))
                .SelectMany(selector: backend => tour.Stops.Select(selector: stop => $"{BenchmarkMetrics.Slug(name: tour.Name)}.{BackendToken(backend: backend)}.{kind}.{BenchmarkMetrics.Slug(name: stop.Name)}."))
                .ToArray();
            var readings = (parse.GetValue(Window) ? WindowMetricNames() : SettledMetricNames()).Concat(passes.Select(selector: static pass => $"gpu.{BenchmarkMetrics.PassName(pass: pass)}.mean")).ToHashSet(comparer: StringComparer.Ordinal);

            BenchFigures.Pointer(pointer: pointer, samples: samples,
                named: name => prefixes.Any(predicate: prefix => (name.StartsWith(value: prefix, comparisonType: StringComparison.Ordinal) && (readings.Contains(item: name[prefix.Length..]) || (all && name[prefix.Length..].StartsWith(value: "gpu.", comparisonType: StringComparison.Ordinal) && name.EndsWith(value: ".mean", comparisonType: StringComparison.Ordinal))))),
                described: string.Join(separator: ", ", values: prefixes.SelectMany(selector: prefix => readings.Order(comparer: StringComparer.Ordinal).Select(selector: reading => (prefix + reading))).Concat(all ? prefixes.Select(selector: static prefix => $"{prefix}gpu.<pass>.mean") : [])));
        }
    }

    /// <summary>Validates and trims repeatable <c>--setting</c> console lines so each entry is a single nonempty command.</summary>
    public static string[] ValidateConsoleSettings(string[]? values) {
        if (values is not { Length: > 0 }) { return []; }
        var normalized = new string[values.Length];
        for (var i = 0; (i < values.Length); i++) {
            var line = values[i];
            if (string.IsNullOrWhiteSpace(line) || line.Contains('\n') || line.Contains('\r')) {
                throw new ArgumentException("each --setting must be one nonempty single-line console command.");
            }
            normalized[i] = line.Trim();
        }
        return normalized;
    }

    /// <summary>Names a route leg or chapter in a metric key: lower-cased ASCII alphanumeric runs joined by single hyphens.</summary>
    /// <param name="name">The display name.</param>
    /// <returns>The slug.</returns>
    public static string ChapterSlug(string name) {
        var slug = new System.Text.StringBuilder();

        foreach (var character in name) {
            if (char.IsAsciiLetterOrDigit(c: character)) {
                _ = slug.Append(value: char.ToLowerInvariant(c: character));
            } else if ((slug.Length > 0) && (slug[^1] != '-')) {
                _ = slug.Append(value: '-');
            }
        }
        return slug.ToString().TrimEnd(trimChar: '-');
    }

    /// <summary>Creates the <c>route</c> lane.</summary>
    /// <param name="sampleHost">The host sampler a run records the machine's load with, or <see langword="null"/> to record none.</param>
    /// <returns>The lane.</returns>
    public static MeasuredCommand Create(BenchHostSample? sampleHost) {
        var options = new RouteOptions();

        options.Command.SetAction((parse, token) => Task.FromResult(Run(options, parse, sampleHost, token)));
        options.Command.Detail($"""
            Without --route the world (the official world unless --world names another) plays its gallery-quick and gallery
            routes in fresh Worlds on each backend. With --route it plays that route on each backend, --samples times.
            A World-played route (a routes row, or a .puck source's test blocks) runs in process or against --remote, on
            --seats seats. Each World boots paused before its first tick, waits for the renderer with authority held, applies
            the device profile, waits (windowed, at most --settle-seconds) for its own work to settle (world.benchmark settled
            work), arms the route and resumes. A windowed run is measured (settled required): it warms up for a fixed span of
            the world's ticks on the route's first pose, so the GPU clock comes to speed and what the running pose asks for
            lands, then reads the World's settled stamp once as its window opens. Every line of a fresh run lands on the same
            absolute tick from the boot image. A World whose own work still moves at the bound, or whose work or GPU clock
            still stands at the window's opening, refuses the run and names what stands; one held only by the device's own
            state (owed work past its bound) plays, its report stamped partial with that state and carrying no verdict. A
            client of a remote authority boots running, since a paused boot commits no transfer, waits for its seat's body to
            be handed over and delivered, then settles the same way, and its runs are attached. Nothing in a run pauses,
            settles or waits.
            A tour (a sweep plan's stops, or {BootRoute}) is walked by this verb. Settled, one World a sample plays every
            chapter: the plan's prelude, then each stop pinned to its ticks as the sweep pins it, bakes, readiness and
            residency settled, frame history reset, then --ticks ticks read through host.frames and, with --gpu-pass or
            --all-gpu-passes, a complete GPU timestamp window. {BootRoute} reads the boot's first --ticks ticks once the
            renderer is ready. With --window each chapter is a World of its own reading the stop's timeline as a player takes
            it (display-paced, nothing settled first) from its opening tick to its end. Chapters are named by stop; --chapter
            selects them by prefix.
            A windowed World opens at the device profile's frame bar unless --width and --height name a size.
            report.json (puck.bench.v1) holds, for each run, every loop's chapters, and each metric under
            <leg>.<backend>.<loop>.<chapter>.<metric> as median, p10 and p90 over --samples: a World-played chapter's arrival,
            end state hash, frame statistics (interval and work as mean, median, 95th, 99th and 99.9th percentile and
            maximum), hitch list, frame thread's parts, each GPU pass's mean and maximum, the change of the streaming and
            counter readings across the chapter, and its memory census (host private and working set, the device ledger
            against the budget and the profile's bar, every residency with a digest of what it holds, and the residencies that
            hold the same groups), beside each run's boot span, window, topology, device profile, conditions and the machine's
            load; a tour chapter's host.frames readings (host.frames.*, or window.* with --window) and GPU passes
            (gpu.<pass>.mean), its loop named {SettledKind} or {WindowKind}. summary.md is a World-played report in a page a
            person reads; run.json and frames.csv per run hold the World's own report and every iteration.
            Each World-played run also records the machine it ran on: the adapter's clocks, power, utilization, performance
            state and clock events sampled through every chapter (`adapter`), and the CPU every process outside the run's own
            tree used, the programs that used most, and any other World or lease holder seen (`machine`). A run that no quiet
            reservation covered from its first chapter to its last (run it under `puck lease quiet`), whose other processes
            kept more than {Puck.Hosting.ForeignLoad.DisturbedShare:P0} of the machine's cores (at least {Puck.Hosting.ForeignLoad.DisturbedFloorCores:0.0}) busy above the reservation's settle baseline, that shared the machine with another World, or
            whose adapter's clock sat under {AdapterTelemetrySummary.HeldClockFraction:P0} of its ceiling, not power or thermal limited, while an application or a tool set it or the adapter ran at
            {AdapterTelemetrySummary.SaturatedUtilizationPercent:0}% utilization or more, is DISTURBED: it is named in the summary
            line, stored as `conditions` in report.json and `machine.verdict` of the run, and its timings are not a verdict on
            the build. A run the World stood unsettled in at its opening or close (owed work past its bound, the device's own
            finding) is PARTIAL: its numbers are kept, named in `machine.partial`, and are no verdict either.
            `puck bench compare` compares two reports' counts; timings are compared only by `puck measure`, over interleaved
            pairs. Exit 0: every run finished and a chapter was measured. Exit 1: a run did not finish, or every chapter is
            off course, disturbed, unfinished or unmeasured. Exit 2: a refusal, a usage error or an infrastructure failure.
            """);

        return options.Command;
    }

    /// <summary>Creates the <c>serve</c> verb: a remote pair's authority, served to a client on another machine.</summary>
    /// <returns>The verb.</returns>
    public static Command CreateServe() {
        var serveWorld = new Option<string>("--world") { DefaultValueFactory = _ => CliPaths.OfficialWorld, Description = $"The world to serve (default {CliPaths.OfficialWorld}); the client machine needs the same checkout." };
        var serveListen = new Option<string>("--listen") { Required = true, Description = "The ip:port the authority binds, on this machine's address on the network the client reaches it by (the any-address binds every interface)." };
        var serveBundle = new Option<string>("--bundle") { Required = true, Description = "The directory the client's half is written to: its delta (pair.delta.json), manifest and the client's own federation key. Copy it to the client machine." };
        var serveSeats = CliOptions.Count("--seats", $"The remote players the authority admits (1..{MaxSeats}, default 1).", 1, 1, MaxSeats);
        var serveTimeout = CliOptions.Count("--timeout-seconds", "How long the authority stays up (1..86400, default 3600).", 1, 3600, 86400);
        var serve = new Command("serve", "Serve a world's authority to a bench route client on another machine: stage the pair, bind the address and write the client's bundle.") { serveWorld, serveListen, serveBundle, serveSeats, serveTimeout };

        serve.SetAction((parse, token) => Task.FromResult(Serve(serveWorld, serveListen, serveBundle, serveSeats, serveTimeout, parse, token)));
        serve.Detail("""
            Stages the world as a pair's authority does (the namespace `benchmark-pair` unless the world authors one, a visitor
            admission, and fresh federation keys for the authority and the client, pinned in the delta under their own subjects),
            composed over the world into the run directory under artifacts/route, never beside the world, boots it headless on
            --listen and keeps it up. The bundle directory holds what the client machine needs; copy it there, then play
            `puck bench route --world <its copy of the world> --remote <host ip>:<port> --pair-bundle <the copy> --route <route>`.
            The bundle holds the client's key, so it is a secret of the pair. Open the port to UDP (QUIC) on the host's
            firewall. When the serve ends it writes the authority's own tick window (authority-window.json) beside its logs.
            Exit 0: served and the window written. Exit 2: a refusal, or an authority that answered no tick window.
            """);

        return serve;
    }

    /// <summary>Creates the <c>fold</c> verb: runs a World played by hand, folded into one route report.</summary>
    /// <returns>The verb.</returns>
    public static Command CreateFold() {
        var folded = new Argument<string[]>("runs") { Arity = ArgumentArity.OneOrMore, Description = "Each run.json that world.benchmark wrote, or the directory holding it." };
        var foldOutput = new Option<string?>(MeasuredCommand.OutputOption) { Description = "Parent of a unique directory that receives report.json and summary.md (default artifacts/route)." };
        var fold = new Command("fold", "Fold run.json reports that world.benchmark wrote on its own, such as a player build's, into one route report.") { folded, foldOutput };

        fold.SetAction(parse => {
            try {
                return Fold(paths: parse.GetValue(folded)!, output: parse.GetValue(foldOutput));
            } catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException) {
                return CliExit.Refuse(FoldVerb, "runs", exception.Message);
            }
        });
        fold.Detail("""
            Folds runs typed into a World by hand (`world.benchmark run <route>` in a player build's console, which writes
            run.json under the World's state directory) into one puck.bench.v1 report and its summary.md, as `puck bench route`
            folds the runs it plays. Each run states its own conditions from what the World recorded: its build, backend,
            window, device profile, adapter, topology, overlay, operating system and processors; it records no competition from
            the rest of the machine, since no verb watched it, so its machine verdict judges only the adapter's clock. A folded
            report compares, with `puck bench compare`, only with another whose runs state the same conditions. Exit 0:
            folded. Exit 2: a run could not be read.
            """);

        return fold;
    }

    // Folds run.json files written by world.benchmark on its own into one report beside its summary.
    private static int Fold(string[] paths, string? output) {
        var runs = new JsonArray();
        string? build = null;

        foreach (var given in paths) {
            var file = (Directory.Exists(path: given) ? Path.Combine(path1: given, path2: "run.json") : given);

            if (!File.Exists(path: file)) {
                throw new FileNotFoundException(message: $"no run at {PuckPaths.Normalize(path: file)}");
            }

            var world = (JsonNode.Parse(json: File.ReadAllText(path: file)) as JsonObject) ?? throw new InvalidDataException(message: $"{PuckPaths.Normalize(path: file)} is not a JSON object");
            var route = (world["route"]?.GetValue<string>() ?? throw new InvalidDataException(message: $"{PuckPaths.Normalize(path: file)} names no route; it is not a world.benchmark run"));
            var backend = (world["backend"]?.GetValue<string>() ?? "unstated");
            var conditions = new JsonObject {
                ["backend"] = backend,
                ["shape"] = ((world["window"] is null) ? "headless" : "windowed"),
                ["folded"] = true,
                ["os"] = world["os"]?.DeepClone(),
                ["cpus"] = world["cpus"]?.DeepClone(),
            };

            build ??= world["build"]?.GetValue<string>();
            runs.Add(item: Fold(world: world, conditions: conditions, backend: backend, leg: route, routeName: route, competition: null));
        }

        var directory = RunDirectory(output: output);
        var benchmark = new JsonObject { ["route"] = "folded", ["world"] = "(as each run names)", ["runs"] = runs, ["unrun"] = new JsonArray() };
        var verdict = (runs.Count == 0) ? "unrun, no verdict" : (BenchmarkConditions.Describe(runs: runs.OfType<JsonObject>()) ?? BenchmarkConditions.Clean);
        var report = BenchReport.Start(FoldVerb, new BenchBuild(Path: "(folded from run.json)", Identity: string.Empty, Version: (build ?? "unstated")), 1, new Dictionary<string, string> { ["folded"] = string.Join(separator: ", ", values: paths.Select(selector: PuckPaths.Normalize)) }) with {
            Complete = runs.OfType<JsonObject>().All(predicate: static run => (run["complete"]?.GetValue<bool>() == true)),
            Conditions = verdict,
            Metrics = Metrics(runs: runs),
            Benchmark = benchmark,
        };

        _ = Directory.CreateDirectory(path: directory);
        _ = report.Write(directory);
        File.WriteAllText(path: Path.Combine(path1: directory, path2: "summary.md"), contents: BenchmarkSummary.Of(report: (JsonObject)JsonNode.Parse(json: report.ToJson())!));
        Console.WriteLine(value: $"{FoldVerb}: {runs.Count} run(s); conditions {(verdict ?? BenchmarkConditions.Clean)}; report {PuckPaths.Normalize(path: Path.Combine(path1: directory, path2: "report.json"))}");

        return CliExit.Success;
    }

    // A fresh run directory under `output`. A named parent resolves against the working directory as every argument does;
    // the default is the checkout's artifacts/route, so a run started from a subdirectory writes where every other does.
    internal static string RunDirectory(string? output) => Path.GetFullPath(path: Path.Combine(
        path1: (output ?? RepositoryPaths.Artifact(relativePath: "route")),
        path2: Guid.NewGuid().ToString(format: "N")
    ));

    // Whether a route is one this verb walks: the boot, or a sweep plan.
    private static bool IsTour(string? route) => ((route == BootRoute) || ((route is not null) && route.EndsWith(value: ".json", comparisonType: StringComparison.OrdinalIgnoreCase)));

    // Whether an option was named on the command line rather than left at its default.
    private static bool Named(ParseResult parse, Option option) => (parse.GetResult(option: option) is { Implicit: false });

    // A backend as a report names it.
    private static string BackendToken(WorldBackendPreference? backend) => ((backend is { } chosen) ? WorldBackendTokens.Token(backend: chosen) : "headless");

    private static int Run(RouteOptions options, ParseResult parse, BenchHostSample? sampleHost, CancellationToken token) {
        var root = RepositoryPaths.RequireRoot();
        // A route names a `routes` row of the world's document, which the World resolves, unless it names a .puck source,
        // a sweep plan or the boot.
        var named = parse.GetValue(options.Route);
        var toured = IsTour(route: named);
        var route = ((named is not null) && File.Exists(path: named)) ? Path.GetFullPath(path: named) : named;
        var chapters = (parse.GetValue(options.Chapters) ?? []);

        if ((named is not null) && (named != BootRoute) && (named.EndsWith(value: ".puck", comparisonType: StringComparison.OrdinalIgnoreCase) || toured) && !File.Exists(path: named)) {
            return CliExit.Refuse(Verb, "--route", $"{PuckPaths.Normalize(path: Path.GetFullPath(path: named))} does not exist.");
        }
        if ((parse.GetValue(options.Width) is null) != (parse.GetValue(options.Height) is null)) {
            return CliExit.Refuse(Verb, "--width", "name both --width and --height, or neither for the device profile's frame bar.");
        }
        if ((toured ? options.WorldPlayedOnly : options.TourOnly).FirstOrDefault(predicate: option => Named(parse: parse, option: option)) is { } foreign) {
            return CliExit.Refuse(Verb, foreign.Name, (toured ? $"plays a route the World plays (a routes row or a .puck source); {PuckPaths.Normalize(path: named!)} is a tour this verb walks." : "walks a tour (a sweep plan or the boot); a route the World plays reads its own chapters."));
        }
        if (!toured && (chapters.Length > 1)) {
            return CliExit.Refuse(Verb, "--chapter", "a route the World plays takes one chapter prefix (world.benchmark run <route> <prefix>).");
        }

        try {
            _ = ValidateConsoleSettings(parse.GetValue(options.ConsoleSettings));
        } catch (ArgumentException exception) {
            return CliExit.Refuse(Verb, "--setting", exception.Message);
        }

        Tour? tour = null;

        if (toured) {
            try {
                tour = TourSelection(options: options, parse: parse, root: root).Tour;
            } catch (Exception exception) when (exception is ArgumentException or IOException) {
                return CliExit.Refuse(Verb, "--route", exception.Message);
            }
        }

        var world = Path.GetFullPath(path: parse.GetValue(options.World)!);
        var headless = parse.GetValue(options.Headless);
        WorldBackendPreference?[] backends;

        try {
            backends = BackendsOf(headless: headless, named: parse.GetValue(options.Backends));
        } catch (ArgumentException exception) {
            return CliExit.Refuse(Verb, "--backend", exception.Message);
        }

        var remote = parse.GetValue(options.Remote);

        if ((remote is not null) && (remote is not ("local" or "issued")) && !System.Net.IPEndPoint.TryParse(s: remote, result: out _)) {
            return CliExit.Refuse(Verb, "--remote", $"'{remote}' is neither local, issued nor an ip:port.");
        }
        if ((parse.GetValue(options.Authentication) is not null) && ((remote is null) || (remote is "local" or "issued"))) {
            return CliExit.Refuse(Verb, "--authentication-config-file", "signs in to a --remote <ip:port> authority; a local pair stages its own.");
        }

        if ((parse.GetValue(options.Bundle) is not null) && ((remote is null) || (remote is "local" or "issued") || (parse.GetValue(options.Authentication) is not null) || (parse.GetValue(options.Seats) > 1))) {
            return CliExit.Refuse(Verb, "--pair-bundle", "joins a --remote <ip:port> authority on one seat, signing in with the bundle's key and not --authentication-config-file.");
        }

        var directory = RunDirectory(output: parse.GetValue(options.Output));

        _ = Directory.CreateDirectory(path: directory);

        var shape = (headless ? WorldShape.Headless : WorldShape.Windowed);

        if (!WorldLaunch.TryResolve(Verb, root, directory, parse.GetValue(options.Artifact), backends.Any(predicate: backend => WorldLaunch.NeedsSpirv(shape, backend)), out var build, out var error,
            cancellationToken: token, requiresVulkan: backends.Contains(WorldBackendPreference.Vulkan))) {
            return CliExit.Refuse(Verb, "build", error);
        }

        using var held = build;
        using var host = new BenchHostRecorder(entryAssembly: build.Path, sample: sampleHost);
        var routeName = ((route is null) ? null : (tour?.Name ?? (File.Exists(path: route) ? RouteName(root: root, path: route) : route)));
        var prefix = (chapters.FirstOrDefault() ?? string.Empty);
        var legs = ((route is null)
            ? StandingLegs(backends: backends)
            : backends.Select(selector: backend => new Leg(Backend: backend, Name: routeName!, Plays: [new Play(Name: routeName!, Route: route)], Remote: remote, Seats: parse.GetValue(options.Seats))).ToArray());
        var samples = parse.GetValue(options.Samples);
        var runs = new JsonArray();
        var unrun = new JsonArray();
        var rows = new List<KeyValuePair<string, string>>();
        var print = (parse.GetValue(options.Json) ? Console.Error : Console.Out);
        var failures = new List<string>();

        for (var sample = 1; (sample <= samples); sample++) {
            foreach (var leg in legs) {
                var backend = BackendToken(backend: leg.Backend);
                var legDirectory = Path.Combine(path1: directory, path2: $"{BenchmarkMetrics.Slug(name: leg.Name)}-{backend}{((samples > 1) ? string.Create(CultureInfo.InvariantCulture, $"-{sample:D3}") : string.Empty)}");

                if (tour is not null) {
                    var walked = PlayTour(new TourRun(Options: options, Parse: parse, Build: build, Directory: legDirectory, Root: root, Tour: tour, Backend: leg.Backend, World: world, Rows: rows, Print: print.Write, Token: token));

                    walked["sample"] = sample;
                    runs.Add(item: walked);
                    if (walked["failure"]?.GetValue<string>() is { } failure) {
                        failures.Add(item: $"{leg.Name} on {backend}: {failure}");
                        Console.Error.WriteLine(value: $"{Verb}: {leg.Name} on {backend}: {failure}; evidence {PuckPaths.Normalize(path: legDirectory)}");
                    }

                    continue;
                }

                try {
                    using var budget = new SuiteBudget((TimeSpan.FromSeconds(seconds: (Allowance(timeout: parse.GetValue(options.Timeout)) * leg.Plays.Count)) + TimeSpan.FromSeconds(seconds: parse.GetValue(options.Settle))), token);

                    foreach (var outcome in PlayLeg(options: options, parse: parse, build: build, directory: legDirectory, leg: leg, shape: shape, world: world, prefix: prefix, budget: budget, print: print.Write)) {
                        if (outcome.Unrun is { } reason) {
                            unrun.Add(item: new JsonObject { ["leg"] = outcome.Name, ["backend"] = backend, ["reason"] = reason });
                            print.Write($"{Verb}: {outcome.Name} on {backend}: not run: {reason}\n");

                            continue;
                        }

                        var folded = Fold(world: outcome.Run!, conditions: Conditions(options: options, parse: parse, backend: backend, headless: headless, world: PuckPaths.Normalize(path: world), leg: leg), backend: backend, leg: outcome.Name, routeName: (prefix.Length == 0 ? outcome.Route : $"{outcome.Route}#{prefix}"), competition: outcome.Competition);

                        folded["sample"] = sample;
                        runs.Add(item: folded);
                        if (BenchmarkConditions.ReasonsOf(run: folded) is { Count: > 0 } reasons) {
                            print.Write($"{Verb}: {outcome.Name} on {backend}: DISTURBED: {string.Join(separator: "; ", values: reasons)}\n");
                        }
                        if (BenchmarkConditions.PartialOf(run: folded) is { Count: > 0 } partial) {
                            print.Write($"{Verb}: {outcome.Name} on {backend}: PARTIAL, no verdict: {string.Join(separator: "; ", values: partial)}\n");
                        }
                    }
                } catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException or IOException or TimeoutException) {
                    failures.Add(item: $"{leg.Name} on {backend}: {exception.Message}");
                    unrun.Add(item: new JsonObject { ["leg"] = leg.Name, ["backend"] = backend, ["reason"] = exception.Message, ["failed"] = true });
                    Console.Error.WriteLine(value: $"{Verb}: {leg.Name} on {backend}: {exception.Message}; evidence {PuckPaths.Normalize(path: directory)}");
                }
            }
        }

        var benchmark = new JsonObject {
            ["route"] = ((routeName is null) ? "standing" : (((prefix.Length == 0) || (tour is not null)) ? routeName : $"{routeName}#{prefix}")),
            ["world"] = PuckPaths.Normalize(path: world),
            ["runs"] = runs,
            ["unrun"] = unrun,
        };
        var complete = ((failures.Count == 0) && runs.OfType<JsonObject>().All(predicate: static run => (run["complete"]?.GetValue<bool>() == true)));
        var played = runs.OfType<JsonObject>().SelectMany(selector: static run => (run["loops"] as JsonArray ?? []).OfType<JsonObject>().SelectMany(selector: static loop => (loop["chapters"] as JsonArray ?? []).OfType<JsonObject>())).ToArray();
        var everyUnavailable = ((played.Length > 0) && played.All(predicate: static chapter => BenchComparison.IsUnavailable(chapter: chapter)));
        var exit = (complete && !everyUnavailable && (runs.Count > 0)) ? CliExit.Success : CliExit.Failed;

        if (everyUnavailable) {
            Console.Error.WriteLine(value: $"{Verb}: every chapter of the run is off course, disturbed, unfinished or unmeasured, so the run is a failure and not a measurement");
        }

        var verdict = BenchmarkConditions.Describe(runs: runs.OfType<JsonObject>());
        var report = BenchReport.Start(Verb, BenchBuild.Of(build.Path), samples, Settings(options: options, parse: parse, route: (routeName ?? "standing"), world: world, backends: backends, tour: tour)) with {
            Complete = complete,
            Conditions = ((tour is null) ? (verdict ?? BenchmarkConditions.Clean) : verdict),
            HostLoad = host.Finish(),
            Metrics = Metrics(runs: runs),
            Rows = ((rows.Count == 0) ? null : rows),
            Benchmark = benchmark,
        };
        var reportPath = report.Write(directory);

        if (tour is null) {
            File.WriteAllText(path: Path.Combine(path1: directory, path2: "summary.md"), contents: BenchmarkSummary.Of(report: (JsonObject)JsonNode.Parse(json: report.ToJson())!));
        }
        if (parse.GetValue(options.Json)) {
            Console.WriteLine(report.ToJson());
        } else {
            if (tour is not null) {
                foreach (var line in report.MetricLines()) { print.WriteLine(line); }
            }
            print.WriteLine($"{Verb}: {runs.Count} run(s), {unrun.Count} not run; conditions {verdict ?? BenchmarkConditions.Clean}; report {PuckPaths.Normalize(path: reportPath)}{((tour is null) ? $"; summary {PuckPaths.Normalize(path: Path.Combine(path1: directory, path2: "summary.md"))}" : string.Empty)}");
        }

        return exit;
    }

    // The routes the gallery module authors (the official world imports it), each in a fresh World on each backend.
    private static Leg[] StandingLegs(WorldBackendPreference?[] backends) => [
        .. backends.SelectMany(selector: static backend => new[] {
            new Leg(Backend: backend, Name: GalleryQuickRoute, Plays: [new Play(Name: GalleryQuickRoute, Route: GalleryQuickRoute)], Remote: null, Seats: 1),
            new Leg(Backend: backend, Name: GalleryRoute, Plays: [new Play(Name: GalleryRoute, Route: GalleryRoute)], Remote: null, Seats: 1),
        }),
    ];

    // The backends to play on: none for a headless run (one World, no device), the ones named, or both on Windows and
    // Vulkan elsewhere. A report holds one run per backend and says which, so automatic selection is no backend.
    private static WorldBackendPreference?[] BackendsOf(bool headless, string[]? named) {
        if (headless) {
            return [null];
        }
        if (named is not { Length: > 0 }) {
            return (OperatingSystem.IsWindows() ? [WorldBackendPreference.DirectX, WorldBackendPreference.Vulkan] : [WorldBackendPreference.Vulkan]);
        }

        var backends = named.Select(selector: static spelling => WorldLaunch.ParseBackend(token: spelling)).Distinct().ToArray();

        if (backends.Contains(value: WorldBackendPreference.Auto)) {
            throw new ArgumentException(message: "name directx or vulkan: a report holds one run per backend and must say which.");
        }
        if (backends.Contains(value: WorldBackendPreference.DirectX) && !OperatingSystem.IsWindows()) {
            throw new ArgumentException(message: "directx is a Windows backend.");
        }

        return backends;
    }

    // The seconds one route's run may take: the wall-time limit twice, for a route's wait for its navigation and then the
    // run, and the grace for the boot and the collection.
    private static int Allowance(int timeout) => ((2 * timeout) + BudgetGraceSeconds);

    // The route's name in a report: its path from the repository root when it lies within it, so two checkouts of one
    // route name it alike, and otherwise its file name.
    private static string RouteName(string root, string path) => (PuckPaths.IsWithin(path: path, root: root) ? PuckPaths.Relative(path: path, relativeTo: root) : Path.GetFileName(path: path));

    // One route a leg played, as the World reported it, or why it was not run.
    private sealed record Outcome(string Name, string Route, JsonObject? Run, HostCompetitionReport? Competition, string? Unrun);

    // Boots one World (and, against a local remote authority, the authority beside it) and plays each of the leg's routes
    // in it, one after another.
    private static List<Outcome> PlayLeg(RouteOptions options, ParseResult parse, WorldBuild build, string directory, Leg leg, WorldShape shape, string world, string prefix, SuiteBudget budget, Action<string> print) {
        _ = Directory.CreateDirectory(path: directory);

        var outcomes = new List<Outcome>();
        RemotePair? pair = null;
        SweepWorld? authority = null;

        try {
            var issued = (leg.Remote == "issued");
            var local = (issued || (leg.Remote == "local"));
            var jitter = ((leg.Remote is null) ? PeerJitter.None : new PeerJitter(Milliseconds: parse.GetValue(options.Jitter), Seed: parse.GetValue(options.JitterSeed)));

            var joined = (parse.GetValue(options.Bundle) is not null);
            var paired = (local || joined);

            if (joined) {
                pair = RemotePair.Join(bundle: Path.GetFullPath(path: parse.GetValue(options.Bundle)!), world: world, directory: Path.Combine(directory, "remote"));
            } else if (local || (leg.Seats > 1)) {
                pair = RemotePair.Stage(directory: Path.Combine(directory, "remote"), issued: issued, pair: local, seats: leg.Seats, world: world);
            }
            if (local) {
                authority = BootAuthority(build: build, budget: budget, directory: Path.Combine(directory, "authority"), pair: pair!, allowanceSeconds: (int)Math.Ceiling(budget.Remaining.TotalSeconds), jitter: jitter);
            }

            var connect = (local ? pair!.Endpoint : leg.Remote);
            var request = new WorldLaunchRequest(Verb, build.Path) {
                Arguments = [
                    // A client of a remote authority runs from its boot: a paused boot commits no transfer. A pair's client
                    // names the namespace its authority proves, as a player's build does for the world it joins; any
                    // other remote is held to the namespace the booted world declares.
                    .. ((connect is null) ? new[] { "--paused" } : ["--connect", connect]),
                    .. ((paired && (pair!.Namespace.Length > 0)) ? new[] { "--authority-namespace", pair.Namespace } : []),
                    .. SizeArguments(options: options, parse: parse, shape: shape),
                    .. (parse.GetValue(options.Cache) is { } cache ? new[] { "--cache-dir", Path.GetFullPath(cache) } : []),
                    .. (issued
                        ? new[] { "--authentication-config-file", pair!.AuthenticationFile }
                        : (paired
                            ? new[] { "--federation-key-file", pair!.ClientKeyFile, "--federation-subject", pair.ClientSubject }
                            : ((parse.GetValue(options.Authentication) is { } signIn) ? new[] { "--authentication-config-file", Path.GetFullPath(path: signIn) } : []))),
                    .. jitter.Arguments(side: "client"),
                    .. ((parse.GetValue(options.Uncapped) && (shape == WorldShape.Windowed)) ? new[] { "--unbounded-presentation" } : [])],
                Backend = leg.Backend,
                ExitAfterSeconds = WorldLaunch.Backstop(budget.Remaining),
                Shape = shape,
                StateDirectory = Path.Combine(directory, "state"),
                Timing = true,
                World = (pair?.Document ?? world),
            };

            if (!SweepWorld.TryBoot(request, directory, BootTimeout, budget, out var session, out var bootError)) {
                throw new InvalidOperationException($"the World did not boot: {bootError}");
            }

            using var live = session!;

            // Authority is held at the boot's first tick, so the renderer can finish starting without the route moving. A
            // cold pipeline cache (a first Vulkan boot) takes minutes, so the wait runs in rounds up to its bound and says
            // what still stands.
            if (shape == WorldShape.Windowed) {
                WaitForRenderer(budget: budget, live: live, print: print);
            }

            var profile = live.Run($"world.device-profile {CommandEcho.Quote(parse.GetValue(options.Profile) ?? "auto")}", 60);

            if (!profile.Ok) {
                throw new InvalidOperationException($"the World refused the device profile: {profile.Output}");
            }
            print($"{Verb}: {profile.Output}\n");
            foreach (var setting in ValidateConsoleSettings(parse.GetValue(options.ConsoleSettings))) {
                var applied = live.Run(setting, 60);

                if (!applied.Ok) {
                    throw new InvalidOperationException($"the World refused --setting '{setting}': {applied.Output}");
                }
                print($"{Verb}: setting {setting}: {applied.Output}\n");
            }
            if (connect is not null) {
                WaitForRemote(authority: authority, budget: budget, clientLog: Path.Combine(directory, "stderr.log"), live: live, print: print, seats: leg.Seats);
            }
            var paused = (connect is null);

            foreach (var play in leg.Plays) {
                var outcome = PlayRoute(directory: Path.Combine(directory, BenchmarkMetrics.Slug(name: play.Name)), live: live, authority: authority, options: options, parse: parse, paused: paused, play: play, prefix: prefix, seats: leg.Seats, budget: budget, print: print, requireSettled: (shape == WorldShape.Windowed));

                outcomes.Add(item: outcome);
                paused &= (outcome.Run is null);
            }
            // The key views come after every timed run of the World, so waiting for them disturbs none of its frames.
            if (shape == WorldShape.Windowed) {
                foreach (var outcome in outcomes.Where(predicate: static outcome => outcome.Run is not null)) {
                    outcome.Run!["captures"] = Capture(directory: Path.Combine(directory, BenchmarkMetrics.Slug(name: outcome.Name), "captures"), live: live, print: print, route: outcome.Route);
                }
            }
        } finally {
            authority?.Dispose();
        }

        return outcomes;
    }

    // The sides each key place is framed from, as the yaw each view faces (0 faces -Z, 90 faces -X); the share of the
    // region's half extent the eye stands back from its centre; and the metres the view's target sits below the eye.
    private static readonly int[] CaptureYaws = [0, 90, 180, 270];
    private const double CaptureInset = 0.85;
    private const double CaptureDrop = 0.6;
    // The bound on the settle waits before a place's first capture and before each later side, in seconds, and on the whole
    // pass; a capture whose waits release unsettled is partial, and one the pass's time ran out before is not taken.
    private const int CaptureSettleSeconds = 60;
    private const int CaptureSideSeconds = 15;
    private static readonly TimeSpan CapturePassLimit = TimeSpan.FromSeconds(seconds: 240);

    // Frames each place the route's captures name from four sides with the operator camera, each after the World's bakes
    // and resident geometry settle (or marked partial with what stood), and returns what each capture wrote.
    private static JsonArray Capture(string directory, SweepWorld live, Action<string> print, string route) {
        var captures = new JsonArray();
        var answer = live.Run($"world.benchmark marks {CommandEcho.Quote(route)}", 30);

        if (!answer.Ok) {
            captures.Add(item: new JsonObject { ["name"] = route, ["refused"] = answer.Output });

            return captures;
        }

        var json = answer.Output[(answer.Output.IndexOf('[', 1))..^1];

        var clock = Stopwatch.StartNew();

        _ = Directory.CreateDirectory(path: directory);
        foreach (var mark in (JsonNode.Parse(json) as JsonArray ?? []).OfType<JsonObject>()) {
            var place = mark["place"]!.GetValue<string>();
            var center = mark["center"]!.AsArray().Select(selector: static value => value!.GetValue<double>()).ToArray();
            var half = mark["half"]!.AsArray().Select(selector: static value => value!.GetValue<double>()).ToArray();

            foreach (var yaw in CaptureYaws) {
                var name = string.Create(CultureInfo.InvariantCulture, $"{place}-{yaw:000}");

                if (clock.Elapsed > CapturePassLimit) {
                    captures.Add(item: new JsonObject { ["name"] = name, ["place"] = place, ["yawDegrees"] = yaw, ["refused"] = string.Create(CultureInfo.InvariantCulture, $"not taken: the capture pass passed its {CapturePassLimit.TotalSeconds:0} s limit") });

                    continue;
                }

                var settle = ((yaw == CaptureYaws[0]) ? CaptureSettleSeconds : CaptureSideSeconds);
                var path = PuckPaths.Normalize(Path.Combine(directory, $"{name}.png"));
                // From inside the region, near the wall behind the view, looking across to the far wall, so an indoor
                // place is framed from within its walls (yaw 0 faces -Z, 90 faces -X).
                var (dx, dz) = (yaw switch { 0 => (0.0, -1.0), 90 => (-1.0, 0.0), 180 => (0.0, 1.0), _ => (1.0, 0.0) });
                var reach = ((dx != 0.0) ? half[0] : half[2]);
                var aim = live.Run(string.Create(CultureInfo.InvariantCulture, $"view.override camera look {new VectorText(decimals: 3, parenthesised: false, separator: " ", x: (center[0] - (dx * CaptureInset * reach)), y: center[1], z: (center[2] - (dz * CaptureInset * reach)))} {new VectorText(decimals: 3, parenthesised: false, separator: " ", x: (center[0] + (dx * reach)), y: (center[1] - CaptureDrop), z: (center[2] + (dz * reach)))}"), 30);
                var bakes = live.Run($"world.wait bakes {settle}", settle + 10);
                var resident = live.Run($"world.wait residency {settle}", settle + 10);
                var shot = live.Run($"world.screenshot {CommandEcho.Quote(path)} presented 1", 30);
                var written = live.Run("world.wait captures 30", 40);
                var stamp = live.Settledness();
                var settled = string.Equals(a: stamp, b: MeasurementState.Settled, comparisonType: StringComparison.Ordinal);

                captures.Add(item: new JsonObject {
                    ["name"] = name,
                    ["place"] = place,
                    ["yawDegrees"] = yaw,
                    ["path"] = ((aim.Ok && shot.Ok && written.Ok && File.Exists(path)) ? path : null),
                    ["refused"] = (aim.Ok ? (shot.Ok ? (written.Ok ? null : written.Output) : shot.Output) : aim.Output),
                    ["partial"] = !settled,
                    ["settled"] = stamp,
                    ["settle"] = (settled ? stamp : $"{stamp}; {bakes.Output.Trim()} {resident.Output.Trim()}".Trim()),
                });
            }
            print($"{Verb}: captured {place} from {CaptureYaws.Length} sides\n");
        }
        _ = live.Run("view.override camera auto", 30);

        return captures;
    }

    // How long a windowed World may take to build its pipelines and produce its first frame, and the round each wait
    // call takes.
    private static readonly TimeSpan ReadyTimeout = TimeSpan.FromMinutes(minutes: 10);
    private const int ReadyRoundSeconds = 60;

    // Waits for the renderer in rounds until it is ready or the bound passes, then refuses naming what the World last said
    // stood (its pipelines building, a frame withheld).
    internal static void WaitForRenderer(SuiteBudget budget, SweepWorld live, Action<string> print, string verb = Verb) {
        var clock = Stopwatch.StartNew();
        var last = string.Empty;

        while (clock.Elapsed < ReadyTimeout) {
            if (budget.Expired) {
                throw new TimeoutException($"{budget.Reason}; the renderer was not ready: {last}");
            }

            var ready = live.Run($"world.wait ready {ReadyRoundSeconds}", (ReadyRoundSeconds + 10));

            if (ready.Ok) {
                return;
            }
            last = ready.Output;
            print($"{verb}: {last}\n");
        }

        throw new InvalidOperationException($"the renderer was not ready within {ReadyTimeout.TotalMinutes:0} minutes: {last}");
    }

    // How long, by default, a windowed World may take to settle before a reading starts (--settle-seconds).
    internal const int DefaultSettleSeconds = 600;

    // The window size arguments: the named size, or the device profile's frame bar.
    private static string[] SizeArguments(RouteOptions options, ParseResult parse, WorldShape shape) {
        if (shape != WorldShape.Windowed) {
            return [];
        }
        if ((parse.GetValue(options.Width) is { } width) && (parse.GetValue(options.Height) is { } height)) {
            return ["--width", width.ToString(CultureInfo.InvariantCulture), "--height", height.ToString(CultureInfo.InvariantCulture)];
        }

        var profile = (parse.GetValue(options.Profile) ?? "auto");

        return ["--frame-bar", ((profile == "none") ? "auto" : profile)];
    }

    // Plays one route in a booted World: arms it (waiting for any navigation it plans over), resumes a paused World, and
    // waits for the World's own report. With a remote authority this verb started, the authority's own tick accounting
    // over the span the route plays is read from its console and written into the run's report beside the client's.
    private static Outcome PlayRoute(string directory, SweepWorld live, SweepWorld? authority, RouteOptions options, ParseResult parse, bool paused, Play play, string prefix, int seats, SuiteBudget budget, Action<string> print, bool requireSettled) {
        // A measured run's World settles its own work before it arms; the GPU clock and what the running first pose asks
        // for come in the run's warm-up, and the World tests the whole stamp once, at the window's opening.
        if (requireSettled && (live.WaitForSettled(settle: TimeSpan.FromSeconds(seconds: parse.GetValue(options.Settle)), progress: line => print($"{Verb}: {line}\n"), query: SweepWorld.SettledWorkQuery) is { } refusal)) {
            throw new TimeoutException($"the route '{play.Route}' was not armed: {refusal}");
        }
        var timeout = parse.GetValue(options.Timeout);
        var runDirectory = Path.Combine(directory, "world");
        var line = string.Create(CultureInfo.InvariantCulture, $"world.benchmark run {CommandEcho.Quote(File.Exists(path: play.Route) ? PuckPaths.Normalize(play.Route) : play.Route)} {(prefix.Length == 0 ? "-" : CommandEcho.Quote(prefix))}{((parse.GetValue(options.At) is { } at) ? $" at {at}" : string.Empty)}{((parse.GetValue(options.Budget) is { } budgetMs) ? $" budget {budgetMs}" : string.Empty)} timeout {timeout} loops {parse.GetValue(options.Loops)}{((seats > 1) ? $" seats {seats}" : string.Empty)}{(requireSettled ? " settled required" : string.Empty)} output {CommandEcho.Quote(PuckPaths.Normalize(runDirectory))}");
        var armed = live.Run(line, 60);

        if (!armed.Ok) {
            if (armed.Output.Contains(SeatsMarker, StringComparison.Ordinal)) {
                return new Outcome(Competition: null, Name: play.Name, Route: play.Route, Run: null, Unrun: armed.Output);
            }

            throw new InvalidOperationException($"the World refused the route '{play.Route}': {armed.Output}");
        }
        print($"{Verb}: {armed.Output}\n");

        // A route that needs navigation baked waits for it with the World still paused, so the run arms from the boot image
        // as one that needs none does; the World reports it never started once the run's own limit passes.
        var waited = Stopwatch.StartNew();
        var told = TimeSpan.Zero;

        while (armed.Output.StartsWith(PreparingPrefix, StringComparison.Ordinal)) {
            if (budget.Expired) {
                throw new TimeoutException($"{budget.Reason}; the World was still preparing the route");
            }
            _ = budget.Token.WaitHandle.WaitOne(PollInterval);
            armed = live.Run("world.benchmark", 30);
            if (!armed.Ok) {
                throw new InvalidOperationException($"the World stopped answering: {armed.Output}");
            }
            if (armed.Output.StartsWith(PreparingPrefix, StringComparison.Ordinal)) {
                if ((waited.Elapsed - told) >= ProgressInterval) {
                    told = waited.Elapsed;
                    print($"{Verb}: {armed.Output}\n");
                }
            } else if (!armed.Output.StartsWith(PlayingPrefix, StringComparison.Ordinal)) {
                throw new InvalidOperationException($"the World never started the route: {armed.Output}");
            }
        }
        // What else the machine does from the first tick to the last is read from the operating system, beside the run.
        using var competitors = new HostCompetitionRecorder();
        var windowed = BeginAuthorityWindow(authority: authority);

        if (paused && !live.Run("world.rate resume", 30).Ok) {
            throw new InvalidOperationException("the World would not resume");
        }

        var clock = Stopwatch.StartNew();
        var announced = TimeSpan.Zero;
        string? summary = null;

        while (summary is null) {
            if (budget.Expired) {
                throw new TimeoutException($"{budget.Reason}; the World was still playing");
            }

            var status = live.Run("world.benchmark", 30);

            if (!status.Ok) {
                throw new InvalidOperationException($"the World stopped answering: {status.Output}");
            }
            if (!status.Output.StartsWith(PlayingPrefix, StringComparison.Ordinal)) {
                summary = status.Output;
            } else if ((clock.Elapsed - announced) >= ProgressInterval) {
                announced = clock.Elapsed;
                print($"{Verb}: {status.Output}\n");
            } else {
                _ = budget.Token.WaitHandle.WaitOne(PollInterval);
            }
        }

        var competition = competitors.Finish();
        var authorityWindow = (windowed ? EndAuthorityWindow(authority: authority, name: play.Name, print: print) : null);

        print($"{summary}\n");

        var path = Path.Combine(runDirectory, "run.json");

        if (!File.Exists(path)) {
            if (summary.StartsWith("[world.benchmark: the route '", StringComparison.Ordinal) && summary.Contains("' never started: ", StringComparison.Ordinal)) {
                throw new InvalidOperationException(summary);
            }
            throw new InvalidDataException($"the run wrote no report at {PuckPaths.Normalize(path)}: {summary}");
        }

        var run = (JsonNode.Parse(File.ReadAllText(path)) as JsonObject) ?? throw new InvalidDataException($"{PuckPaths.Normalize(path)} is not a JSON object");

        // The authority's accounting joins the World's own report, in the run's file as well as the verb's report.
        if (authorityWindow is not null) {
            run["authority"] = authorityWindow;
            File.WriteAllText(path: path, contents: run.ToJsonString(options: new JsonSerializerOptions { WriteIndented = true }));
        }

        return new Outcome(Competition: competition, Name: play.Name, Route: play.Route, Run: run, Unrun: null);
    }

    // The conditions a comparison reads that the verb states: what must be alike for two runs' numbers to mean the same,
    // written from what it asked for and the machine it ran on. The World's own (its table, adapter, window, topology and
    // overlay) join them as the run is folded.
    private static JsonObject Conditions(RouteOptions options, ParseResult parse, string backend, bool headless, string world, Leg leg) {
        var conditions = new JsonObject {
            ["world"] = world,
            ["backend"] = backend,
            ["shape"] = (headless ? "headless" : "windowed"),
            ["profile"] = parse.GetValue(options.Profile),
            ["uncapped"] = (!headless && parse.GetValue(options.Uncapped)),
            ["at"] = (parse.GetValue(options.At) is { } at ? at : 0),
            ["loops"] = parse.GetValue(options.Loops),
            ["remote"] = leg.Remote,
            ["seats"] = leg.Seats,
            ["os"] = RuntimeInformation.OSDescription,
            ["cpus"] = Environment.ProcessorCount,
        };

        if (!headless && (parse.GetValue(options.Width) is null)) {
            conditions["frameBar"] = (parse.GetValue(options.Profile) is { } profile and not "none" ? profile : "auto");
        }
        if (parse.GetValue(options.Jitter) is var jitterMs and > 0) {
            conditions["jitterMilliseconds"] = jitterMs;
            conditions["jitterSeed"] = parse.GetValue(options.JitterSeed);
        }
        if (ValidateConsoleSettings(parse.GetValue(options.ConsoleSettings)) is { Length: > 0 } consoleSettings) {
            conditions["settings"] = new JsonArray([.. consoleSettings.Select(static line => JsonValue.Create(line))]);
        }

        return conditions;
    }

    // One run as a report holds it: the World's own report with its readings' raw answers replaced by their change across
    // each chapter and the chapter's memory census, and the conditions beside it: the verb's, and the World's own.
    private static JsonObject Fold(JsonObject world, JsonObject conditions, string backend, string leg, string routeName, HostCompetitionReport? competition) {
        var run = (JsonObject)JsonNode.Parse(world.ToJsonString())!;
        var profile = (run["profile"] as JsonObject);
        var hostBar = profile?["hostMemoryCapBytes"]?.GetValue<long>();
        var deviceBar = profile?["deviceMemoryCapBytes"]?.GetValue<long>();

        run["machine"] = BenchmarkConditions.Machine(run: run, competition: competition);
        // The budget an iteration is judged against is the World's, which says it whether or not the verb named one.
        conditions["budgetMilliseconds"] = world["budgetMilliseconds"]?.DeepClone();
        conditions["table"] = profile?["table"]?.DeepClone();
        conditions["adapter"] = (profile?["adapter"] ?? run["adapter"]?["adapter"])?.DeepClone();
        conditions["topology"] = run["topology"]?["kind"]?.DeepClone();
        conditions["overlay"] = run["overlay"]?["enabledAtEntry"]?.DeepClone();
        conditions["width"] = run["window"]?["width"]?.DeepClone();
        conditions["height"] = run["window"]?["height"]?.DeepClone();
        conditions["pacing"] = run["window"]?["pacing"]?.DeepClone();
        conditions["presentMode"] = run["window"]?["presentMode"]?.DeepClone();
        run["backend"] = backend;
        run["leg"] = leg;
        run["conditions"] = conditions;
        run["route"] = routeName;
        foreach (var loop in (run["loops"] as JsonArray ?? []).OfType<JsonObject>()) {
            foreach (var chapter in (loop["chapters"] as JsonArray ?? []).OfType<JsonObject>()) {
                var (readings, unmeasured) = BenchmarkMetrics.Readings(chapter["reads"] as JsonArray);

                chapter["census"] = BenchmarkCensus.Of(chapter: chapter, deviceBarBytes: deviceBar, hostBarBytes: hostBar);
                _ = chapter.Remove("reads");
                chapter["readings"] = readings;
                chapter["unmeasured"] = unmeasured;
            }
        }

        return run;
    }

    // Every number of every chapter as a metric named run, backend, loop kind, chapter and metric, its samples the runs
    // of that leg and backend, so puck measure reads one as /metrics/<name>/median.
    internal static Dictionary<string, BenchMetric> Metrics(JsonArray runs) {
        var samples = new Dictionary<string, (string Unit, List<double> Values)>(StringComparer.Ordinal);

        void Add(string name, BenchmarkMetric metric) {
            if (!samples.TryGetValue(name, out var values)) {
                samples.Add(name, values = (metric.Unit, []));
            }
            values.Values.Add(metric.Value);
        }

        foreach (var run in runs.OfType<JsonObject>()) {
            var backend = run["backend"]!.GetValue<string>();
            var leg = BenchmarkMetrics.Slug(run["leg"]!.GetValue<string>());

            if (run["authority"] is JsonObject authority) {
                foreach (var (name, metric) in BenchmarkMetrics.OfAuthority(authority)) {
                    Add($"{leg}.{backend}.authority.{name}", metric);
                }
            }
            foreach (var loop in (run["loops"] as JsonArray ?? []).OfType<JsonObject>()) {
                var kind = loop["kind"]!.GetValue<string>();
                var slugs = new HashSet<string>(StringComparer.Ordinal);

                foreach (var chapter in (loop["chapters"] as JsonArray ?? []).OfType<JsonObject>()) {
                    var slug = BenchmarkMetrics.Slug(chapter["name"]!.GetValue<string>());

                    for (var suffix = 2; !slugs.Add(slug); suffix++) {
                        slug = $"{BenchmarkMetrics.Slug(chapter["name"]!.GetValue<string>())}-{suffix}";
                    }
                    foreach (var (name, metric) in BenchmarkMetrics.Of(chapter)) {
                        Add($"{leg}.{backend}.{kind}.{slug}.{name}", metric);
                    }
                }
            }
        }

        return samples.ToDictionary(static pair => pair.Key, static pair => BenchMetric.Of(pair.Value.Unit, pair.Value.Values), StringComparer.Ordinal);
    }

    private static Dictionary<string, string> Settings(RouteOptions options, ParseResult parse, string route, string world, WorldBackendPreference?[] backends, Tour? tour) {
        var settings = new Dictionary<string, string> {
            ["route"] = route,
            ["chapter"] = (((parse.GetValue(options.Chapters) ?? []) is { Length: > 0 } chapters) ? string.Join(',', chapters) : "(every)"),
            ["world"] = PuckPaths.Normalize(world),
            ["backends"] = string.Join(',', backends.Select(BackendToken)),
            ["samples"] = parse.GetValue(options.Samples).ToString(CultureInfo.InvariantCulture),
            ["timeoutSeconds"] = parse.GetValue(options.Timeout).ToString(CultureInfo.InvariantCulture),
        };

        if (tour is not null) {
            settings["chapters"] = string.Join(',', tour.Stops.Select(static stop => stop.Name));
            settings["mode"] = (parse.GetValue(options.Window) ? WindowKind : SettledKind);
            settings["ticks"] = parse.GetValue(options.Ticks).ToString(CultureInfo.InvariantCulture);
            settings["gpuPasses"] = (parse.GetValue(options.AllPasses) ? "(all)" : string.Join(',', parse.GetValue(options.Passes) ?? []));
        } else {
            settings["remote"] = (parse.GetValue(options.Remote) ?? "(in process)");
            settings["seats"] = parse.GetValue(options.Seats).ToString(CultureInfo.InvariantCulture);
            settings["loops"] = parse.GetValue(options.Loops).ToString(CultureInfo.InvariantCulture);
            settings["at"] = (parse.GetValue(options.At)?.ToString(CultureInfo.InvariantCulture) ?? "(boot)");
            settings["profile"] = (parse.GetValue(options.Profile) ?? "auto");
            settings["uncapped"] = parse.GetValue(options.Uncapped).ToString();
        }
        if (parse.GetValue(options.Jitter) is var jitterMs and > 0) {
            settings["jitterMilliseconds"] = jitterMs.ToString(CultureInfo.InvariantCulture);
            settings["jitterSeed"] = parse.GetValue(options.JitterSeed).ToString(CultureInfo.InvariantCulture);
        }
        if (ValidateConsoleSettings(parse.GetValue(options.ConsoleSettings)) is { Length: > 0 } consoleSettings) {
            settings["settings"] = string.Join("; ", consoleSettings);
        }

        return settings;
    }
}
