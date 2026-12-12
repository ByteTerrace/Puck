using System.CommandLine;
using System.Globalization;
using System.Text.RegularExpressions;
using Puck.Abstractions;
using Puck.Cli.Sweep;

namespace Puck.Cli.Bench;

/// <summary>Windowed host-frame distributions and completed GPU pass windows, through the sweep's World session.</summary>
public static partial class FrameBenchmarks {
    private static readonly string[] FrameFields = ["avg", "p50", "p99", "max"];

    // Filing and execution parse the same grammar and derive the same metric names from the selected stops and passes.
    private sealed class Options {
        public readonly Argument<string> World = new("world") { Arity = ArgumentArity.ZeroOrOne, DefaultValueFactory = _ => "worlds/debug", Description = "The world's asset package folder or .puck source to boot; worlds/debug when omitted." };
        public readonly Option<string?> Artifact = new("--world-artifact") { Description = "Measure this Puck.World entry assembly instead of the build of the checkout's sources." };
        public readonly Option<string?> Output = new("--output") { Description = "The directory each run's logs and report go under, in a folder of their own; artifacts/frames when omitted." };
        public readonly Option<string?> Plan = new("--plan") { Description = "Sweep plan whose tour to measure; omitted measures boot, retaining its initial frame history." };
        public readonly Option<string[]> Stops = new("--stop") { AllowMultipleArgumentsPerToken = true, Description = "Tour stop names; omitted selects every stop. Requires --plan." };
        public readonly Option<string[]> Passes = new("--gpu-pass") { AllowMultipleArgumentsPerToken = true, Description = "Exact node/pass names from world.gpu-timing to require and report, e.g. world/sdf.world$glass-shade." };
        public readonly Option<bool> AllPasses = new("--all-gpu-passes") { Description = "Require a complete timestamp window for and report every GPU pass printed by world.gpu-timing all." };
        public readonly Option<string[]> Settings = new("--setting") { Description = "Console line applied after boot readiness and prelude before measuring stops (repeatable), e.g. 'world.shadows low'." };
        public readonly Option<int> Ticks = CliOptions.Count("--ticks", "Simulation ticks in each measured frame window (1..600, default 120).", 1, 120, 600);
        public readonly Option<int> Samples = CliOptions.Count("--samples", "Fresh windowed processes (1..100, default 1).", 1, 1, 100);
        public readonly Option<int> Timeout = CliOptions.Count("--timeout-seconds", "Bound for each process, excluding lease admission (default 600).", 1, 600, 7200);
        public readonly Option<int> Width = CliOptions.Count("--width", "Window width (default 2560, the frame bar's size on the RTX 4070).", 1, 2560, 16384);
        public readonly Option<int> Height = CliOptions.Count("--height", "Window height (default 1440).", 1, 1440, 16384);
        public readonly Option<string?> Cache = new("--cache-dir") { Description = "The World's device-cache root; its per-user default when omitted." };
        public readonly Option<Puck.World.WorldBackendPreference?> Backend = WorldLaunch.BackendOption("Windowed graphics backend: auto, directx or vulkan.");
        public readonly Option<bool> Json = new("--json") { Description = "Print the report as JSON on standard output, the progress lines on standard error." };
        public readonly Option<bool> Window = new("--window") { Description = "Read each selected stop's own timeline as a player takes it: display-paced, nothing settled first, from the stop's window-opening tick to its end. Reports the slowest frame, the counters' change across the window and its presented bursts; a reading with no source today is named absent. Requires --plan; one stop per process reads the first crossing after boot." };
        public readonly Option<bool> Headless = new("--headless") { Description = "Boot without a window or renderer; readings that need one are reported absent. Requires --window." };
        public Command Command { get; }

        public Options() => Command = new Command("frames", "Measure windowed boot or sweep-tour frames and named GPU passes.") {
            World, Artifact, Output, Plan, Stops, Passes, AllPasses, Settings, Ticks, Samples, Timeout, Width, Height, Cache, Backend, Window, Headless, Json,
        };

