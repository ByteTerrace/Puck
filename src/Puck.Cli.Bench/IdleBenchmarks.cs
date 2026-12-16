using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Puck.Abstractions;
using Puck.Abstractions.Counting;
using Puck.Cli.Profile;
using Puck.Cli.Sweep;
using Puck.Commands;
using Puck.Launcher;
using Puck.World;

namespace Puck.Cli.Bench;

/// <summary><c>puck bench idle</c>: an instrument of the work a settled World does held still, and of the work a one-cell
/// state edit and a one-shape edit cause beyond the still rate.</summary>
public static partial class IdleBenchmarks {
    private const string IdleVerb = "bench idle";
    // The headline metrics a reading reports.
    private static readonly string[] MetricNames = ["still.work-counts", "still.frame-thread-bytes-per-iteration", "still.sampled-allocated-bytes", "state-edit.world-scale-counts", "shape-edit.world-scale-counts"];
    // An edit's work past the still rate in one count is judged to scale with the world when it is at least this share
    // of what the count held when the still window opened: the work the World did to build and settle the whole world
    // (for a peak, the largest single step of it). A one-cell or one-shape edit proportional to itself costs that cell's
    // or shape's share of the world, a few percent at most in a lab and far less in the gallery; a quarter or more means
    // the edit redid a large part of the world's work, and a whole rehash or rebuild reads about one.
    private const double WorldShare = 0.25;
    // The ticks one world.wait call holds for, so a call answers inside the Operator attachment's call ceiling at any
    // simulation rate down to 10 Hz.
    private const int WaitChunkTicks = 600;
    private const int WaitCallSeconds = 110;
    // The rounds world.wait iteration is asked in, under the same ceiling.
    private const int IterationRoundSeconds = 100;
    private static readonly string[] TimeUnits = ["microseconds", "milliseconds", "nanoseconds", "seconds", "ms", "us", "ns"];

    private sealed class IdleOptions {
        public readonly Option<string> World = new("--world") { DefaultValueFactory = _ => CliPaths.OfficialWorld, Description = $"The world to boot (default {CliPaths.OfficialWorld}); ignored with --attach." };
        public readonly Option<string?> Attach = new("--attach") { Description = "Read a running World instead of booting one: its process id, Operator attachment id or attachment file, such as a World puck_world_start started. Its device profile is left as it stands." };
        public readonly Option<bool> Headless = new("--headless") { Description = "Boot without a window or renderer: the counters and allocation of the simulation alone, with no settle wait and no render counts." };
        public readonly Option<WorldBackendPreference?> Backend = WorldLaunch.BackendOption(description: "The windowed backend to boot (directx or vulkan); omitted, the World chooses.");
        public readonly Option<int> Ticks = CliOptions.Count("--ticks", "Ticks the still window holds, and a headless edit's window (1..144000, default 600: ten seconds at 60 Hz).", 1, 600, 144000);
        public readonly Option<string?> StateEdit = new("--state-edit") { Description = "The console line that makes the one-cell state edit, such as `world.state.cell.set scatterState 0 1`; omitted, no state edit is read." };
        public readonly Option<string?> ShapeEdit = new("--shape-edit") { Description = "The console line that makes the one-shape edit, such as `world.row.set creations scatter-ground document.shapes[name=rolling-hill].position [16,-2.7,-42]`; omitted, no shape edit is read." };
        public readonly Option<string[]> Setup = new("--setup") { AllowMultipleArgumentsPerToken = false, Description = "A console line run before the World settles, such as one that pins a running clock; repeatable, run in order. A refused line ends the reading." };
        public readonly Option<int> EditSeconds = CliOptions.Count("--edit-seconds", "Seconds a windowed edit's loop may take to settle (world.wait iteration) before its window closes unsettled (10..600, default 120).", 10, 120, 600);
        public readonly Option<bool> NoTrace = new("--no-trace") { Description = "Record no allocation trace over the still window." };
        public readonly Option<int> Top = CliOptions.Count("--top", "How many allocating stacks, sites, types and threads the allocation reading names (1..100, default 12).", 1, 12, 100);
        public readonly Option<string> Profile = new("--profile") { DefaultValueFactory = _ => "auto", Description = "The device profile a booted windowed World applies before settling (`world.device-profile`), and whose frame bar sizes its window: a name of render.devices, auto (the default) or none." };
        public readonly Option<int> Timeout = CliOptions.Count("--timeout-seconds", "The reading's wall-time limit, boot and settling included (60..7200, default 1800).", 60, 1800, 7200);
        public readonly Option<string?> Cache = new("--cache-dir") { Description = "The mesh cache directory a booted World uses." };
        public readonly Option<string?> Artifact = new(MeasuredCommand.ArtifactOption) { Description = "A World build's Puck.World.dll to boot in place of the checkout's own build." };
        public readonly Option<string?> Output = new(MeasuredCommand.OutputOption) { Description = "Parent of a unique run directory that receives report.json (puck.bench.v1, verb bench idle), the World's logs and still.nettrace." };
        public readonly Option<bool> Json = new("--json") { Description = "Print the report on standard output, with the summary on standard error." };
        public MeasuredCommand Command { get; }

