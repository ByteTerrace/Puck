using System.Text;
using System.Text.RegularExpressions;
using Puck.Confinement;

namespace Puck.Cli.Canary;

/// <summary>
/// Runs canary proofs for <c>puck test</c>: a proof's positive leg must show a behaviour, its discriminating leg must
/// not, and the positive leg's observations must turn red when judged against the discriminating leg's transcript. A leg
/// boots the real <c>Puck.World</c> (or, for a stub proof, <c>Puck.Launcher.Stub</c>) from fresh state in its own
/// directory under the run's.
/// </summary>
public static partial class CanaryRun {
    // Every leg's script ends with the runner's own two lines: wire.errors, the exact-count terminal observation, and
    // quit, which ends the session once everything queued ahead of it has run. A leg therefore lasts as long as its
    // script and no longer; its manifest's timeoutSeconds is only the ceiling a hung leg is killed at.
    private static readonly string RunnerQuit = $"quit{Environment.NewLine}";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    // The exit code and stderr prefix a World boot uses when the host cannot provide a resource the run requires: its
    // backend has no usable device or the operating system does not offer it (Program.cs runs its host through
    // LauncherHostRun with the label "world").
    private const int WorldUnsupportedExitCode = Puck.Launcher.LauncherHostRun.UnsupportedExitCode;

    private static readonly string WorldUnsupportedPrefix = Puck.Launcher.LauncherHostRun.UnsupportedLinePrefix(label: "world");

    /// <summary>What every leg of one run shares.</summary>
    /// <param name="WorldArtifact">The <c>Puck.World</c> entry assembly every leg boots.</param>
    /// <param name="StubArtifact">The <c>Puck.Launcher.Stub</c> build a stub leg installs, or <see langword="null"/> when
    /// the run selects no stub proof.</param>
    /// <param name="RunDirectory">The run's directory; each leg works in <c>canaries/&lt;id&gt;/&lt;leg&gt;</c> under
    /// it.</param>
    /// <param name="Cancellation">Ends the run: every child a leg starts is killed when it fires.</param>
    /// <param name="Tally">What the run starts, counted as it goes.</param>
    public sealed record CanaryContext(string WorldArtifact, string? StubArtifact, string RunDirectory, CancellationToken Cancellation, CanaryTally Tally);
    /// <summary>One finished leg.</summary>
    /// <param name="Assertions">The leg's own assertions, judged against its transcript.</param>
    /// <param name="ExitCode">The last boot's exit code, or -1 when the leg never ran.</param>
    /// <param name="InfrastructureError">Why the leg could not run, or <see langword="null"/>.</param>
    /// <param name="Invariants">The runner's own checks: exit, timeout, world origin, command accounting, pipeline
    /// waits.</param>
    /// <param name="Leg">The leg.</param>
    /// <param name="RunDirectory">The leg's directory.</param>
    /// <param name="TimedOut">Whether a boot was killed at the manifest's ceiling.</param>
    /// <param name="Transcript">Every boot's streams, in boot order.</param>
    public sealed record CanaryLegRun(CanaryEvaluation Assertions, int ExitCode, string? InfrastructureError, IReadOnlyList<CanaryAssertionResult> Invariants, CanaryLeg Leg, string RunDirectory, bool TimedOut, CanaryTranscript Transcript) {
        /// <summary>Gets a value indicating whether the leg ran and every invariant and assertion held.</summary>
        public bool Passed => ((InfrastructureError is null) && (Unsupported is null) && !TimedOut && (ExitCode == 0) && Invariants.All(predicate: static result => result.Passed) && Assertions.Passed);
        /// <summary>Gets the line that announced this leg's environment could not run it, or <see langword="null"/>.</summary>
        public string? Unsupported { get; init; }

        /// <summary>Returns a leg that could not run.</summary>
        /// <param name="leg">The leg.</param>
        /// <param name="runDirectory">Its directory.</param>
        /// <param name="reason">Why.</param>
        /// <returns>The leg run.</returns>
        public static CanaryLegRun InfrastructureFailure(CanaryLeg leg, string runDirectory, string reason) => new(
            Assertions: new CanaryEvaluation(Results: []),
            ExitCode: -1,
            InfrastructureError: reason,
            Invariants: [],
            Leg: leg,
            RunDirectory: runDirectory,
            TimedOut: false,
            Transcript: new CanaryTranscript(RunDirectory: runDirectory, Stderr: [], Stdout: [])
        );
    }
    /// <summary>One proof's verdict.</summary>
    /// <param name="Passed">Whether both legs held and the positive observation turned red in the discriminating leg.</param>
    /// <param name="Refused">Whether a leg could not run, so nothing was judged.</param>
    /// <param name="Unsupported">The line that announced the environment could not run a leg, or <see langword="null"/>.</param>
    public sealed record CanaryVerdict(bool Passed, bool Refused, string? Unsupported);