        public (SweepTour Tour, SweepStop[] Stops, string[] Passes, bool AllPasses, string[] ConsoleSettings) Selection(ParseResult parse) {
            var plan = parse.GetValue(Plan);
            var stops = parse.GetValue(Stops) ?? [];
            var passes = parse.GetValue(Passes) ?? [];
            var allPasses = parse.GetValue(AllPasses);
            var consoleSettings = BenchmarkCommand.ValidateConsoleSettings(parse.GetValue(Settings));
            if (passes.Any(string.IsNullOrWhiteSpace) || passes.Distinct(StringComparer.Ordinal).Count() != passes.Length) {
                throw new ArgumentException("--gpu-pass names must be nonempty and distinct.");
            }
            if (parse.GetValue(Headless) && !parse.GetValue(Window)) { throw new ArgumentException("--headless requires --window."); }
            if (parse.GetValue(Headless) && (allPasses || (passes.Length > 0))) { throw new ArgumentException("GPU pass timing requires a windowed run; omit --headless."); }
            if (parse.GetValue(Window) && (plan is null)) { throw new ArgumentException("--window requires --plan."); }
            if (plan is null) {
                if (stops.Length > 0) { throw new ArgumentException("--stop requires --plan."); }
                return (SweepTour.Empty, [new SweepStop("boot", null, null, [])], passes, allPasses, consoleSettings);
            }
            if (!SweepPlan.TryParse(File.ReadAllText(plan), out var parsed, out var error)) { throw new ArgumentException(error); }
            if (stops.Any(name => !parsed.Tour.Stops.Any(stop => stop.Name == name))) { throw new ArgumentException("--stop names a stop absent from the sweep plan."); }
            var selected = parsed.Tour.Stops.Where(stop => stops.Length == 0 || stops.Contains(stop.Name, StringComparer.Ordinal)).ToArray();
            if (selected.Length == 0) { throw new ArgumentException("The plan has no selected tour stops."); }
            return (parsed.Tour, selected, passes, allPasses, consoleSettings);
        }
    }

    public static Command Create(BenchHostSample? sampleHost) {
        var options = new Options();
        options.Command.SetAction((parse, token) => Task.FromResult(Run(options, parse, sampleHost, token)));
        return options.Command;
    }

    public static IReadOnlyDictionary<string, BenchMetric> MetricSchema(string[] arguments) =>
        MetricSchema(arguments: arguments, selectedStops: out _, allGpuPasses: out _);

    public static IReadOnlyDictionary<string, BenchMetric> MetricSchema(string[] arguments, out string[] selectedStops, out bool allGpuPasses) {
        var options = new Options();
        var parse = options.Command.Parse(arguments);
        if (parse.Errors.Count > 0) { throw new ArgumentException(string.Join("; ", parse.Errors.Select(error => error.Message))); }
        var (_, stops, passes, all, _) = options.Selection(parse);
        var window = parse.GetValue(options.Window);
        selectedStops = stops.Select(stop => stop.Name).ToArray();
        allGpuPasses = all;
        return stops.SelectMany(stop => (window ? WindowMetricNames(stop.Name) : FrameFields.Select(field => $"{stop.Name}.frames.{field}"))
            .Concat(passes.Select(pass => $"{stop.Name}.gpu.{pass}")))
            .ToDictionary(name => name, name => BenchMetric.Of(WindowUnit(name), new double[parse.GetValue(options.Samples)]), StringComparer.Ordinal);
    }