        public IdleOptions() => Command = new MeasuredCommand("idle", "Read the work a settled World does held still, the work a one-cell state edit and a one-shape edit cause beyond the still rate and whether it scales with the world, and the still window's allocation by stack.", new MeasuredLane(Pointer: static (_, pointer) => BenchFigures.Pointer(pointer: pointer, named: MetricNames.Contains, samples: 1, described: string.Join(separator: ", ", values: MetricNames))) {
            ConsoleLines = [StateEdit, ShapeEdit, Setup],
        }) {
            World, Attach, Headless, Backend, Ticks, StateEdit, ShapeEdit, Setup, EditSeconds, NoTrace, Top, Profile, Timeout, Cache, Artifact, Output, Json,
        };
    }

    /// <summary>Creates the <c>idle</c> lane.</summary>
    /// <returns>The lane.</returns>
    public static MeasuredCommand Create() {
        var options = new IdleOptions();

        options.Command.SetAction((parse, token) => Task.FromResult(RunIdle(options: options, parse: parse, token: token)));
        options.Command.Detail($"""
            An instrument, never a gate: it records no ceiling or baseline, and its exit status says only whether the
            reading was taken. It boots a World running (or reads one with --attach), runs each --setup line, waits for a
            windowed World's settled stamp (world.benchmark settled; at most ten minutes, after which it reads partial and
            says what stood), and then takes windows. Each window opens with `world.counters mark` (every count recorded,
            every peak cleared), `host.frames reset` and `host.frames ticks begin`, and closes with `host.frames ticks end`,
            `world.counters since --json` and `host.frames`; it names its ticks, host iterations, the frame thread's
            allocated bytes per iteration and its collections, and the settled stamp at both ends.
            The still window holds --ticks ticks with nothing sent but world.wait. Every count that moved is listed with
            its source and rate per iteration and per tick, sorted into work (should be zero), cadence (a count within one of
            the window's iterations or ticks: it counts frames or ticks themselves) and timings (a time unit). Unless
            --no-trace, `profile allocations`' trace (the runtime's allocation samples with stacks) runs from just after the
            mark until the tick window closes, and the reading names the top allocating stacks, sites, types and threads,
            or says unreadable when the trace held no samples it could have.
            Each edit window (--state-edit, then --shape-edit) begins a world.iteration loop for its edit (live for the state
            edit), sends the line and holds until the loop settles (world.wait iteration, --edit-seconds), or --ticks ticks
            headless. Proportional is judged per count: its expected work is the still window's rate times the edit window's
            iterations (ticks headless), its excess is the rest (for a peak, its value when above the still window's), and its
            world reference is what `world.counters mark --json` recorded at the still window's open: the work the World did to
            build and settle the world, or the largest step of it for a peak. A count whose excess is at least
            {WorldShare:0.##} of its reference scales with the world; one below it scales with the edit; one whose reference is
            zero is edit-only, work the world's build never did. GPU transfer ledgers' host writes and copies are judged the
            same way. report.json (puck.bench.v1, verb `{IdleVerb}`) holds the reading under `benchmark`.
            Exit 0: every window was read. Exit 1: a window failed. Exit 2: a refusal or a boot that failed.
            """);

        return options.Command;
    }

