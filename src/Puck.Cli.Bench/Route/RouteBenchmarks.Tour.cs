using System.CommandLine;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Puck.Abstractions;
using Puck.Cli.Sweep;
using Puck.Maths;
using Puck.World;

namespace Puck.Cli.Bench;

// A tour: a route whose chapters this verb walks itself rather than the World playing them. A sweep plan's tour gives its
// stops, each pinned to its ticks as the sweep pins it; the boot is one chapter of its own. Each chapter's readings are the
// World's own console answers (host.frames, world.gpu-timing), set into the chapter as a World-played route's are, so a
// tour's report holds runs, loops and chapters like any route's.
public static partial class RouteBenchmarks {
    // The loop a settled tour's chapters are reported under, and a windowed tour's.
    internal const string SettledKind = "settled";
    internal const string WindowKind = "window";
    private static readonly string[] FrameFields = ["avg", "p50", "p99", "max"];

    // A tour's name in a report (its plan's path from the repository root, or the boot), its plan and the stops selected.
    private sealed record Tour(string Name, SweepTour Plan, SweepStop[] Stops);

    // One leg of a tour on one backend: everything its World processes need, and where its transcript goes.
    private sealed record TourRun(RouteOptions Options, ParseResult Parse, WorldBuild Build, string Directory, string Root, Tour Tour, WorldBackendPreference? Backend, string World, List<KeyValuePair<string, string>> Rows, Action<string> Print, CancellationToken Token);

    // The readings a settled chapter reports.
    private static IEnumerable<string> SettledMetricNames() => FrameFields.Select(static field => $"host.frames.{field}");

    // The tour a route names and the GPU passes it reads, refusing (ArgumentException) a selection a tour cannot walk.
    private static (Tour Tour, string[] Passes, bool AllPasses) TourSelection(RouteOptions options, ParseResult parse, string root) {
        var named = parse.GetValue(options.Route)!;
        var prefixes = (parse.GetValue(options.Chapters) ?? []);
        var passes = (parse.GetValue(options.Passes) ?? []);
        var allPasses = parse.GetValue(options.AllPasses);
        var window = parse.GetValue(options.Window);
        var headless = parse.GetValue(options.Headless);

        if (passes.Any(string.IsNullOrWhiteSpace) || (passes.Distinct(StringComparer.Ordinal).Count() != passes.Length)) {
            throw new ArgumentException("--gpu-pass names must be nonempty and distinct.");
        }
        if (headless && !window) { throw new ArgumentException("--headless walks a tour only with --window: a settled chapter waits on the renderer."); }
        if (headless && (allPasses || (passes.Length > 0))) { throw new ArgumentException("GPU pass timing requires a windowed run; omit --headless."); }
        if (named == BootRoute) {
            if (window) { throw new ArgumentException($"--window reads a tour's stops; {BootRoute} has none."); }
            if (prefixes.Length > 0) { throw new ArgumentException($"--chapter selects a tour's stops; {BootRoute} is one chapter."); }

            return (new Tour(BootRoute, SweepTour.Empty, [new SweepStop(BootRoute, null, null, [])]), passes, allPasses);
        }
        if (!SweepPlan.TryParse(File.ReadAllText(named), out var parsed, out var error)) { throw new ArgumentException(error); }
        if (prefixes.FirstOrDefault(prefix => !parsed.Tour.Stops.Any(stop => stop.Name.StartsWith(prefix, StringComparison.Ordinal))) is { } unmatched) {
            throw new ArgumentException($"--chapter {unmatched} names no stop of the plan.");
        }

        var selected = parsed.Tour.Stops.Where(stop => (prefixes.Length == 0) || prefixes.Any(prefix => stop.Name.StartsWith(prefix, StringComparison.Ordinal))).ToArray();

        if (selected.Length == 0) { throw new ArgumentException("The plan's tour has no stops."); }

        return (new Tour(RouteName(root: root, path: Path.GetFullPath(named)), parsed.Tour, selected), passes, allPasses);
    }

    // Plays one leg of a tour and returns its run: a settled tour in one World, a windowed one a World a chapter. A chapter
    // that cannot be read ends the leg, keeping the chapters read before it and naming why as the run's failure.
    private static JsonObject PlayTour(TourRun run) {
        var window = run.Parse.GetValue(run.Options.Window);
        var chapters = new JsonArray();
        var played = new JsonObject {
            ["leg"] = run.Tour.Name,
            ["backend"] = BackendToken(backend: run.Backend),
            ["route"] = run.Tour.Name,
            ["start"] = "tour",
            ["conditions"] = TourConditions(run: run),
            ["loops"] = new JsonArray(new JsonObject { ["index"] = 0, ["kind"] = (window ? WindowKind : SettledKind), ["chapters"] = chapters }),
        };

        try {
            if (window) {
                foreach (var stop in run.Tour.Stops) {
                    PlayWindow(run: run, stop: stop, chapters: chapters);
                }
            } else {
                PlaySettled(run: run, chapters: chapters);
            }
            played["complete"] = true;
        } catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException or TimeoutException or IOException) {
            played["complete"] = false;
            played["failure"] = exception.Message;
        }

