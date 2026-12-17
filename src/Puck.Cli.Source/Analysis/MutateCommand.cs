using System.CommandLine;
using System.Text.Json;

using Microsoft.CodeAnalysis;
using Puck.Confinement;

namespace Puck.Cli.Analysis;

/// <summary>Measures a built suite against a deterministic sample of single source edits.</summary>
public static class MutateCommand {
    public static Command Create() {
        var project = CliOptions.NameArgument(description: "Source project name, such as Puck.Cli.Agents.", name: "project");
        var suite = CliOptions.Name(description: "Built test project name (default <project>.Tests).", name: "--suite");
        var file = CliOptions.Name(description: "Limit edits to this source file path.", name: "--file");
        var line = CliOptions.OptionalCount<int>(description: "With --file, try only edits starting on this one-based line.", minimum: 1, name: "--line");
        var sample = CliOptions.Count(defaultValue: 8, description: "Maximum edits to try, including ones that do not compile.", maximum: 1000, minimum: 1, name: "--sample");
        var seed = CliOptions.Count(defaultValue: 0, description: "Seed for the stable ordering of edits.", minimum: 0, name: "--seed");
        var repeat = CliOptions.Count(defaultValue: 1, description: "Clean control runs before injecting faults.", maximum: 20, minimum: 1, name: "--repeat");
        var timeout = CliOptions.Count(defaultValue: 120, description: "Deadline for each test host in seconds.", maximum: 3600, minimum: 1, name: "--timeout-seconds");
        var wait = HeavyLease.WaitOption();
        var json = CliOptions.Json();
        var command = new Command(description: "Run a Release suite against isolated source mutations and name each failing test.", name: "mutate") {
            project, file, json, line, repeat, sample, seed, suite, timeout, wait,
        };

        command.SetAction(action: (result, cancellationToken) => RunAsync(
            cancellationToken: cancellationToken,
            file: result.GetValue(option: file),
            json: result.GetValue(option: json),
            line: result.GetValue(option: line),
            project: result.GetValue(argument: project)!,
            repeat: result.GetValue(option: repeat),
            sample: result.GetValue(option: sample),
            seed: result.GetValue(option: seed),
            suite: result.GetValue(option: suite),
            timeout: TimeSpan.FromSeconds(seconds: result.GetValue(option: timeout)),
            wait: result.GetValue(option: wait)
        ));

        return command;
    }

    private static bool IsProject(string value) => value.StartsWith(comparisonType: StringComparison.Ordinal, value: "Puck.") &&
        value.All(predicate: static c => (char.IsAsciiLetterOrDigit(c: c) || (c is '.' or '-')));