    private static int RunIdle(IdleOptions options, ParseResult parse, CancellationToken token) {
        var root = RepositoryPaths.RequireRoot();
        var attach = parse.GetValue(options.Attach);
        var headless = parse.GetValue(options.Headless);
        var json = parse.GetValue(options.Json);
        var print = (json ? Console.Error : Console.Out);
        var directory = RouteBenchmarks.RunDirectory(output: parse.GetValue(options.Output));
        var world = Path.GetFullPath(path: parse.GetValue(options.World)!);
        var ticks = parse.GetValue(options.Ticks);

        if ((attach is not null) && (headless || (parse.GetValue(options.Artifact) is not null) || (parse.GetValue(options.Cache) is not null) || (parse.GetValue(options.Backend) is not null))) {
            return CliExit.Refuse(IdleVerb, "--attach", "reads a running World as it stands; --headless, --backend, --world-artifact and --cache-dir choose a World to boot.");
        }

        _ = Directory.CreateDirectory(path: directory);

        using var budget = new SuiteBudget(TimeSpan.FromSeconds(seconds: parse.GetValue(options.Timeout)), token);
        WorldBuild? build = null;
        SweepWorld? live;

        if (attach is not null) {
            if (!SweepWorld.TryAttach(world: attach, budget: budget, session: out live, error: out var attachError)) {
                return CliExit.Refuse(IdleVerb, "--attach", attachError);
            }
        } else {
            var shape = (headless ? WorldShape.Headless : WorldShape.Windowed);
            var backend = (headless ? null : parse.GetValue(options.Backend));

            if (!WorldLaunch.TryResolve(IdleVerb, root, directory, parse.GetValue(options.Artifact), WorldLaunch.NeedsSpirv(shape, backend), out build, out var buildError,
                cancellationToken: token, requiresVulkan: backend == WorldBackendPreference.Vulkan)) {
                return CliExit.Refuse(IdleVerb, "build", buildError);
            }

            var profile = (parse.GetValue(options.Profile) ?? "auto");
            var request = new WorldLaunchRequest(IdleVerb, build.Path) {
                Arguments = [
                    .. (headless ? [] : new[] { "--frame-bar", ((profile == "none") ? "auto" : profile) }),
                    .. ((parse.GetValue(options.Cache) is { } cache) ? new[] { "--cache-dir", Path.GetFullPath(path: cache) } : [])],
                Backend = backend,
                ExitAfterSeconds = WorldLaunch.Backstop(TimeSpan.FromSeconds(seconds: parse.GetValue(options.Timeout))),
                Shape = shape,
                StateDirectory = Path.Combine(directory, "state"),
                Timing = true,
                World = world,
            };

            if (!SweepWorld.TryBoot(request, directory, RouteBenchmarks.BootTimeout, budget, out live, out var bootError)) {
                build.Dispose();

                return CliExit.Refuse(IdleVerb, "boot", $"the World did not boot: {bootError}");
            }
        }

        using var held = build;
        using var session = live!;
        var windowed = (session.Leg == SweepLegs.Windowed);
        var reading = new JsonObject {
            ["world"] = ((attach is null) ? PuckPaths.Normalize(path: world) : $"(attached {attach})"),
            ["processId"] = session.ProcessId,
            ["shape"] = (windowed ? "windowed" : "headless"),
            ["rule"] = new JsonObject {
                ["worldShare"] = WorldShare,
                ["text"] = $"an edit's excess over the still rate, per count, at or above {WorldShare:0.##} of the count's value when the still window opened (the work of building and settling the world; a peak's largest step) scales with the world",
            },
        };
        var failures = new List<string>();
        string? partial = null;

        try {
            if (windowed) {
                RouteBenchmarks.WaitForRenderer(budget: budget, live: session, print: print.Write, verb: IdleVerb);
                if (attach is null) {
                    var profile = session.Run($"world.device-profile {CommandEcho.Quote(parse.GetValue(options.Profile) ?? "auto")}", 60);

                    if (!profile.Ok) {
                        throw new InvalidOperationException($"the World refused the device profile: {profile.Output}");
                    }
                    print.WriteLine($"{IdleVerb}: {profile.Output}");
                }
            }

            var setup = new JsonArray();

            foreach (var line in (parse.GetValue(options.Setup) ?? [])) {
                var answer = session.Run(line, 60);

                setup.Add(item: new JsonObject { ["line"] = line, ["answer"] = answer.Output });
                if (!answer.Ok) {
                    throw new InvalidOperationException($"the World refused the setup line '{line}': {answer.Output}");
                }
            }
            reading["setup"] = setup;
            if (windowed && (session.WaitForSettled(settle: TimeSpan.FromSeconds(seconds: RouteBenchmarks.DefaultSettleSeconds), progress: line => print.Write($"{IdleVerb}: {line}\n")) is { } unsettled)) {
                print.WriteLine($"{IdleVerb}: {unsettled}; taking a partial reading");
            }

            JsonObject? reference = null;
            var still = TakeWindow(live: session, name: "still", reference: ref reference, hold: (live, _) => {
                if (parse.GetValue(options.NoTrace)) {
                    WaitTicks(live: live, ticks: ticks);

                    return null;
                }

                return TraceWhile(directory: directory, live: live, wait: () => WaitTicks(live: live, ticks: ticks));
            });

            var judgedStill = JudgeStill(window: still, top: parse.GetValue(options.Top));

            reading["still"] = judgedStill;
            print.Write(StillSummary(still: judgedStill));
            if (judgedStill["allocations"]?["contradiction"]?.GetValue<string>() is { } contradiction) {
                failures.Add(item: $"instruments disagree: {contradiction}");
            }
            if (judgedStill["frames"]?["provenance"]?.GetValue<string>() is { } provenance) {
                print.WriteLine($"{IdleVerb}: still window provenance: {provenance}");
                if (provenance.StartsWith(Puck.Hosting.ReadingProvenance.PartialMark, StringComparison.Ordinal)) {
                    partial = provenance;
                }
            }

            var edits = new JsonArray();

            foreach (var (kind, line) in new[] { ("state", parse.GetValue(options.StateEdit)), ("shape", parse.GetValue(options.ShapeEdit)) }) {
                if (line is null) {
                    continue;
                }

                var window = TakeWindow(live: session, name: $"{kind}-edit", reference: ref reference, hold: (live, opened) => {
                    if (windowed) {
                        _ = live.Run($"world.iteration begin idle-{kind}-edit{((kind == "state") ? " live" : string.Empty)}", 30);
                    }

                    var answer = live.Run(line, 60);

                    opened["edit"] = line;
                    opened["editAnswer"] = answer.Output;
                    if (!answer.Ok) {
                        opened["refused"] = answer.Output;

                        return null;
                    }
                    if (windowed) {
                        opened["iteration"] = WaitIteration(live: live, seconds: parse.GetValue(options.EditSeconds));
                    } else {
                        WaitTicks(live: live, ticks: ticks);
                    }

                    return null;
                });

                window["kind"] = kind;
                if (window["refused"] is { } refused) {
                    failures.Add(item: $"{kind} edit refused: {refused}");
                }
                edits.Add(item: JudgeEdit(edit: window, still: still, reference: reference!));
                print.Write(EditSummary(edit: (JsonObject)edits[^1]!));
            }
            reading["edits"] = edits;
        } catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException or IOException or TimeoutException or JsonException) {
            failures.Add(item: exception.Message);
            Console.Error.WriteLine(value: $"{IdleVerb}: {exception.Message}; evidence {PuckPaths.Normalize(path: directory)}");
        }