    private static int Run(Options options, ParseResult parse, BenchHostSample? sampleHost, CancellationToken token) {
        var (tour, stops, passes, allPasses, consoleSettings) = options.Selection(parse);
        var root = RepositoryPaths.RequireRoot();
        var directory = Path.GetFullPath(Path.Combine(parse.GetValue(options.Output) ?? RepositoryPaths.Artifact("frames"), Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(directory);
        var backend = parse.GetValue(options.Backend);
        var window = parse.GetValue(options.Window);
        var shape = (parse.GetValue(options.Headless) ? WorldShape.Headless : WorldShape.Windowed);
        if (!WorldLaunch.TryResolve("bench frames", root, directory, parse.GetValue(options.Artifact), WorldLaunch.NeedsSpirv(shape, backend), out var build, out var error)) {
            return CliExit.Refuse("bench frames", "build", error);
        }
        using var held = build;
        using var host = new BenchHostRecorder(entryAssembly: build.Path, sample: sampleHost);
        var samples = parse.GetValue(options.Samples);
        var ticks = parse.GetValue(options.Ticks);
        var boot = parse.GetValue(options.Plan) is null;
        var readings = new Dictionary<string, List<double>>(StringComparer.Ordinal);
        var rows = new List<KeyValuePair<string, string>>();
        var reportSettings = new Dictionary<string, string> {
            ["world"] = PuckPaths.Normalize(Path.GetFullPath(parse.GetValue(options.World)!)),
            ["plan"] = parse.GetValue(options.Plan) ?? "(boot)", ["stops"] = string.Join(",", stops.Select(stop => stop.Name)),
            ["ticks"] = ticks.ToString(CultureInfo.InvariantCulture), ["gpuPasses"] = (allPasses ? "(all)" : string.Join(",", passes)),
            ["size"] = $"{parse.GetValue(options.Width)}x{parse.GetValue(options.Height)}", ["backend"] = backend?.ToString() ?? "document",
            ["window"] = (window ? (shape == WorldShape.Headless ? "headless" : "windowed") : "off"),
        };
        if (consoleSettings.Length > 0) { reportSettings["settings"] = string.Join("; ", consoleSettings); }
        var report = BenchReport.Start("bench frames", BenchBuild.Of(build.Path), samples, reportSettings);
        var complete = false;
        try {
            SweepWorld BootWorld(string log, SuiteBudget budget) {
                Directory.CreateDirectory(log);
                var request = new WorldLaunchRequest("bench frames", build.Path) {
                    Shape = shape, Backend = backend, Timing = true, World = Path.GetFullPath(parse.GetValue(options.World)!),
                    StateDirectory = Path.Combine(log, "state"), ExitAfterSeconds = 0,
                    Arguments = ["--width", parse.GetValue(options.Width).ToString(CultureInfo.InvariantCulture), "--height", parse.GetValue(options.Height).ToString(CultureInfo.InvariantCulture),
                        .. (parse.GetValue(options.Cache) is { } cache ? new[] { "--cache-dir", Path.GetFullPath(cache) } : [])],
                };
                if (!SweepWorld.TryBoot(request, log, TimeSpan.FromSeconds(120), budget, out var session, out var bootError)) { throw new InvalidOperationException(bootError); }
                return session!;
            }
            string AskOf(SweepWorld world, string label, string line, bool authored) {
                var answer = authored ? SweepRun.RunTourLine(world, line) : world.Run(line, 300);
                rows.Add(new($"{label}: {line}", answer.Output));
                if (!answer.Ok) { throw new InvalidOperationException(string.Join("; ", answer.Refusals)); }
                return answer.Output;
            }
            // A window reads the first crossing after boot, so each stop of each sample is a fresh process.
            for (var sample = 0; window && (sample < samples); sample++) {
                foreach (var stop in stops) {
                    using var budget = new SuiteBudget(TimeSpan.FromSeconds(parse.GetValue(options.Timeout)), token);
                    var log = Path.Combine(directory, $"sample-{sample:D3}-{stop.Name}");
                    using var world = BootWorld(log, budget);
                    var print = (parse.GetValue(options.Json) ? Console.Error : Console.Out);
                    var run = new WindowRun(world, tour, root, log, parse.GetValue(options.Headless), passes, allPasses, consoleSettings, (line, authored) => AskOf(world, $"{sample}: {stop.Name}", line, authored), Add, rows, print.Write);
                    BeginWindow(run);
                    RunWindowStop(run, stop);
                }
            }
            for (var sample = 0; !window && (sample < samples); sample++) {
                using var budget = new SuiteBudget(TimeSpan.FromSeconds(parse.GetValue(options.Timeout)), token);
                var log = Path.Combine(directory, $"sample-{sample:D3}");
                using var world = BootWorld(log, budget);
                string Ask(string line, bool authored = false) => AskOf(world, sample.ToString(CultureInfo.InvariantCulture), line, authored);
                if (!boot) {
                    Ask("world.lockstep off\nworld.rate resume");
                    // A frozen artifact can boot against an empty mesh store. Settle its cold bake before
                    // applying a stop's own edits and bounded residency wait.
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
                foreach (var stop in stops) {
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
                        // Framing and the stop's warmup must produce the view's actual program before asking
                        // whether its geometry is resident. Then hold authority while its uploads finish.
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
                        foreach (var (pass, value) in gpu) { Add($"{stop.Name}.gpu.{pass}", value); }
                    }
                    var frames = SweepSignals.Read("frames", Ask("host.frames 4096 16.7 0"), null);
                    foreach (var field in FrameFields) {
                        if (!frames.TryGetValue(field, out var text) || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || !double.IsFinite(value)) {
                            throw new InvalidDataException($"{stop.Name}: missing finite host.frames {field}.");
                        }
                        Add($"{stop.Name}.frames.{field}", value);
                    }
                    foreach (var line in stop.After ?? []) { Ask(line, true); }
                }
            }
            complete = true;
        } catch (Exception exception) when (exception is InvalidOperationException or InvalidDataException or TimeoutException) {
            Console.Error.WriteLine($"bench frames: {exception.Message}; evidence {PuckPaths.Normalize(directory)}");
        } finally {
            report = report with { Complete = complete, HostLoad = host.Finish(), Rows = rows,
                Metrics = readings.ToDictionary(pair => pair.Key, pair => BenchMetric.Of(WindowUnit(pair.Key), pair.Value), StringComparer.Ordinal) };
            report.Write(directory);
        }
        if (parse.GetValue(options.Json)) { Console.WriteLine(report.ToJson()); }
        else { foreach (var line in report.MetricLines()) { Console.WriteLine(line); } }
        return complete ? 0 : 1;

        void Add(string name, double value) {
            if (!readings.TryGetValue(name, out var values)) { readings.Add(name, values = []); }
            values.Add(value);
        }
    }

    public static Dictionary<string, double>? ReadGpu(string output, IReadOnlyList<string> passes) {
        if (!TryParseGpuRows(output, out var window, out var rows)) { return null; }
        if (passes.Any(pass => !rows.TryGetValue(pass, out var row) || row.Frames < window || !double.IsFinite(row.Value))) { return null; }
        return passes.ToDictionary(pass => pass, pass => rows[pass].Value, StringComparer.Ordinal);
    }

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