    /// <summary>Returns how a World of a boot shape presents: a windowed leg forces a window, and the rest boot
    /// headless.</summary>
    /// <param name="shape">The manifest's boot shape.</param>
    /// <returns>The World's shape.</returns>
    public static WorldShape ShapeOf(CanaryBootShape shape) => ((shape == CanaryBootShape.Windowed) ? WorldShape.Windowed : WorldShape.Headless);
    /// <summary>Returns the directory one leg of a proof works in under a run directory.</summary>
    /// <param name="runDirectory">The run directory.</param>
    /// <param name="manifest">The proof.</param>
    /// <param name="leg">The leg.</param>
    /// <returns>The leg's directory.</returns>
    public static string LegDirectory(string runDirectory, CanaryManifest manifest, CanaryLeg leg) => Path.Combine(path1: runDirectory, path2: "canaries", path3: manifest.Id, path4: leg.Name);
    /// <summary>Runs one leg of <paramref name="manifest"/> from fresh state, in its own directory under the run's.</summary>
    /// <param name="manifest">The proof.</param>
    /// <param name="discriminating">Whether the leg is the discriminating one.</param>
    /// <param name="context">What the run's legs share.</param>
    /// <returns>The leg's outcome. A leg the run's files, processes or host admission could not start is an
    /// infrastructure failure; only cancellation throws.</returns>
    public static CanaryLegRun RunLeg(CanaryManifest manifest, bool discriminating, CanaryContext context) {
        var leg = (discriminating ? manifest.Discriminating : manifest.Positive);
        var directory = LegDirectory(leg: leg, manifest: manifest, runDirectory: context.RunDirectory);

        try {
            // A kept run directory holds this leg's last run, which this one replaces whole.
            ConfinedDirectory.RemoveTree(path: directory);
            _ = Directory.CreateDirectory(path: directory);

            return ((manifest.BootShape == CanaryBootShape.Stub)
                ? RunInstalledLeg(broken: discriminating, context: context, manifest: manifest, run: directory)
                : RunWorldLeg(context: context, directory: directory, leg: leg, manifest: manifest));
        } catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or TimeoutException)) {
            return CanaryLegRun.InfrastructureFailure(leg: leg, reason: exception.Message.ReplaceLineEndings(replacementText: " "), runDirectory: directory);
        }
    }

    // One boot of a World leg: its streams, the runner's invariants over them, and whether its environment could run it.
    private sealed record CanaryBoot(CliProcessResult Process, CanaryTranscript Transcript, IReadOnlyList<CanaryAssertionResult> Invariants, string? Unsupported);

    // A World leg boots once, and once more when it declares a relaunch and its first boot ran to its script's end. Its
    // assertions read both boots' streams in order.
    private static CanaryLegRun RunWorldLeg(CanaryManifest manifest, CanaryLeg leg, string directory, CanaryContext context) {
        var state = Path.Combine(path1: directory, path2: "state");
        var first = Boot(commands: leg.Commands, context: context, directory: directory, entry: leg.Entry, label: string.Empty, manifest: manifest,
            schedule: (leg.RunSchedule ? "schedule" : null), script: leg.ScriptPath, state: state, world: leg.WorldPath);
        var boots = new List<CanaryBoot> { first };

        if ((leg.Relaunch is { } relaunch) && (first.Unsupported is null) && !first.Process.TimedOut) {
            var world = (relaunch.WorldSourcePath ?? ((relaunch.WorldFileName is { } saved) ? Path.Combine(path1: directory, path2: saved) : leg.WorldPath));

            boots.Add(item: Boot(commands: relaunch.Commands, context: context, directory: directory, entry: null, label: "relaunch", manifest: manifest,
                schedule: (leg.RunSchedule ? "schedule-relaunch" : null), script: relaunch.ScriptPath, state: state, world: world));
        }

        var transcript = new CanaryTranscript(
            RunDirectory: directory,
            Stderr: [.. boots.SelectMany(selector: static boot => boot.Transcript.Stderr)],
            Stdout: [.. boots.SelectMany(selector: static boot => boot.Transcript.Stdout)]
        );
        var last = boots[^1].Process;

        return new CanaryLegRun(
            Assertions: CanaryAssertions.Evaluate(leg: leg, transcript: transcript),
            ExitCode: ((first.Process.ExitCode != 0) ? first.Process.ExitCode : last.ExitCode),
            InfrastructureError: null,
            Invariants: [.. boots.SelectMany(selector: static boot => boot.Invariants)],
            Leg: leg,
            RunDirectory: directory,
            TimedOut: last.TimedOut,
            Transcript: transcript
        ) {
            Unsupported = boots.Select(selector: static boot => boot.Unsupported).LastOrDefault(predicate: static reason => (reason is not null)),
        };
    }
    // Boots the World once on `world` with `script`, closed by the runner's wire.errors and quit, writes its streams beside
    // the leg (prefixed by `label` for a relaunch), and judges the runner's invariants over them.
    private static CanaryBoot Boot(CanaryManifest manifest, string world, string script, IReadOnlyList<CanaryCommandClaim> commands, string? entry, string? schedule, string directory, string state, string label, CanaryContext context) {
        var timeout = TimeSpan.FromSeconds(value: manifest.TimeoutSeconds);
        using var launch = WorldLaunch.Admit(cancellationToken: context.Cancellation, request: new WorldLaunchRequest(Artifact: context.WorldArtifact, Step: "test") {
            Arguments = [
                .. ((entry is null) ? [] : new[] { "--entry", entry }),
                .. ((schedule is null) ? [] : new[] { "--schedule-dir", Path.Combine(path1: directory, path2: schedule) }),
            ],
            ExitAfterSeconds = manifest.TimeoutSeconds,
            Shape = ShapeOf(shape: manifest.BootShape),
            StateDirectory = state,
            World = world,
        });

        context.Tally.WorldStarted();
        var process = launch.Run(cancellationToken: context.Cancellation, input: ScriptInput(directory: directory, manifest: manifest, script: script), timeout: timeout);
        var prefix = ((label.Length == 0) ? string.Empty : (label + "-"));

        WriteStream(directory: directory, name: $"{prefix}stdout.log", text: process.Stdout);
        WriteStream(directory: directory, name: $"{prefix}stderr.log", text: process.Stderr);
        var transcript = new CanaryTranscript(RunDirectory: directory, Stderr: CliText.Lines(text: process.Stderr), Stdout: CliText.Lines(text: process.Stdout));
        var invariants = RunnerInvariants(commands: commands, manifest: manifest, process: process, transcript: transcript, world: world);

        return new CanaryBoot(
            Invariants: ((label.Length == 0) ? invariants : [.. invariants.Select(selector: result => (result with { Detail = $"{label}: {result.Detail}" }))]),
            Process: process,
            Transcript: transcript,
            Unsupported: (process.TimedOut ? null : UnsupportedReason(exitCode: process.ExitCode, transcript: transcript))
        );
    }
    // A script's text as the World reads it: {fixtures} names the manifest's own checked-in directory (a script-read
    // input path) and {run} the leg's directory (a script-written output path), since the World does not inherit the
    // repository root as its working directory; then the runner's terminal wire.errors and quit.
    private static string ScriptInput(CanaryManifest manifest, string script, string directory) {
        var input = File.ReadAllText(path: script)
            .Replace(comparisonType: StringComparison.Ordinal, newValue: Puck.Abstractions.PuckPaths.Slashed(path: manifest.DirectoryPath), oldValue: "{fixtures}")
            .Replace(comparisonType: StringComparison.Ordinal, newValue: Puck.Abstractions.PuckPaths.Slashed(path: directory), oldValue: "{run}");

        return $"{(input.EndsWith(value: '\n') ? input : (input + Environment.NewLine))}wire.errors{Environment.NewLine}{RunnerQuit}";
    }
    private static void WriteStream(string directory, string name, string text) =>
        File.WriteAllText(contents: text, encoding: Utf8, path: Path.Combine(path1: directory, path2: name));
    // The runner's own checks of one boot: it exited 0 before its ceiling, named the exact world it booted, answered every
    // authored command as declared, and resolved every pipeline wait it armed.
    private static IReadOnlyList<CanaryAssertionResult> RunnerInvariants(CanaryManifest manifest, IReadOnlyList<CanaryCommandClaim> commands, CliProcessResult process, CanaryTranscript transcript, string world) {
        var origin = $"[world] definition: {world} (--world)";

        return [
            new(Detail: $"process exited 0 (actual {process.ExitCode})", Passed: (!process.TimedOut && (process.ExitCode == 0))),
            new(Detail: $"leg completed before {manifest.TimeoutSeconds}s timeout", Passed: !process.TimedOut),
            new(Detail: "stderr names the exact absolute --world origin", Passed: transcript.Stderr.Any(predicate: line => string.Equals(a: line, b: origin, comparisonType: StringComparison.Ordinal))),
            .. EvaluateCommandAccounting(commands: commands, outputLines: process.OutputLines),
            .. PipelineWaitInvariants(transcript: transcript),
        ];
    }

    /// <summary>Judges and prints one proof whole — both legs, then the discriminator — once both legs have ended. A leg
    /// whose environment could not run it makes the proof unsupported rather than judged, and a leg that could not run
    /// refuses it before the discriminator is read.</summary>
    /// <param name="manifest">The proof.</param>
    /// <param name="positive">Its positive leg.</param>
    /// <param name="discriminating">Its discriminating leg.</param>
    /// <returns>The verdict.</returns>
    public static CanaryVerdict Report(CanaryManifest manifest, CanaryLegRun positive, CanaryLegRun discriminating) {
        ReportLeg(id: manifest.Id, result: positive);
        ReportLeg(id: manifest.Id, result: discriminating);

        if ((positive.Unsupported ?? discriminating.Unsupported) is { } unsupported) {
            Console.Error.WriteLine(value: $"UNSUPPORTED: canary {manifest.Id} — {unsupported}");

            return new CanaryVerdict(Passed: false, Refused: true, Unsupported: unsupported);
        }

        // A leg that could not run observed nothing, so the discriminator has nothing to judge.
        if ((positive.InfrastructureError is not null) || (discriminating.InfrastructureError is not null)) {
            Console.Error.WriteLine(value: $"REFUSED: canary {manifest.Id} — a leg could not run, so nothing was judged.");

            return new CanaryVerdict(Passed: false, Refused: true, Unsupported: null);
        }

        var positiveOnDiscriminating = CanaryAssertions.Evaluate(leg: manifest.Positive, transcript: discriminating.Transcript);
        var turnedRed = !positiveOnDiscriminating.Passed;

        if (turnedRed) {
            Console.WriteLine(value: $"canary {manifest.Id} discriminating: FAIL (expected) — the positive observation turned red under the alternate authored world/input.");
            foreach (var result in positiveOnDiscriminating.Results.Where(predicate: static result => !result.Passed)) {
                Console.WriteLine(value: $"  expected-red: {result.Detail}");
            }
        } else {
            Console.Error.WriteLine(value: $"canary {manifest.Id} discriminating: UNEXPECTED PASS — the positive observation survived the declared discriminator, so the proof is not sensitive.");
        }

        var passed = (positive.Passed && discriminating.Passed && turnedRed);

        if (passed) {
            Console.WriteLine(value: $"PASS: canary {manifest.Id} — positive held, opposite observation held, and the positive observation failed in the discriminating leg.");
        } else {
            Console.Error.WriteLine(value: $"FAIL: canary {manifest.Id} — positive={Verdict(value: positive.Passed)}, opposite={Verdict(value: discriminating.Passed)}, discriminator-turned-red={Verdict(value: turnedRed)}.");
        }

        return new CanaryVerdict(Passed: passed, Refused: false, Unsupported: null);
    }
    /// <summary>Names how one leg ended, in the words its progress line uses.</summary>
    /// <param name="leg">The leg.</param>
    /// <returns>The outcome.</returns>
    public static string Outcome(CanaryLegRun leg) => ((leg.Unsupported is not null)
        ? "unsupported"
        : ((leg.InfrastructureError is not null)
            ? "infrastructure failure"
            : (leg.TimedOut ? "timed out" : (leg.Passed ? "held" : "did not hold"))));

    private static void ReportLeg(string id, CanaryLegRun result) {
        Console.WriteLine(value: $"canary {id} {result.Leg.Name}: transcripts {result.RunDirectory}");

        if (result.InfrastructureError is { } infrastructureError) {
            Console.Error.WriteLine(value: $"  FAIL: infrastructure: {infrastructureError}");

            return;
        }

        foreach (var check in result.Invariants.Concat(second: result.Assertions.Results)) {
            Console.WriteLine(value: $"  {Verdict(value: check.Passed)}: {check.Detail}");
        }
    }
    private static string Verdict(bool value) => (value ? "PASS" : "FAIL");

    // A pipeline.wait outcome narrated through the World's pipeline report: "[pipeline: <name> wait <phase> <outcome>".
    [GeneratedRegex(pattern: @"^\[pipeline: (?<name>\S+) wait (?<phase>compiled|installed|captured|submitted \d+|counted \d+|resized \d+ \d+) (?<outcome>reached|failed|unsupported|timed out)")]
    internal static partial Regex PipelineWaitOutcome();
    // A pipeline load the World could not compile because a shader tool is absent: "[pipeline: <name> unsupported: …".
    [GeneratedRegex(pattern: @"^\[pipeline: \S+ unsupported: ")]
    internal static partial Regex PipelineUnsupported();

    // A listener the World's own document asked for and could not bind, as ListenEndpointUnavailableException words it:
    // the World's failure, never a capability the machine lacks.
    [GeneratedRegex(pattern: @"^\S+ listener \S+ unavailable: ")]
    private static partial Regex ListenerUnavailable();

    /// <summary>Names why a finished leg could not exercise its environment, or returns <see langword="null"/> when it
    /// could: the World announced its backend unusable and exited with the unsupported code, or a pipeline could not
    /// compile because a shader tool is absent. A listener the World could not bind is neither; the leg fails.</summary>
    /// <param name="exitCode">The leg process's exit code.</param>
    /// <param name="transcript">The leg's captured streams.</param>
    /// <returns>The announcing line, or <see langword="null"/>.</returns>
    public static string? UnsupportedReason(int exitCode, CanaryTranscript transcript) {
        if (
            (exitCode == WorldUnsupportedExitCode) &&
            (transcript.Stderr.FirstOrDefault(predicate: static line => (line.StartsWith(comparisonType: StringComparison.Ordinal, value: WorldUnsupportedPrefix) &&
                !ListenerUnavailable().IsMatch(input: line[WorldUnsupportedPrefix.Length..]))) is { } host)
        ) {
            return host;
        }

        return transcript.Stderr.FirstOrDefault(predicate: static line => (PipelineUnsupported().IsMatch(input: line) ||
            ((PipelineWaitOutcome().Match(input: line) is { Success: true } match) && (match.Groups["outcome"].Value == "unsupported"))));
    }
    /// <summary>Checks a leg's pipeline waits: every armed <c>pipeline.wait</c> reports exactly one outcome, and none ran
    /// out its deadline. Each outcome is listed by instance and phase, so a failure names the phase it stopped at.
    /// Reached and failed outcomes are observations the manifest's own assertions judge.</summary>
    /// <param name="transcript">The leg's captured streams.</param>
    /// <returns>No result when the leg armed no wait; otherwise one result per outcome plus the accounting result.</returns>
    public static IReadOnlyList<CanaryAssertionResult> PipelineWaitInvariants(CanaryTranscript transcript) {
        var armed = transcript.Stdout.Count(predicate: static line => line.StartsWith(comparisonType: StringComparison.Ordinal, value: "[pipeline.wait:"));
        var outcomes = transcript.Stderr.Select(selector: static line => PipelineWaitOutcome().Match(input: line)).Where(predicate: static match => match.Success).ToArray();

        if ((armed == 0) && (outcomes.Length == 0)) {
            return [];
        }

        return [
            new(Detail: $"every pipeline.wait reported one outcome: {outcomes.Length} outcome(s) for {armed} armed wait(s)", Passed: (outcomes.Length == armed)),
            .. outcomes.Select(selector: static outcome => new CanaryAssertionResult(
                Detail: $"pipeline.wait {outcome.Groups["name"].Value} {outcome.Groups["phase"].Value}: {outcome.Groups["outcome"].Value}",
                Passed: (outcome.Groups["outcome"].Value != "timed out")
            )),
        ];
    }
}