        reading["failures"] = new JsonArray(items: failures.Select(static failure => (JsonNode?)failure).ToArray());

        var report = BenchReport.Start(IdleVerb, ((build is null) ? new BenchBuild(Path: $"(attached {attach})", Version: "unstated", Identity: string.Empty) : BenchBuild.Of(build.Path)), 1, new Dictionary<string, string> {
            ["world"] = reading["world"]!.GetValue<string>(),
            ["ticks"] = ticks.ToString(CultureInfo.InvariantCulture),
            ["stateEdit"] = (parse.GetValue(options.StateEdit) ?? "(none)"),
            ["shapeEdit"] = (parse.GetValue(options.ShapeEdit) ?? "(none)"),
            ["setup"] = string.Join(separator: " ; ", values: parse.GetValue(options.Setup) ?? []),
            ["trace"] = (!parse.GetValue(options.NoTrace)).ToString(),
        }) with {
            Complete = (failures.Count == 0),
            Conditions = (partial ?? BenchmarkConditions.Clean),
            Metrics = IdleMetrics(reading: reading),
            Benchmark = reading,
        };

        _ = report.Write(directory);
        if (json) {
            Console.WriteLine(report.ToJson());
        } else {
            print.WriteLine($"{IdleVerb}: report {PuckPaths.Normalize(path: Path.Combine(path1: directory, path2: "report.json"))}");
        }

