using System.CommandLine;
using System.Globalization;
using System.Text.Json;

using Puck.Abstractions;
using Puck.Confinement;

namespace Puck.Cli.Analysis;

/// <summary>Measures built suites against a deterministic sample of single source edits, each judged by the tests that
/// reach it.</summary>
public static class MutateCommand {
    public static Command Create() {
        var project = CliOptions.NameArgument(description: "Source project name, such as Puck.Cli.Agents.", name: "project");
        var suites = new Option<string[]>(name: "--suite") {
            AllowMultipleArgumentsPerToken = false,
            Description = "Built test project carrying the source assembly; repeat for several (default <project>.Tests).",
        };
        var files = new Option<string[]>(name: "--file") {
            AllowMultipleArgumentsPerToken = false,
            Description = "Limit edits to this source file or directory; repeat for several.",
        };
        var line = CliOptions.OptionalCount<int>(description: "With one --file, try only edits starting on this one-based line.", minimum: 1, name: "--line");
        var sample = CliOptions.Count(defaultValue: 40, description: "Edits to run among those some test reaches.", maximum: 100000, minimum: 1, name: "--sample");
        var seed = CliOptions.Count(defaultValue: 0, description: "Seed for the stable ordering of edits.", minimum: 0, name: "--seed");
        var repeat = CliOptions.Count(defaultValue: 1, description: "Clean control runs of each suite, the first of which records which tests reach which edit.", maximum: 20, minimum: 1, name: "--repeat");
        var timeout = CliOptions.OptionalCount<int>(description: "Deadline for each mutant's test host in seconds (default four times the slowest control plus a minute).", maximum: 7200, minimum: 1, name: "--timeout-seconds");
        var memoryLimit = CliOptions.OptionalCount<int>(description: "Memory each mutant's test host and its children may hold in MiB (default twice what the suite's largest control held, plus 256).", minimum: 64, name: "--memory-limit-mb");
        var jobs = CliOptions.Jobs(defaultValue: 1, description: "Mutant test hosts to run at once.", maximum: 16);
        var all = new Option<bool>(name: "--all-tests") { Description = "Run every test of every suite against each edit instead of only the tests that reach it." };
        var wait = HeavyLease.WaitOption();
        var json = CliOptions.Json();
        var command = new Command(description: "Run Release suites against single source edits and name each test that fails.", name: "mutate") {
            project, all, files, jobs, json, line, memoryLimit, repeat, sample, seed, suites, timeout, wait,
        };

        command.SetAction(action: (result, cancellationToken) => RunAsync(cancellationToken: cancellationToken, request: new MutateRequest(
            AllTests: result.GetValue(option: all),
            Files: (result.GetValue(option: files) ?? []),
            Jobs: result.GetValue(option: jobs),
            Json: result.GetValue(option: json),
            Line: result.GetValue(option: line),
            MemoryLimitBytes: ((result.GetValue(option: memoryLimit) is { } megabytes) ? ((megabytes * 1024L) * 1024L) : null),
            Project: result.GetValue(argument: project)!,
            Repeat: result.GetValue(option: repeat),
            Sample: result.GetValue(option: sample),
            Seed: result.GetValue(option: seed),
            Suites: (result.GetValue(option: suites) ?? []),
            Timeout: ((result.GetValue(option: timeout) is { } seconds) ? TimeSpan.FromSeconds(seconds: seconds) : null),
            Wait: result.GetValue(option: wait)
        )));

        return command;
    }
    /// <summary>The bounds of a 95% Wilson score interval for <paramref name="hits"/> of <paramref name="count"/>.</summary>
    public static (double Low, double High) Wilson(int hits, int count) {
        if (count == 0) { return (0, 1); }
        const double Z = 1.959963984540054;
        var p = (((double)hits) / count);
        var denominator = (1 + ((Z * Z) / count));
        var center = ((p + ((Z * Z) / (2 * count))) / denominator);
        var half = ((Z * Math.Sqrt(d: (((p * (1 - p)) / count) + ((Z * Z) / ((4.0 * count) * count))))) / denominator);

        return (Math.Max(val1: 0, val2: (center - half)), Math.Min(val1: 1, val2: (center + half)));
    }

