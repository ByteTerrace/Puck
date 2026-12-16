using System.Globalization;
using System.Text.Json.Nodes;
using Puck.World;
using Puck.World.Server;
using Puck.World.Transpiler;

namespace Puck.Cli.Test;

public static partial class TestCommand {
    /// <summary>One disclosure fixture made ready to run: its world compiled and staged, its fuzz window fixed, and one
    /// leg per variant, the first variant again first as the control.</summary>
    /// <param name="Name">The fixture's name, its world's stem.</param>
    /// <param name="Fixture">The fixture file.</param>
    /// <param name="Document">The fixture as read.</param>
    /// <param name="Staged">The staged world every leg boots.</param>
    /// <param name="Schedule">The staged world's schedule: its rows are the pair's authored script and its export tick
    /// ends the run.</param>
    /// <param name="Fuzz">The fuzzer's draw, after <c>--seed</c>, <c>--lines</c> and <c>--actions</c>.</param>
    /// <param name="From">The first tick the fuzzer drives.</param>
    /// <param name="Until">The last tick the fuzzer drives.</param>
    /// <param name="Variants">The variants the legs author, the control first.</param>
    /// <param name="Legs">Each variant's leg directory, in <paramref name="Variants"/>' order.</param>
    /// <param name="Directory">The fixture's directory under the run's.</param>
    private sealed record TestDisclosure(string Name, string Fixture, WorldDisclosureFixture Document, string Staged, TestSchedule Schedule, WorldDisclosureFuzz Fuzz, ulong From, ulong Until, IReadOnlyList<WorldDisclosureVariant> Variants, IReadOnlyList<string> Legs, string Directory);