        return ((failures.Count == 0) ? CliExit.Success : CliExit.Failed);
    }

    // One window: counters marked, the frame timeline reset and a tick window opened; the hold (which returns the still
    // window's allocation trace, or null); then the tick window closed and the trace stopped, what moved read and the
    // frame timeline read at once, so the counters, the iterations and the ticks cover the same span to about one
    // iteration, and the trace read last. The first window's mark answers what it recorded, the world reference every
    // edit is judged against.
    private static JsonObject TakeWindow(SweepWorld live, string name, ref JsonObject? reference, Func<SweepWorld, JsonObject, IdleTrace?> hold) {
        var window = new JsonObject { ["name"] = name, ["settledAtStart"] = live.Settledness() };

        // A tick window an earlier reader left open would refuse the one this window opens.
        _ = live.Run("host.frames ticks end", 30);

        var mark = live.Run(((reference is null) ? "world.counters mark --json" : "world.counters mark"), 60);

        if (!mark.Ok) {
            throw new InvalidOperationException($"the World refused world.counters mark: {mark.Output}");
        }
        reference ??= ConsoleJson(answer: mark.Output, prefix: "[world.counters: ");
        foreach (var line in new[] { "host.frames reset", "host.frames ticks begin" }) {
            var answer = live.Run(line, 30);

            if (!answer.Ok) {
                throw new InvalidOperationException($"the World refused '{line}': {answer.Output}");
            }
        }

        var trace = hold(live, window);
        var closed = live.Run("host.frames ticks end", 30);

        trace?.Stop();
        window["ticks"] = (closed.Ok ? ConsoleJson(answer: closed.Output, prefix: "[host.frames ticks: ") : null);

        var since = live.Run("world.counters since --json", 60);

        if (!since.Ok) {
            throw new InvalidOperationException($"the World refused world.counters since: {since.Output}");
        }

        var moved = ConsoleJson(answer: since.Output, prefix: "[world.counters: ");

        window["moved"] = moved["moved"]?.DeepClone();
        window["transfers"] = moved["transfers"]?.DeepClone();
        window["gone"] = moved["gone"]?.DeepClone();
        window["frames"] = HostFrames(answer: live.Run($"host.frames {HostFrameTimeline.Capacity}", 30));
        if (trace is not null) {
            window["allocations"] = trace.Read();
        }
        window["settledAtEnd"] = live.Settledness();

        return window;
    }

    // Starts profile allocations' trace of the World and runs the wait. The window stops the trace as its tick window closes,
    // so the readings after it stay out of the trace, and reads it last, once the rundown has been written.
    private static IdleTrace TraceWhile(string directory, SweepWorld live, Action wait) {
        var path = Path.Combine(directory, "still.nettrace");
        var stop = new CancellationTokenSource();
        var trace = new IdleTrace(path: path, recording: AllocationTrace.CollectAsync(cancellationToken: stop.Token, duration: TimeSpan.FromHours(hours: 1), path: path, processId: live.ProcessId), stop: stop);

        wait();

        return trace;
    }

    private sealed class IdleTrace(string path, Task recording, CancellationTokenSource stop) {
        public void Stop() => stop.Cancel();
        public JsonObject Read() {
            using (stop) {
                stop.Cancel();
                try {
                    recording.GetAwaiter().GetResult();
                } catch (Exception exception) when (exception is Microsoft.Diagnostics.NETCore.Client.ServerNotAvailableException or IOException or InvalidOperationException or UnauthorizedAccessException) {
                    return new JsonObject { ["unreadable"] = $"the trace could not be recorded: {exception.Message}" };
                }
            }

            var report = AllocationTrace.Read(path: path, thread: null);
            var reading = new JsonObject { ["trace"] = PuckPaths.Normalize(path: path), ["sampler"] = report.Sampler.ToString(), ["report"] = JsonSerializer.SerializeToNode(value: report) };

            if (report.Sampler == AllocationSampler.None) {
                reading["unreadable"] = "the trace holds neither GCAllocationTick nor AllocationSampled events, so it cannot see allocation";
            }

            return reading;
        }
    }

    // Holds the World for a number of ticks, in calls each inside the attachment's call ceiling.
    private static void WaitTicks(SweepWorld live, int ticks) {
        for (var left = ticks; left > 0; left -= WaitChunkTicks) {
            var answer = live.Run($"world.wait {Math.Min(val1: left, val2: WaitChunkTicks).ToString(CultureInfo.InvariantCulture)}", WaitCallSeconds);

            if (!answer.Ok) {
                throw new InvalidOperationException($"the World refused world.wait: {answer.Output}");
            }
        }
    }

    // Holds until the latest edit loop settles or the seconds pass, in rounds inside the call ceiling, and returns the
    // World's last answer, which names the loop and whether it settled.
    private static string WaitIteration(SweepWorld live, int seconds) {
        var last = string.Empty;

        for (var left = seconds; left > 0; left -= IterationRoundSeconds) {
            var round = Math.Min(val1: left, val2: IterationRoundSeconds);
            var answer = live.Run($"world.wait iteration {round.ToString(CultureInfo.InvariantCulture)}", round + 10);

            last = answer.Output;
            if (answer.Ok || !last.Contains("not settled", StringComparison.Ordinal)) {
                break;
            }
        }

        return last;
    }

    // The JSON object a console answer carries after its prefix, before its closing bracket.
    private static JsonObject ConsoleJson(string answer, string prefix) {
        var text = answer.Trim();

        if (!text.StartsWith(prefix, StringComparison.Ordinal) || !text.EndsWith(']')) {
            throw new InvalidDataException($"the World answered '{(text.Length > 200 ? text[..200] : text)}', not {prefix.Trim()} JSON");
        }

        return (JsonNode.Parse(text[prefix.Length..^1]) as JsonObject) ?? throw new InvalidDataException($"{prefix.Trim()} answered no JSON object");
    }

    [GeneratedRegex(@"^\[host\.frames: (?<iterations>\d+) iterations")]
    private static partial Regex HostFramesIterations();
    [GeneratedRegex(@"frame thread allocated: avg=(?<avg>\d+) p50=(?<p50>\d+) p99=(?<p99>\d+) max=(?<max>\d+) total=(?<total>\d+) bytes")]
    private static partial Regex HostFramesAllocated();
    [GeneratedRegex(@"\| (?<collections>\d+) collections pausing (?<pause>[\d.]+) ms\]")]
    private static partial Regex HostFramesCollections();

    private const string ProvenancePrefix = "provenance: ";

    // The window's host iterations, the frame thread's allocated bytes per iteration and the collections, from host.frames.
    private static JsonObject HostFrames(SweepAnswer answer) {
        var frames = new JsonObject { ["answer"] = answer.Output };

        if (HostFramesIterations().Match(answer.Output) is { Success: true } iterations) {
            frames["iterations"] = long.Parse(iterations.Groups["iterations"].Value, CultureInfo.InvariantCulture);
        } else if (answer.Output.Contains("no iterations recorded", StringComparison.Ordinal)) {
            frames["iterations"] = 0L;
        }
        if (HostFramesAllocated().Match(answer.Output) is { Success: true } allocated) {
            frames["frameThreadAllocatedBytes"] = new JsonObject {
                ["perIterationMean"] = long.Parse(allocated.Groups["avg"].Value, CultureInfo.InvariantCulture),
                ["perIterationP50"] = long.Parse(allocated.Groups["p50"].Value, CultureInfo.InvariantCulture),
                ["perIterationP99"] = long.Parse(allocated.Groups["p99"].Value, CultureInfo.InvariantCulture),
                ["perIterationMax"] = long.Parse(allocated.Groups["max"].Value, CultureInfo.InvariantCulture),
                ["total"] = long.Parse(allocated.Groups["total"].Value, CultureInfo.InvariantCulture),
            };
        }
        if (HostFramesCollections().Match(answer.Output) is { Success: true } collections) {
            frames["collections"] = long.Parse(collections.Groups["collections"].Value, CultureInfo.InvariantCulture);
            frames["pauseMs"] = double.Parse(collections.Groups["pause"].Value, CultureInfo.InvariantCulture);
        }
        // The World stamps the window it describes (HostFrameTimeline.Describe's last line).
        if (answer.Output.Split('\n').Select(static line => line.Trim()).FirstOrDefault(static line => line.StartsWith(ProvenancePrefix, StringComparison.Ordinal)) is { } provenance) {
            frames["provenance"] = provenance[ProvenancePrefix.Length..];
        }

        return frames;
    }

    // One count that moved in a window, the transfer ledgers' host writes and copies among them, keyed for lining a window
    // up with the still window and the world reference.
    private readonly record struct IdleEntry(string Key, string Source, string? Node, string Kind, string Unit, bool Peak, long Change, long End);

    private static List<IdleEntry> Entries(JsonObject window) {
        var entries = new List<IdleEntry>();

        foreach (var moved in (window["moved"] as JsonArray ?? []).OfType<JsonObject>()) {
            var source = moved["source"]!.GetValue<string>();
            var node = moved["node"]?.GetValue<string>();
            var kind = moved["kind"]!.GetValue<string>();

            entries.Add(item: new IdleEntry(Key: $"{source}|{node}|{kind}", Source: source, Node: node, Kind: kind, Unit: moved["unit"]!.GetValue<string>(), Peak: (moved["peak"]?.GetValue<bool>() == true), Change: moved["change"]!.GetValue<long>(), End: moved["end"]!.GetValue<long>()));
        }
        foreach (var ledger in (window["transfers"] as JsonArray ?? []).OfType<JsonObject>()) {
            foreach (var field in TransferFields) {
                var change = ledger[field]?.GetValue<long>() ?? 0L;

                if (change != 0L) {
                    entries.Add(item: new IdleEntry(Key: TransferKey(domain: ledger["domain"]!.GetValue<long>(), field: field), Source: "gpu.transfers", Node: ledger["node"]?.GetValue<string>(), Kind: field, Unit: (field.EndsWith("bytes", StringComparison.Ordinal) ? "bytes" : "count"), Peak: false, Change: change, End: change));
                }
            }
        }

        return entries;
    }

    private static readonly string[] TransferFields = ["host-write-operations", "host-write-bytes", "copy-operations", "buffer-copy-bytes"];

    private static string TransferKey(long domain, string field) => string.Create(CultureInfo.InvariantCulture, $"gpu.transfers|domain:{domain}|{field}");

    private static long Iterations(JsonObject window) => (window["frames"]?["iterations"]?.GetValue<long>() ?? 0L);

    private static long TickCount(JsonObject window) => (window["ticks"]?["ticks"]?.GetValue<long>() ?? 0L);

    // The still window with each moved count placed as work, cadence or a timing, and its rates.
    private static JsonObject JudgeStill(JsonObject window, int top) {
        var iterations = Iterations(window: window);
        var ticks = TickCount(window: window);
        var work = new JsonArray();
        var cadence = new JsonArray();
        var timings = new JsonArray();

        foreach (var entry in Entries(window: window)) {
            var line = new JsonObject {
                ["source"] = entry.Source,
                ["node"] = entry.Node,
                ["kind"] = entry.Kind,
                ["unit"] = entry.Unit,
                ["peak"] = entry.Peak,
                ["change"] = entry.Change,
                ["perIteration"] = ((iterations > 0) && !entry.Peak ? ((double)entry.Change / iterations) : null),
                ["perTick"] = ((ticks > 0) && !entry.Peak ? ((double)entry.Change / ticks) : null),
            };

            if (TimeUnits.Contains(entry.Unit, StringComparer.Ordinal)) {
                timings.Add(item: line);
            } else if (!entry.Peak && (Paces(change: entry.Change, span: iterations) || Paces(change: entry.Change, span: ticks))) {
                cadence.Add(item: line);
            } else {
                work.Add(item: line);
            }
        }

        var judged = (JsonObject)window.DeepClone();

        judged["work"] = work;
        judged["cadence"] = cadence;
        judged["timings"] = timings;
        judged["verdict"] = ((work.Count == 0) ? "zero" : "moved");
        if (judged["allocations"] is JsonObject allocations && (allocations["report"] is JsonObject report)) {
            allocations["report"] = TopOf(report: report, top: top);

            // Sampling is random but dense: the runtime samples about once per sampling distance, so a frame thread that
            // alone allocated several distances and drew no sample says the trace missed what happened, not that nothing
            // did.
            var frameBytes = (judged["frames"]?["frameThreadAllocatedBytes"]?["total"]?.GetValue<long>() ?? 0L);

            if ((allocations["unreadable"] is null) && ((report["Ticks"]?.GetValue<long>() ?? 0L) == 0L) && (frameBytes >= (UnsampledDistances * RuntimeAllocationSampling.DistanceBytes))) {
                // Two instruments observed one quantity and disagree: an error in the instruments, never a reading.
                allocations["unreadable"] = string.Create(CultureInfo.InvariantCulture, $"the trace sampled nothing while the frame thread alone allocated {frameBytes} bytes");
                allocations["contradiction"] = allocations["unreadable"]!.GetValue<string>();
            }
        }

        return judged;
    }

    // A count paces the window, rather than doing work in it, when it moved once per iteration or once per tick: within
    // one either way, since the counters are read one console command away from each of the window's edges.
    private static bool Paces(long change, long span) => ((span > 0) && (Math.Abs(change - span) <= 1L));

    // The sampling distances a frame thread allocates before a trace that sampled none of it is judged unreadable; the
    // chance of drawing no sample across ten distances is below one in ten thousand.
    private const long UnsampledDistances = 10L;

    // The allocation report cut to its top entries, so a report names the largest stacks rather than every one.
    private static JsonObject TopOf(JsonObject report, int top) {
        var cut = (JsonObject)report.DeepClone();

        foreach (var list in new[] { "Threads", "Types", "Sites", "Frames", "Paths" }) {
            if (cut[list] is JsonArray array) {
                cut[list] = new JsonArray(items: array.Take(top).Select(static item => item?.DeepClone()).ToArray());
            }
        }

        return cut;
    }

    // An edit window with each moved count judged against the still rate and the world reference.
    private static JsonObject JudgeEdit(JsonObject edit, JsonObject still, JsonObject reference) {
        var references = new Dictionary<string, long>(StringComparer.Ordinal);

        foreach (var marked in (reference["marked"] as JsonArray ?? []).OfType<JsonObject>()) {
            var source = marked["source"]!.GetValue<string>();
            var node = marked["node"]?.GetValue<string>();

            foreach (var (kind, value) in (marked["counts"] as JsonObject ?? [])) {
                references[$"{source}|{node}|{kind}"] = value!.GetValue<long>();
            }
        }
        foreach (var ledger in (reference["transfers"] as JsonArray ?? []).OfType<JsonObject>()) {
            foreach (var field in TransferFields) {
                references[TransferKey(domain: ledger["domain"]!.GetValue<long>(), field: field)] = (ledger[field]?.GetValue<long>() ?? 0L);
            }
        }

        var stillEntries = Entries(window: still).ToDictionary(static entry => entry.Key, StringComparer.Ordinal);
        var byIterations = ((Iterations(window: edit) > 0) && (Iterations(window: still) > 0));
        var editSpan = (byIterations ? Iterations(window: edit) : TickCount(window: edit));
        var stillSpan = (byIterations ? Iterations(window: still) : TickCount(window: still));
        var judged = (JsonObject)edit.DeepClone();
        var entries = new JsonArray();
        var worldScale = new JsonArray();

        foreach (var entry in Entries(window: edit)) {
            var steady = stillEntries.GetValueOrDefault(entry.Key);
            var expected = (entry.Peak ? steady.End : ((stillSpan > 0) ? ((double)steady.Change * editSpan / stillSpan) : 0.0));
            var excess = (entry.Peak ? ((entry.End > steady.End) ? entry.End : 0.0) : Math.Max(val1: 0.0, val2: entry.Change - expected));
            long? world = (references.TryGetValue(entry.Key, out var value) ? value : null);
            var share = (((world is { } whole) && (whole > 0)) ? (excess / whole) : (double?)null);
            var verdict = ((excess <= 0.0) ? "steady" : ((share is not { } part) ? "edit-only" : ((part >= WorldShare) ? "world" : "edit")));
            var line = new JsonObject {
                ["source"] = entry.Source,
                ["node"] = entry.Node,
                ["kind"] = entry.Kind,
                ["unit"] = entry.Unit,
                ["peak"] = entry.Peak,
                ["change"] = entry.Change,
                ["expected"] = expected,
                ["excess"] = excess,
                ["world"] = world,
                ["share"] = share,
                ["verdict"] = verdict,
            };

            entries.Add(item: line);
            if (verdict == "world") {
                worldScale.Add(item: line.DeepClone());
            }
        }

        judged["basis"] = (byIterations ? "iterations" : "ticks");
        judged["entries"] = entries;
        judged["scalesWithWorld"] = worldScale;

        return judged;
    }

    private static string Describe(JsonObject line) {
        var node = (line["node"]?.GetValue<string>() is { } name ? $" node {name}" : string.Empty);

        return $"{line["source"]}{node} {line["kind"]}";
    }

    private static string StillSummary(JsonObject still) {
        var writer = new StringWriter(CultureInfo.InvariantCulture);
        var frames = still["frames"] as JsonObject;
        var work = (still["work"] as JsonArray ?? []).OfType<JsonObject>().ToArray();

        writer.WriteLine($"{IdleVerb}: still window: {TickCount(window: still)} ticks, {Iterations(window: still)} iterations, settled {still["settledAtStart"]} -> {still["settledAtEnd"]}: {work.Length} work count(s) moved, {(still["cadence"] as JsonArray)?.Count ?? 0} cadence, {(still["timings"] as JsonArray)?.Count ?? 0} timings");
        foreach (var line in work) {
            writer.WriteLine($"  {Describe(line: line)}: {(line["peak"]?.GetValue<bool>() == true ? "peak " : "+")}{line["change"]} {line["unit"]}{(line["perIteration"] is { } rate ? string.Create(CultureInfo.InvariantCulture, $" ({rate.GetValue<double>():0.###} per iteration)") : string.Empty)}");
        }
        writer.WriteLine($"{IdleVerb}: frame thread allocated {frames?["frameThreadAllocatedBytes"]?["perIterationMean"] ?? (JsonNode)"?"} bytes per iteration (max {frames?["frameThreadAllocatedBytes"]?["perIterationMax"] ?? (JsonNode)"?"}), {frames?["collections"] ?? (JsonNode)"?"} collections");
        if (still["allocations"]?["unreadable"] is { } unreadable) {
            writer.WriteLine($"{IdleVerb}: allocation unreadable: {unreadable}");
        } else if (still["allocations"]?["report"] is JsonObject report) {
            writer.WriteLine($"{IdleVerb}: allocation sampled ({still["allocations"]!["sampler"]}) {report["Ticks"]} samples standing for {report["Bytes"]} bytes; top stacks:");
            foreach (var path in (report["Paths"] as JsonArray ?? []).OfType<JsonObject>()) {
                writer.WriteLine($"  {path["Value"]} bytes {path["Key"]}");
            }
        }

        return writer.ToString();
    }

    private static string EditSummary(JsonObject edit) {
        var writer = new StringWriter(CultureInfo.InvariantCulture);
        var world = (edit["scalesWithWorld"] as JsonArray ?? []).OfType<JsonObject>().ToArray();

        writer.WriteLine($"{IdleVerb}: {edit["kind"]} edit '{edit["edit"]}': {(edit["entries"] as JsonArray)?.Count ?? 0} count(s) moved, {world.Length} scale with the world, settled {edit["settledAtStart"]} -> {edit["settledAtEnd"]}");
        foreach (var line in world) {
            writer.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {Describe(line: line)}: excess {line["excess"]!.GetValue<double>():0} {line["unit"]} = {line["share"]!.GetValue<double>():P0} of the world's {line["world"]}"));
        }

        return writer.ToString();
    }

    // The reading's headline numbers as one-sample metrics, so puck measure can read them.
    private static Dictionary<string, BenchMetric> IdleMetrics(JsonObject reading) {
        var metrics = new Dictionary<string, BenchMetric>(StringComparer.Ordinal);

        if (reading["still"] is JsonObject still) {
            metrics["still.work-counts"] = BenchMetric.Of("count", [(still["work"] as JsonArray)?.Count ?? 0]);
            if (still["frames"]?["frameThreadAllocatedBytes"]?["perIterationMean"]?.GetValue<long>() is { } perIteration) {
                metrics["still.frame-thread-bytes-per-iteration"] = BenchMetric.Of("bytes", [perIteration]);
            }
            if ((still["allocations"]?["unreadable"] is null) && (still["allocations"]?["report"]?["Bytes"]?.GetValue<long>() is { } sampled)) {
                metrics["still.sampled-allocated-bytes"] = BenchMetric.Of("bytes", [sampled]);
            }
        }
        foreach (var edit in (reading["edits"] as JsonArray ?? []).OfType<JsonObject>()) {
            metrics[$"{edit["kind"]}-edit.world-scale-counts"] = BenchMetric.Of("count", [(edit["scalesWithWorld"] as JsonArray)?.Count ?? 0]);
        }

        return metrics;
    }
}