    private static bool IsProject(string value) => (value.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.") &&
        value.All(predicate: static c => (char.IsAsciiLetterOrDigit(c: c) || (c is '.' or '-'))));
    private static async Task<int> RunAsync(MutateRequest request, CancellationToken cancellationToken) {
        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root)) { return CliExit.Refused; }

        if ((request.Line is not null) && (request.Files.Length != 1)) {
            return CliExit.Refuse(verb: "mutate", what: "--line", why: "select exactly one source with --file.");
        }
        var suites = request.Suites.DefaultIfEmpty(defaultValue: $"{request.Project}.Tests").ToArray();

        if (!IsProject(value: request.Project) || !suites.All(predicate: IsProject)) {
            return CliExit.Refuse(verb: "mutate", what: request.Project, why: "give the source and suite project names without paths or extensions.");
        }

        var source = Path.Combine(path1: root, path2: "src", path3: request.Project);
        var target = Path.Combine(path1: source, path2: $"{request.Project}.csproj");

        if (!File.Exists(path: target)) {
            return CliExit.Refuse(verb: "mutate", what: request.Project, why: $"no project at {CliPaths.ToDisplay(fullPath: target)}.");
        }
        foreach (var suite in suites) {
            var output = Output(root: root, suite: suite);

            if (!File.Exists(path: Path.Combine(path1: output, path2: $"{suite}.dll")) || !File.Exists(path: Path.Combine(path1: output, path2: $"{request.Project}.dll"))) {
                return CliExit.Refuse(verb: "mutate", what: suite, why: $"build {suite} in Release with a reference to {request.Project} first.");
            }
        }

        using var hold = WorldAdmission.HoldHeavy(cancellationToken: cancellationToken, verb: "mutate", waitSeconds: request.Wait);
        using var workspace = new CodeWorkspace(target: new CodeTarget(Configuration: "Release", Path: target));

        var (solution, coverage) = (await workspace.MoveAsync(cancellationToken: cancellationToken, mayBuild: true)).Confine(project: target);
        var owner = solution.Projects.Single(predicate: item => CliPaths.Same(left: item.FilePath!, right: target));

        if (!coverage.Whole || (await owner.GetCompilationAsync(cancellationToken: cancellationToken) is not { } original)) {
            return CliExit.Refuse(verb: "mutate", what: request.Project, why: $"its projects did not load whole: {string.Join(separator: "; ", values: coverage.Gaps.Take(count: 5))}");
        }

        var trees = original.SyntaxTrees.Where(predicate: tree => (PuckPaths.IsWithin(path: tree.FilePath, root: source) &&
            !PuckPaths.IsWithin(path: tree.FilePath, root: Path.Combine(path1: source, path2: "obj")) &&
            ((request.Files.Length == 0) || request.Files.Any(predicate: file => (CliPaths.Same(left: tree.FilePath, right: file) || PuckPaths.IsWithin(path: tree.FilePath, root: Path.GetFullPath(path: file)))))));
        var candidates = Mutation.Enumerate(compilation: original, root: root, trees: trees)
            .Where(predicate: mutation => ((request.Line is null) || (mutation.Line == request.Line)))
            .ToArray();

        if (candidates.Length == 0) {
            return CliExit.Empty(selection: ((request.Files.Length > 0) ? string.Join(separator: " ", value: request.Files) : request.Project), verb: "mutate", why: "no mutation sites");
        }

        var report = new MutationReport(json: request.Json);
        var started = System.Diagnostics.Stopwatch.StartNew();
        var schema = MutationSchema.Build(cancellationToken: cancellationToken, mutations: candidates, original: original);

        report.Write(record: new { kind = "schema", project = request.Project, candidates = candidates.Length, compiled = schema.Compiled.Count, invalid = schema.Invalid.Count, unrepresented = schema.Unrepresented.Count, rounds = schema.Rounds, ms = started.ElapsedMilliseconds },
            text: $"{request.Project}: {candidates.Length} edits, {schema.Compiled.Count} compiled in one schema after {schema.Rounds} rounds; {schema.Invalid.Count} do not compile alone and {schema.Unrepresented.Count} compile alone but not in the schema");

        var checkout = Directory.CreateTempSubdirectory(prefix: "pc-").FullName;

        try {
            await MutationCheckout.CreateAsync(cancellationToken: cancellationToken, root: root, scratch: checkout);
            await MutationCheckout.CopyToolsAsync(cancellationToken: cancellationToken, root: root, scratch: checkout, suites: suites);
            var scratch = Path.Combine(path1: checkout, path2: ".claude", path3: "scratch");
            var hosts = new List<MutationSuite>();

            foreach (var suite in suites) {
                var directory = Path.Combine(paths: [scratch, suite, "Release", "net11.0"]);

                await MutationCheckout.CopySuiteAsync(output: Output(root: root, suite: suite), directory: directory, suite: suite, cancellationToken: cancellationToken);
                if (schema.Emit(assembly: Path.Combine(path1: directory, path2: $"{request.Project}.dll"), cancellationToken: cancellationToken) is { } reason) {
                    return CliExit.Refuse(verb: "mutate", what: request.Project, why: reason);
                }
                hosts.Add(item: new MutationSuite(Directory: directory, Hits: Directory.CreateDirectory(path: Path.Combine(path1: scratch, path2: suite, path3: "hits")).FullName, Name: suite));
            }

            foreach (var host in hosts) {
                for (var index = 0; (index < request.Repeat); index++) {
                    var reach = (index == 0);
                    MutationRun control;

                    try {
                        control = await MutationRun.ReadAsync(
                            cancellationToken: cancellationToken,
                            control: true,
                            directory: host.Directory,
                            // What a healthy suite holds is the measure, so nothing but the machine bounds it.
                            environment: HostEnvironment(active: null, hits: (reach ? host.Hits : null)),
                            methods: null,
                            suite: host.Name,
                            timeout: (request.Timeout ?? TimeSpan.FromHours(hours: 1))
                        );
                    } catch (Exception exception) when ((exception is MutationMemoryLimitException or MutationTimeoutException or MutationCrashException)) {
                        return CliExit.Refuse(verb: "mutate", what: $"{host.Name} control failed", why: exception.Message);
                    }

                    if (host.Control is not null) { control.RequireSameTests(control: host.Control); }
                    host.Control ??= control;
                    host.Slowest = Math.Max(val1: host.Slowest, val2: control.Milliseconds);
                    host.PeakCommitMb = ((control.PeakCommitMb is { } held) ? Math.Max(val1: (host.PeakCommitMb ?? 0), val2: held) : host.PeakCommitMb);
                    var peakText = ((control.PeakCommitMb is { } peak) ? $", peak {peak:0.#} MiB" : string.Empty);

                    report.Write(record: new { kind = "control", suite = host.Name, reach, cases = control.Executed.Length, ms = control.Milliseconds, peakMemoryMb = control.PeakCommitMb, failed = control.Failed },
                        text: $"{host.Name} control{(reach ? " recording reach" : "")}: {control.Executed.Length} tests in {control.Milliseconds} ms{peakText}");
                    if (control.Failed.Length > 0) {
                        return CliExit.Refuse(verb: "mutate", what: $"{host.Name} control failed", why: string.Join(separator: ", ", value: control.Failed));
                    }
                }
                host.MemoryLimitBytes = (request.MemoryLimitBytes ?? MemoryLimitFor(peakCommitMb: host.PeakCommitMb));
                if ((host.MemoryLimitBytes is { } limit) && (host.PeakCommitMb is { } peakMb) && (limit < ((peakMb * 1024) * 1024))) {
                    return CliExit.Refuse(verb: "mutate", what: "--memory-limit-mb", why: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{host.Name} holds {peakMb:0.#} MiB when healthy, so every edit would read as out of memory. Give more, or leave the option out."));
                }
                host.Reach = MutationReach.Read(directory: host.Hits);
            }

            var reached = schema.Compiled.Where(predicate: mutation => hosts.Any(predicate: host => host.Reach!.Reaches(id: mutation.Id))).ToArray();
            var unreached = schema.Compiled.Except(second: reached).ToArray();
            var sampled = Mutation.Sample(mutations: reached, sample: request.Sample, seed: request.Seed).ToArray();

            foreach (var mutation in unreached) {
                report.Write(record: new { kind = "mutation", id = mutation.Id, site = mutation.Site, change = mutation.Change, status = "unreached" }, text: null);
            }
            foreach (var (id, status, reason) in schema.Invalid.Select(selector: static pair => (pair.Key, "invalid", pair.Value))
                .Concat(second: schema.Unrepresented.Select(selector: static pair => (pair.Key, "unrepresented", pair.Value))).OrderBy(keySelector: static item => item.Key)) {
                var mutation = candidates.Single(predicate: candidate => (candidate.Id == id));

                report.Write(record: new { kind = "mutation", id, site = mutation.Site, change = mutation.Change, status, error = reason }, text: null);
            }

            var outcomes = new MutationOutcome[sampled.Length];
            using var gate = new SemaphoreSlim(initialCount: request.Jobs);
            var done = 0;

            await Task.WhenAll(tasks: sampled.Select(selector: async (mutation, index) => {
                await gate.WaitAsync(cancellationToken: cancellationToken);
                try {
                    outcomes[index] = await JudgeAsync(allTests: request.AllTests, cancellationToken: cancellationToken, hosts: hosts, mutation: mutation, timeout: request.Timeout);
                } finally {
                    _ = gate.Release();
                }
                Console.Error.WriteLine(value: $"mutate: [{Interlocked.Increment(location: ref done)}/{sampled.Length}] {mutation.Site} {mutation.Change}: {outcomes[index].Status}");
            }));

            foreach (var outcome in outcomes) {
                report.Write(
                    record: new { kind = "mutation", id = outcome.Mutation.Id, site = outcome.Mutation.Site, change = outcome.Mutation.Change, status = outcome.Status, tests = outcome.Selected, failed = outcome.Failed, ms = outcome.Milliseconds, error = outcome.Error },
                    text: $"{outcome.Mutation.Site} {outcome.Mutation.Change}: {outcome.Status} ({outcome.Selected} tests) {outcome.Error}{string.Join(separator: ", ", values: outcome.Failed)}"
                );
            }

            WriteTests(hosts: hosts, outcomes: outcomes, report: report, schema: schema);

            var killed = outcomes.Count(predicate: static outcome => (outcome.Status == "killed"));
            var crashed = outcomes.Count(predicate: static outcome => (outcome.Status == "crashed"));
            var timedOut = outcomes.Count(predicate: static outcome => (outcome.Status == "timeout"));
            var oom = outcomes.Count(predicate: static outcome => (outcome.Status == "oom"));
            var survived = outcomes.Count(predicate: static outcome => (outcome.Status == "survived"));
            var errors = outcomes.Count(predicate: static outcome => (outcome.Status == "error"));
            var detected = (((killed + timedOut) + crashed) + oom);
            var scored = (detected + survived);

            var (low, high) = Wilson(count: scored, hits: detected);
            var reachedShare = ((schema.Compiled.Count == 0) ? 0 : (((double)reached.Length) / schema.Compiled.Count));

            report.Write(
                record: new {
                    kind = "summary",
                    candidates = candidates.Length,
                    compiled = schema.Compiled.Count,
                    invalid = schema.Invalid.Count,
                    unrepresented = schema.Unrepresented.Count,
                    reached = reached.Length,
                    unreached = unreached.Length,
                    sampled = sampled.Length,
                    killed,
                    timeout = timedOut,
                    crashed,
                    oom,
                    survived,
                    errors,
                    scored,
                    detected = new { rate = ((scored == 0) ? 0 : (((double)detected) / scored)), low, high },
                    score = new { estimate = ((scored == 0) ? 0 : ((reachedShare * detected) / scored)), low = (reachedShare * low), high = (reachedShare * high) },
                    ms = started.ElapsedMilliseconds,
                },
                text: string.Create(provider: CultureInfo.InvariantCulture, handler: $"{reached.Length}/{schema.Compiled.Count} edits reached by a test. Of {scored} sampled: {killed} killed, {timedOut} timed out, {crashed} crashed, {oom} out of memory, {survived} survived, {errors} host errors; detected {((scored == 0) ? 0 : ((100.0 * detected) / scored)):0.#}% (95% {(100 * low):0.#}-{(100 * high):0.#}%). Estimated score {((100 * reachedShare) * low):0.#}-{((100 * reachedShare) * high):0.#}%.")
            );

            return (((errors > 0) || (scored == 0)) ? CliExit.Refused : CliExit.Success);
        } finally {
            ConfinedDirectory.RemoveTree(path: checkout, removeLinks: true);
        }
    }

    /// <summary>The memory an edit's test host may hold: twice what the healthy suite held at its peak, so an edit that only
    /// makes the suite work harder still finishes, plus room a small suite's runs differ by. An edit that runs away reaches
    /// it soon, whatever the size of its suite.</summary>
    /// <param name="peakCommitMb">The most memory a control held in MiB, or <see langword="null"/> where it was not
    /// measured.</param>
    /// <returns>The limit in bytes, or <see langword="null"/> for none.</returns>
    public static long? MemoryLimitFor(double? peakCommitMb) => ((peakCommitMb is { } peak) ? (long)((((2 * peak) + 256) * 1024) * 1024) : null);
    /// <summary>Builds the isolated environment variables for one mutation test host.</summary>
    public static Dictionary<string, string?> HostEnvironment(int? active, string? hits, long? memoryLimitBytes = null) {
        var environment = new Dictionary<string, string?>(comparer: StringComparer.OrdinalIgnoreCase) {
            [MutationSchema.ActiveVariable] = active?.ToString(provider: CultureInfo.InvariantCulture),
            [MutationSchema.HitsVariable] = hits,
        };

        if (memoryLimitBytes is { } limit) {
            var heapLimit = Math.Max(val1: ((16L * 1024) * 1024), val2: ((limit * 3) / 4));

            environment["DOTNET_GCHeapHardLimit"] = heapLimit.ToString(format: "x", provider: CultureInfo.InvariantCulture);
        }
        return environment;
    }

    private static async Task<MutationOutcome> JudgeAsync(IReadOnlyList<MutationSuite> hosts, Mutation mutation, bool allTests, TimeSpan? timeout, CancellationToken cancellationToken) {
        var failed = new List<string>();
        var selected = 0;
        var milliseconds = 0L;
        string? unjudged = null;

        foreach (var host in hosts) {
            var reach = host.Reach!;

            if (!allTests && !reach.Reaches(id: mutation.Id)) { continue; }
            // A check reached outside any test, or during type initialization, can change what every later test sees. A
            // method the control never ran (a helper a test starts in a child process) can only be reached through
            // another test, so it too needs the whole suite.
            var known = host.Control!.Methods.Values.ToHashSet(comparer: StringComparer.Ordinal);
            var methods = ((allTests || mutation.Static || reach.Unattributed(id: mutation.Id) || !reach.Methods(id: mutation.Id).All(predicate: known.Contains)) ? null : reach.Methods(id: mutation.Id));

            try {
                var run = await MutationRun.ReadAsync(
                    cancellationToken: cancellationToken,
                    control: false,
                    directory: host.Directory,
                    environment: HostEnvironment(active: mutation.Id, hits: null, memoryLimitBytes: host.MemoryLimitBytes),
                    memoryLimitBytes: host.MemoryLimitBytes,
                    methods: methods,
                    suite: host.Name,
                    timeout: (timeout ?? TimeSpan.FromMilliseconds(milliseconds: ((4 * host.Slowest) + 60_000)))
                );

                selected += run.Executed.Length;
                milliseconds += run.Milliseconds;
                failed.AddRange(collection: run.Detections(control: host.Control!, methods: methods));
            } catch (MutationMemoryLimitException exception) {
                return new MutationOutcome(Error: exception.Message, Failed: [.. failed, .. exception.Failed], Milliseconds: milliseconds, Mutation: mutation, Selected: selected, Status: "oom");
            } catch (MutationTimeoutException exception) {
                return new MutationOutcome(Error: exception.Message, Failed: [.. failed, .. exception.Hung], Milliseconds: milliseconds, Mutation: mutation, Selected: selected, Status: "timeout");
            } catch (MutationCrashException exception) {
                return new MutationOutcome(Error: exception.Message, Failed: [.. failed], Milliseconds: milliseconds, Mutation: mutation, Selected: selected, Status: "crashed");
            } catch (Exception exception) when ((exception is InvalidDataException or InvalidOperationException or System.Xml.XmlException)) {
                // This suite says nothing about the edit, but another's named failure still detects it.
                unjudged ??= exception.Message;
            }
        }
        return new MutationOutcome(Error: unjudged, Failed: [.. failed], Milliseconds: milliseconds, Mutation: mutation, Selected: selected, Status: ((failed.Count > 0) ? "killed" : ((unjudged is null) ? "survived" : "error")));
    }
    private static string Output(string root, string suite) => Path.Combine(paths: [root, "tests", suite, "bin", "Release", "net11.0"]);
    // Each test method: how many compiled edits it reaches, how many sampled edits it ran against, and how many of those
    // it alone or with others failed on. A method that reaches edits and fails on none asserts nothing they change.
    private static void WriteTests(List<MutationSuite> hosts, MutationOutcome[] outcomes, MutationReport report, MutationSchema schema) {
        foreach (var host in hosts) {
            var methods = host.Control!.Methods.Values.Distinct(comparer: StringComparer.Ordinal).Order(comparer: StringComparer.Ordinal);

            foreach (var method in methods) {
                var reached = schema.Compiled.Count(predicate: mutation => host.Reach!.Covers(id: mutation.Id, method: method));
                var ran = outcomes.Count(predicate: outcome => host.Reach!.Covers(id: outcome.Mutation.Id, method: method));
                var killed = outcomes.Count(predicate: outcome => outcome.Failed.Contains(value: method));
                var sole = outcomes.Count(predicate: outcome => ((outcome.Failed is [var only]) && (only == method)));

                report.Write(record: new { kind = "test", suite = host.Name, method, reached, ran, killed, sole }, text: null);
            }
        }
    }

    private sealed record MutateRequest(string Project, string[] Suites, string[] Files, int? Line, int Sample, int Seed, int Repeat, int Jobs, bool AllTests, TimeSpan? Timeout, long? MemoryLimitBytes, bool Json, int Wait);
    private sealed record MutationOutcome(Mutation Mutation, string Status, string[] Failed, int Selected, long Milliseconds, string? Error);
    private sealed class MutationSuite(string Directory, string Hits, string Name) {
        public string Directory { get; } = Directory;
        public string Hits { get; } = Hits;
        public string Name { get; } = Name;

        public MutationRun? Control { get; set; }
        public long? MemoryLimitBytes { get; set; }
        public double? PeakCommitMb { get; set; }
        public MutationReach? Reach { get; set; }
        public long Slowest { get; set; }
    }
    private sealed class MutationReport(bool json) {
        public void Write(object record, string? text) {
            if (json) {
                Console.WriteLine(value: JsonSerializer.Serialize(value: record));
            } else if (text is not null) {
                Console.WriteLine(value: text);
            }
        }
    }
}