    // Reads a fixture and makes its pair ready: the world beside it compiles and composes, its schedule bounds the run,
    // and the fuzz window ends before the export tick so the last inputs still answer.
    private static bool TryPrepareDisclosure(string fixturePath, string runDirectory, ulong? seed, int? lines, int? actions, out TestDisclosure? disclosure, out string why) {
        var name = FixtureName(fixture: fixturePath);
        var world = Path.Combine(path1: Path.GetDirectoryName(path: fixturePath)!, path2: (name + WorldDocumentName.SourceSuffix));
        var directory = Path.Combine(path1: runDirectory, path2: "disclosure", path3: name);

        disclosure = null;
        if (!WorldDisclosureFixture.TryRead(fixture: out var fixture, path: fixturePath, reason: out var fixtureReason)) {
            why = fixtureReason!;

            return false;
        }
        _ = WorldCompileSession.Shared.TryCompile(compiled: out var compiled, failure: out var failure, includeTests: false, path: world);
        if ((failure is not null) || (compiled?.Document is not { } bytes) || (JsonNode.Parse(utf8Json: bytes) is not JsonObject document)) {
            why = $"its world {CliPaths.ToDisplay(fullPath: world)} does not compile to a world document{((failure is null) ? "." : $":{Environment.NewLine}{failure.Diagnostics.FormatReport(File.ReadAllText(path: world))}")}";

            return false;
        }
        if (!TryStageTestWorld(foreign: [], generatedDirectory: Path.Combine(path1: directory, path2: "generated"), judged: out _, name: name, path: out var staged,
            reason: out var stageReason, siblings: [], sourceDirectory: Path.GetDirectoryName(path: world)!, world: document)) {
            why = $"its world does not compose: {stageReason}";

            return false;
        }
        if (!TryReadSchedule(reason: out var scheduleReason, schedule: out var schedule, world: staged)) {
            why = $"{scheduleReason} A disclosure fixture's world authors a schedule: its rows are the pair's authored script and its export tick ends the run.";

            return false;
        }

        var authored = (fixture!.Fuzz ?? new WorldDisclosureFuzz());
        var fuzz = (authored with { Actions = (actions ?? authored.Actions), Lines = (lines ?? authored.Lines), Seed = (seed ?? authored.Seed) });
        var from = (fuzz.From ?? (fixture.Variants.SelectMany(selector: static variant => variant.Steps).Select(selector: static step => step.At).DefaultIfEmpty(defaultValue: 0UL).Max() + 1UL));
        var until = (fuzz.Until ?? Math.Max(val1: from, val2: ((schedule!.ExportTick > 2UL) ? (schedule.ExportTick - 2UL) : 0UL)));

        if (until >= schedule!.ExportTick) {
            why = $"the fuzz window ends at tick {until}, at or after the export tick {schedule.ExportTick}, so its last inputs would never answer.";

            return false;
        }
        if (until < from) {
            why = $"the fuzz window ends at tick {until}, before it starts at {from}.";

            return false;
        }
        if (fixture.WindowRefusal(exportTick: schedule.ExportTick) is { } late) {
            why = $"{late}.";

            return false;
        }

        // The control is the first variant again: two worlds whose hidden state is equal, which must compare equal, or the
        // harness itself is reading something other than the hidden state.
        IReadOnlyList<WorldDisclosureVariant> variants = [(fixture.Variants[0] with { Name = (fixture.Variants[0].Name + "~control") }), .. fixture.Variants];

        disclosure = new TestDisclosure(
            Directory: directory,
            Document: fixture,
            Fixture: fixturePath,
            From: from,
            Fuzz: fuzz,
            Legs: [.. variants.Select(selector: static (variant, index) => string.Create(provider: CultureInfo.InvariantCulture, handler: $"{index:D2}-{variant.Name.Replace(newChar: '-', oldChar: '~')}"))
                .Select(selector: leg => Path.Combine(path1: directory, path2: "legs", path3: leg))],
            Name: name,
            Schedule: schedule,
            Staged: staged,
            Until: until,
            Variants: variants
        );
        why = string.Empty;

        return true;
    }
    // One worker process boots every variant of the fixture, one after another, identical but for the hidden state each
    // variant's operator steps author.
    private static bool RunDisclosure(TestDisclosure disclosure, string artifact, string? cacheDirectory, CancellationToken cancellationToken) {
        foreach (var leg in disclosure.Legs) {
            Puck.Confinement.ConfinedDirectory.RemoveTree(path: leg);
        }

        var sessions = (disclosure.Document.Sessions ?? []);

        return RunWorker(artifact: artifact, batch: Path.Combine(path1: disclosure.Directory, path2: "batch.json"), cancellationToken: cancellationToken, heavy: true, legs: [.. disclosure.Variants.Select(selector: (variant, index) => ((object)new {
            World = disclosure.Staged,
            Directory = disclosure.Legs[index],
            ExitAfterSeconds = ((int)Math.Ceiling(a: LegCeiling(exportTick: disclosure.Schedule.ExportTick, rateHz: disclosure.Schedule.RateHz).TotalSeconds)),
            CacheDirectory = ((cacheDirectory is null) ? null : Path.GetFullPath(path: cacheDirectory)),
            Disclosure = new WorldDisclosureLeg(Fuzz: disclosure.Fuzz, From: disclosure.From, Observer: disclosure.Document.Observer, Sessions: sessions,
                Script: (disclosure.Document.Script ?? []), Steps: variant.Steps, Until: disclosure.Until, Variant: variant.Name),
        }))]);
    }
    // Compares each principal's whole received stream across the variants: a difference from the first variant is a
    // leak, named by where the streams first part and by every door whose own answers differ. Returns 0 when no principal
    // can tell any variant from the first, 1 for a leak, and 2 for a leg that did not finish, a run that did not set up
    // what the fixture says, or a control that differs from the first variant.
    private static int JudgeDisclosure(TestDisclosure disclosure, bool ran, out int leaks) {
        var variants = disclosure.Variants;
        var sessions = (disclosure.Document.Sessions ?? []);
        var transcripts = new WorldDisclosureTranscript[variants.Count];

        leaks = 0;
        Console.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture,
            handler: $"disclosure {disclosure.Name}: {CliPaths.ToDisplay(fullPath: disclosure.Fixture)} observer={disclosure.Document.Observer} sessions=[{string.Join(separator: ", ", values: sessions)}] variants=[{string.Join(separator: ", ", values: variants.Skip(count: 1).Select(selector: static variant => variant.Name))}] fuzz seed={disclosure.Fuzz.Seed} lines={disclosure.Fuzz.Lines} actions={disclosure.Fuzz.Actions} window={disclosure.From}..{disclosure.Until} export={disclosure.Schedule.ExportTick}"));
        Console.WriteLine(value: $"  artifacts: {Puck.Abstractions.PuckPaths.Slashed(path: disclosure.Directory)}");
        for (var index = 0; (index < variants.Count); index++) {
            var directory = disclosure.Legs[index];
            var exit = Path.Combine(path1: directory, path2: "exit-code");
            var file = Path.Combine(path1: directory, path2: "out", path3: WorldDisclosureTranscript.FileName);

            if (!File.Exists(path: exit) || (File.ReadAllText(path: exit) != "0") || !File.Exists(path: file)) {
                Console.Error.WriteLine(value: $"  REFUSED: the world of variant '{variants[index].Name}' did not finish{(ran ? string.Empty : " (the worker failed)")}; transcripts under {directory}.");
                var stderr = Path.Combine(path1: directory, path2: "stderr.log");

                if (File.Exists(path: stderr)) {
                    Console.Error.WriteLine(value: Tail(text: File.ReadAllText(path: stderr)));
                }

                return CliExit.Refused;
            }
            transcripts[index] = WorldDisclosureTranscript.Parse(json: File.ReadAllBytes(path: file));
            Console.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture,
                handler: $"  {variants[index].Name}: {transcripts[index].Events.Count} event(s) to {transcripts[index].Events.Select(selector: static entry => entry.Principal).Distinct().Count()} principal(s); {LegSeconds(directory: directory):F1} s"));
        }

        var verdict = WorldDisclosureVerdict.Judge(worlds: [.. variants.Select(selector: (variant, index) => (variant.Name, transcripts[index]))]);

        switch (verdict.Outcome) {
            case WorldDisclosureOutcome.Invalid:
                Console.Error.WriteLine(value: "  INVALID: a world of the run did not set up what the fixture says, so the pair is not the one it means and nothing is judged:");
                foreach (var reason in verdict.Invalid) {
                    Console.Error.WriteLine(value: $"    {reason}");
                }

                return CliExit.Refused;
            case WorldDisclosureOutcome.Noise:
                Console.Error.WriteLine(value: $"  REFUSED: the control '{variants[0].Name}' differs from '{variants[1].Name}', whose hidden state is the same; these recipients are told something other than hidden state, so the run judges nothing:");
                foreach (var line in verdict.Noise.SelectMany(selector: static leak => leak.Describe())) {
                    Console.Error.WriteLine(value: $"    {line}");
                }

                return CliExit.Refused;
        }

        Console.WriteLine(value: $"  control: '{variants[0].Name}' agrees with '{variants[1].Name}' for every recipient");
        foreach (var pair in verdict.Pairs) {
            leaks += pair.Leaks.Count;
            if (pair.Leaks.Count == 0) {
                Console.WriteLine(value: $"  pair {variants[1].Name} / {pair.Variant}: no principal can tell them apart");

                continue;
            }

            Console.Error.WriteLine(value: $"  LEAK pair {variants[1].Name} / {pair.Variant}: {pair.Leaks.Count} principal(s) tell them apart, at {pair.Leaks.Sum(selector: static leak => leak.Doors.Count)} door(s)");
            foreach (var line in pair.Leaks.SelectMany(selector: static leak => leak.Describe())) {
                Console.Error.WriteLine(value: $"    {line}");
            }
        }

        if (verdict.Outcome == WorldDisclosureOutcome.Leak) {
            Console.Error.WriteLine(value: $"  FAIL: {leaks} principal stream(s) differ across {verdict.Pairs.Count} pair(s).");

            return CliExit.Failed;
        }

        Console.WriteLine(value: $"  pass: no observed principal can tell any variant of {disclosure.Name} from '{variants[1].Name}'.");

        return CliExit.Success;
    }
    // A leg's own boot and authored time, from the timing its worker wrote.
    private static double LegSeconds(string directory) {
        var timing = Path.Combine(path1: directory, path2: "timing.json");

        if (!File.Exists(path: timing) || (JsonNode.Parse(json: File.ReadAllText(path: timing)) is not JsonObject root)) {
            return 0d;
        }

        return ((((root["bootMilliseconds"]?.GetValue<double>() ?? 0d) + (root["armMilliseconds"]?.GetValue<double>() ?? 0d)) + (root["authoredMilliseconds"]?.GetValue<double>() ?? 0d)) / 1000d);
    }
}