        return played;
    }

    // What two tour runs must share for their counts to mean the same.
    private static JsonObject TourConditions(TourRun run) {
        var parse = run.Parse;
        var options = run.Options;
        var conditions = new JsonObject {
            ["world"] = PuckPaths.Normalize(path: run.World),
            ["backend"] = BackendToken(backend: run.Backend),
            ["shape"] = (parse.GetValue(options.Headless) ? "headless" : "windowed"),
            ["mode"] = (parse.GetValue(options.Window) ? WindowKind : SettledKind),
            ["ticks"] = parse.GetValue(options.Ticks),
            ["gpuPasses"] = (parse.GetValue(options.AllPasses) ? "(all)" : string.Join(',', parse.GetValue(options.Passes) ?? [])),
            ["width"] = parse.GetValue(options.Width),
            ["height"] = parse.GetValue(options.Height),
            ["os"] = System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            ["cpus"] = Environment.ProcessorCount,
        };

        if (ValidateConsoleSettings(parse.GetValue(options.ConsoleSettings)) is { Length: > 0 } consoleSettings) {
            conditions["settings"] = new JsonArray([.. consoleSettings.Select(static line => JsonValue.Create(line))]);
        }

        return conditions;
    }

    // A chapter of a tour before it is read: its name, and its program's identity (every line and tick it pins), so a
    // comparison names a stop whose lines changed a changed workload.
    private static JsonObject Chapter(SweepTour tour, SweepStop stop) {
        var identity = new IdentityKeyBuilder();

        foreach (var line in (tour.Reset ?? []).Concat(stop.Lines).Concat(stop.After ?? [])) {
            identity.AppendFramed(text: line);
        }
        foreach (var step in (stop.Steps ?? [])) {
            identity.AppendFramed(text: string.Create(CultureInfo.InvariantCulture, $"{step.At}:{step.Run}"));
        }
        identity.AppendFramed(text: string.Create(CultureInfo.InvariantCulture, $"{stop.Settle}|{stop.Opens}|{stop.Route}"));

        return new JsonObject { ["name"] = stop.Name, ["identity"] = identity.Hex() };
    }

    // A chapter read to its end: every reading it set is its own.
    private static void Ended(JsonObject chapter, JsonArray chapters) {
        chapter["status"] = "ended";
        chapter["arrival"] = "arrived";
        chapters.Add(item: chapter);
    }

    // One reading of a tour chapter, under the name its metric takes.
    private static void Reading(JsonObject chapter, string name, double value) => ((JsonObject)(chapter["tour"] ??= new JsonObject()))[name] = value;

    // One GPU pass's mean time a frame over its completed timestamp window.
    private static void Pass(JsonObject chapter, string pass, double milliseconds) => ((JsonArray)(chapter["gpu"] ??= new JsonArray())).Add(item: new JsonObject { ["pass"] = pass, ["meanMs"] = milliseconds });

    // Boots one of the tour's Worlds, sized as every route's window is.
    private static SweepWorld BootTourWorld(TourRun run, string log, SuiteBudget budget) {
        _ = Directory.CreateDirectory(log);

        var shape = (run.Parse.GetValue(run.Options.Headless) ? WorldShape.Headless : WorldShape.Windowed);
        var request = new WorldLaunchRequest(Verb, run.Build.Path) {
            Shape = shape, Backend = run.Backend, Timing = true, World = run.World,
            StateDirectory = Path.Combine(log, "state"), ExitAfterSeconds = 0,
            Arguments = [.. SizeArguments(options: run.Options, parse: run.Parse, shape: shape),
                .. (run.Parse.GetValue(run.Options.Cache) is { } cache ? new[] { "--cache-dir", Path.GetFullPath(cache) } : [])],
        };

        if (!SweepWorld.TryBoot(request, log, BootTimeout, budget, out var session, out var bootError)) { throw new InvalidOperationException(bootError); }

        return session!;
    }

    // Asks a tour's World one line, keeping its answer in the transcript, and refuses one the World refused.
    private static string AskOf(TourRun run, SweepWorld world, string label, string line, bool authored) {
        var answer = (authored ? SweepRun.RunTourLine(world, line) : world.Run(line, 300));

        run.Rows.Add(new($"{label}: {line}", answer.Output));
        if (!answer.Ok) { throw new InvalidOperationException(string.Join("; ", answer.Refusals)); }

        return answer.Output;
    }

    // A settled tour: one World plays every chapter, each pinned and settled before its frame window.
    private static void PlaySettled(TourRun run, JsonArray chapters) {
        var parse = run.Parse;
        var options = run.Options;
        var tour = run.Tour.Plan;
        var boot = (run.Tour.Name == BootRoute);
        var passes = (parse.GetValue(options.Passes) ?? []);
        var allPasses = parse.GetValue(options.AllPasses);
        var ticks = parse.GetValue(options.Ticks);
        var consoleSettings = ValidateConsoleSettings(parse.GetValue(options.ConsoleSettings));
        var label = BackendToken(backend: run.Backend);

        using var budget = new SuiteBudget(TimeSpan.FromSeconds(parse.GetValue(options.Timeout)), run.Token);
        using var world = BootTourWorld(run: run, log: run.Directory, budget: budget);

        string Ask(string line, bool authored = false) => AskOf(run: run, world: world, label: label, line: line, authored: authored);

        if (!boot) {
            Ask("world.lockstep off\nworld.rate resume");
            // A frozen artifact can boot against an empty mesh store. Settle its cold bake before applying a stop's own
            // edits and bounded residency wait.
            Ask("world.wait ready 60\nworld.wait bakes 180");
            foreach (var line in tour.Prelude ?? []) {
                if (!line.TrimStart().StartsWith("world.lockstep ", StringComparison.Ordinal)) { Ask(line, true); }
            }
        } else {
            Ask("world.wait ready 60");
        }
        if (consoleSettings.Length > 0) {
            foreach (var line in consoleSettings) { Ask(line); }
            Ask("world.wait ready 60");
        }
        foreach (var stop in run.Tour.Stops) {
            var chapter = Chapter(tour: tour, stop: stop);

            if (!boot) {
                Ask("world.rate pause");
                foreach (var line in (tour.Reset ?? []).Concat(stop.Lines)) { Ask(line, true); }
                // Share the sweep's pinning and verdict, while leaving ordinary presentation running at the end.
                var reasons = new List<string>();
                if (!SweepRun.PinStop(world, stop, tour, "world.rate pause", reasons, out var settledTick, out var expected)) {
                    throw new InvalidOperationException(string.Join("; ", reasons));
                }
                Ask($"world.wait until {settledTick}");
                // Each ask is answered on the World's pump, after the drain that runs and settles the pinned lines.
                var ran = Ask("world.at --json");
                for (var attempt = 0; (attempt < 64) && !SweepEvidence.Settled(ran, expected); attempt++) { ran = Ask("world.at --json"); }
                var scheduled = SweepEvidence.Scheduled(new SweepAnswer(true, ran, []), expected);
                if (!scheduled.Ok) { throw new InvalidOperationException(string.Join("; ", scheduled.Refusals)); }
                // Framing and the stop's warmup must produce the view's actual program before asking whether its geometry
                // is resident. Then hold authority while its uploads finish.
                Ask("world.wait bakes 60\nworld.wait ready 60\nworld.wait residency 20");
                Ask("world.rate resume");
            }
            if (allPasses || (passes.Length > 0)) { Ask("world.gpu-timing off\nworld.gpu-timing on"); }
            if (!boot) { Ask("host.frames reset"); }
            Ask($"world.wait {ticks}");
            if (allPasses || (passes.Length > 0)) {
                // A pass mean must contain a full window from this stop, never timestamps from the previous view.
                Dictionary<string, double>? gpu = null;
                for (var attempt = 0; attempt < 64; attempt++) {
                    var timing = Ask("world.gpu-timing all");
                    gpu = (allPasses ? ReadAllGpu(timing, passes) : ReadGpu(timing, passes));
                    if (gpu is not null) { break; }
                    Ask("world.wait 8");
                }
                if (gpu is null) { throw new InvalidDataException($"{stop.Name}: GPU passes {(allPasses ? "(all)" : string.Join(", ", passes))} never completed their timestamp window."); }
                foreach (var (pass, value) in gpu) { Pass(chapter: chapter, pass: pass, milliseconds: value); }
            }
            var frames = SweepSignals.Read("frames", Ask("host.frames 4096 16.7 0"), null);
            foreach (var field in FrameFields) {
                if (!frames.TryGetValue(field, out var text) || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value)) {
                    throw new InvalidDataException($"{stop.Name}: missing finite host.frames {field}.");
                }
                Reading(chapter: chapter, name: $"host.frames.{field}", value: value);
            }
            Ended(chapter: chapter, chapters: chapters);
            foreach (var line in stop.After ?? []) { Ask(line, true); }
        }
    }

    // A windowed chapter: a World of its own reads the stop's timeline from its opening tick to its end, the first
    // crossing after boot.
    private static void PlayWindow(TourRun run, SweepStop stop, JsonArray chapters) {
        var parse = run.Parse;
        var options = run.Options;
        var log = Path.Combine(run.Directory, stop.Name);

        using var budget = new SuiteBudget(TimeSpan.FromSeconds(parse.GetValue(options.Timeout)), run.Token);
        using var world = BootTourWorld(run: run, log: log, budget: budget);

        var chapter = Chapter(tour: run.Tour.Plan, stop: stop);
        var window = new WindowRun(world, run.Tour.Plan, run.Root, log, parse.GetValue(options.Headless), (parse.GetValue(options.Passes) ?? []), parse.GetValue(options.AllPasses),
            ValidateConsoleSettings(parse.GetValue(options.ConsoleSettings)), (line, authored) => AskOf(run: run, world: world, label: $"{BackendToken(backend: run.Backend)}: {stop.Name}", line: line, authored: authored), chapter, run.Rows, run.Print);

        BeginWindow(window);
        RunWindowStop(window, stop);
        Ended(chapter: chapter, chapters: chapters);
    }

    /// <summary>Reads the named passes' mean time a presented frame from a <c>world.gpu-timing all</c> answer, or
    /// <see langword="null"/> until every one holds a complete timestamp window.</summary>
    /// <param name="output">The answer.</param>
    /// <param name="passes">The node/pass names.</param>
    /// <returns>Each pass's milliseconds, or <see langword="null"/>.</returns>
    public static Dictionary<string, double>? ReadGpu(string output, IReadOnlyList<string> passes) {
        if (!TryParseGpuRows(output, out var window, out var rows)) { return null; }
        if (passes.Any(pass => !rows.TryGetValue(pass, out var row) || row.Frames < window || !double.IsFinite(row.Value))) { return null; }
        return passes.ToDictionary(pass => pass, pass => rows[pass].Value, StringComparer.Ordinal);
    }

    /// <summary>Reads every pass's mean time a presented frame from a <c>world.gpu-timing all</c> answer, or
    /// <see langword="null"/> until every pass (and every required one) holds a complete timestamp window.</summary>
    /// <param name="output">The answer.</param>
    /// <param name="requiredPasses">Passes that must be among them.</param>
    /// <returns>Each pass's milliseconds in ordinal name order, or <see langword="null"/>.</returns>
    public static Dictionary<string, double>? ReadAllGpu(string output, IReadOnlyList<string>? requiredPasses = null) {
        if (!TryParseGpuRows(output, out var window, out var rows) || (rows.Count == 0)) { return null; }
        if (rows.Values.Any(row => (row.Frames < window) || !double.IsFinite(row.Value))) { return null; }
        if ((requiredPasses is not null) && requiredPasses.Any(pass => !rows.ContainsKey(pass))) { return null; }
        return rows.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(pair => pair.Key, pair => pair.Value.Value, StringComparer.Ordinal);
    }

    private static bool TryParseGpuRows(string output, out int window, out Dictionary<string, (double Value, int Frames)> rows) {
        window = 0;
        rows = new Dictionary<string, (double Value, int Frames)>(StringComparer.Ordinal);
        var header = GpuWindowPattern().Match(output);
        if (!header.Success || !int.TryParse(header.Groups["window"].Value, CultureInfo.InvariantCulture, out window) || (window < 1)) { return false; }
        foreach (Match match in GpuPattern().Matches(output)) {
            rows[match.Groups["name"].Value] = (
                Value: double.Parse(match.Groups["ms"].Value, CultureInfo.InvariantCulture),
                Frames: int.Parse(match.Groups["frames"].Value, CultureInfo.InvariantCulture)
            );
        }
        return true;
    }

    [GeneratedRegex(@"^\[world\.gpu-timing: on window=(?<window>[0-9]+)", RegexOptions.CultureInvariant)]
    private static partial Regex GpuWindowPattern();

    [GeneratedRegex(@"(?m)^(?<name>[^\r\n]+): per-submission=[0-9.]+ ms (?:median-submission=[0-9.]+ ms )?per-presented-frame=(?<ms>[0-9.]+) ms samples=[0-9]+ frames=(?<frames>[0-9]+) submission=[0-9]+ lastSubmission=[0-9]+ (?:present|stale)\b", RegexOptions.CultureInvariant)]
    private static partial Regex GpuPattern();
}