    private static async Task<int> RunAsync(string project, string? suite, string? file, int? line, int sample, int seed, int repeat, int wait, TimeSpan timeout, bool json, CancellationToken cancellationToken) {
        if (!CliPaths.TryGetRepositoryRoot(repositoryRoot: out var root)) { return CliExit.Refused; }

        if ((line is not null) && (file is null)) {
            return CliExit.Refuse(verb: "mutate", what: "--line", why: "select a source with --file.");
        }
        suite ??= $"{project}.Tests";
        if (!IsProject(value: project) || !IsProject(value: suite)) {
            return CliExit.Refuse(verb: "mutate", what: project, why: "give the source and suite project names without paths or extensions.");
        }

        var source = Path.Combine(path1: root, path2: "src", path3: project);
        var target = Path.Combine(path1: source, path2: $"{project}.csproj");
        var output = Path.Combine(paths: [root, "tests", suite, "bin", "Release", "net11.0"]);

        if (!File.Exists(path: target) || !File.Exists(path: Path.Combine(path1: output, path2: $"{suite}.dll")) ||
            !File.Exists(path: Path.Combine(path1: output, path2: $"{project}.dll"))) {
            return CliExit.Refuse(verb: "mutate", what: project, why: $"build {suite} in Release with a reference to {project} first.");
        }

        using var hold = WorldAdmission.HoldHeavy(cancellationToken: cancellationToken, verb: "mutate", waitSeconds: wait);
        using var workspace = new AnalysisWorkspace(configuration: "Release", metadata: true, verb: "mutate");
        var solution = await workspace.OpenAsync(project: true, target: target);
        var owner = solution.Projects.Single(predicate: item => (item.FilePath == target));
        var original = await owner.GetCompilationAsync(cancellationToken: cancellationToken);

        if (workspace.Failed || (original is null)) { return CliExit.Refused; }

        var trees = original.SyntaxTrees.Where(predicate: tree => (tree.FilePath.StartsWith(value: (source + Path.DirectorySeparatorChar), comparisonType: Puck.Abstractions.PuckPaths.Comparison) &&
            !tree.FilePath.StartsWith(value: (Path.Combine(path1: source, path2: "obj") + Path.DirectorySeparatorChar), comparisonType: Puck.Abstractions.PuckPaths.Comparison) &&
            ((file is null) || CliPaths.Same(left: tree.FilePath, right: file))));
        var mutations = Mutation.Sample(line: line, root: root, sample: sample, seed: seed, trees: trees).ToArray();

        if (mutations.Length == 0) {
            return CliExit.Empty(selection: (file ?? project), verb: "mutate", why: "no mutation sites");
        }

        // Keep the tree stamp check and repository discovery intact. The configuration name is read by build laws.
        var scratch = Path.Combine(paths: [root, ".claude", "scratch", $"mutate-{Guid.NewGuid():N}"]);
        var directory = Path.Combine(path1: scratch, path2: "Release", path3: "net11.0");
        var assembly = Path.Combine(path1: directory, path2: $"{project}.dll");

        try {
            _ = CliFiles.CopyDirectory(destination: directory, intoEmpty: true, source: output);
            if (Mutation.Emit(assembly: assembly, cancellationToken: cancellationToken, compilation: original) is { } reason) {
                return CliExit.Refuse(verb: "mutate", what: project, why: reason);
            }

            MutationRun? control = null;
            async Task<MutationRun> TestAsync(bool baseline) {
                var run = await MutationRun.ReadAsync(cancellationToken: cancellationToken, control: baseline, directory: directory, suite: suite, timeout: timeout);

                if (control is not null) { run.RequireSameTests(control: control); }
                return run;
            }

            for (var index = 0; (index < repeat); index++) {
                control = await TestAsync(baseline: true);
                Console.WriteLine(value: (json
                    ? JsonSerializer.Serialize(value: new { kind = "control", suite, project, seed, cases = control.Executed.Length, ms = control.Milliseconds, failed = control.Failed })
                    : $"{suite} control: {control.Executed.Length} tests in {control.Milliseconds} ms"));
                if (control.Failed.Length > 0) {
                    return CliExit.Refuse(verb: "mutate", what: "control failed", why: string.Join(separator: ", ", value: control.Failed));
                }
            }

            var killed = 0;
            var survived = 0;
            var errors = 0;

            foreach (var mutation in mutations) {
                cancellationToken.ThrowIfCancellationRequested();
                var error = Mutation.Emit(assembly: assembly, cancellationToken: cancellationToken, compilation: mutation.Apply(original: original));
                var status = "invalid";
                MutationRun? run = null;

                if (error is null) {
                    try {
                        run = await TestAsync(baseline: false);
                        if (run.Failed.Length > 0) {
                            status = "killed";
                            killed++;
                        } else {
                            status = "survived";
                            survived++;
                        }
                    } catch (Exception ex) when (ex is InvalidDataException or InvalidOperationException or TimeoutException or System.Xml.XmlException) {
                        status = "error";
                        error = ex.Message;
                        errors++;
                    }
                }
                var failed = run?.Failed ?? [];

                Console.WriteLine(value: (json
                    ? JsonSerializer.Serialize(value: new { kind = "mutation", site = mutation.Site, change = mutation.Change, status, failed, ms = run?.Milliseconds, error })
                    : $"{mutation.Site} {mutation.Change}: {status} {error}{string.Join(separator: ", ", value: failed)}"));
            }

            var scored = (killed + survived);
            var invalid = (mutations.Length - scored - errors);

            Console.WriteLine(value: (json
                ? JsonSerializer.Serialize(value: new { kind = "summary", killed, scored, survived, invalid, errors })
                : $"{killed}/{scored} killed, {survived} survived, {invalid} invalid, {errors} host errors"));

            return (((errors > 0) || (scored == 0)) ? CliExit.Refused : CliExit.Success);
        } finally {
            ConfinedDirectory.RemoveTree(path: scratch);
        }
    }
}
