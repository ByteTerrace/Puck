using System.Globalization;
using System.Text.Json.Nodes;
using Puck.Abstractions.Counting;
using Puck.Abstractions.Documents;
using Puck.Abstractions.Gpu;
using Puck.World;

namespace Puck.Cli.Bench;

/// <summary>What a comparison of one chapter is.</summary>
internal enum BenchOutcome {
    /// <summary>The same program, both ended and arrived, neither disturbed: its numbers are compared.</summary>
    Comparable,
    /// <summary>The chapter's program differs between the runs: both are described and no difference is attributed to execution.</summary>
    ChangedWorkload,
    /// <summary>A chapter is off course, disturbed, unfinished or missing in either run: nothing is compared and the raw evidence stays.</summary>
    Unavailable,
}

/// <summary>A comparison the comparer will not make, by the name of what stops it.</summary>
/// <param name="Code">The refusal's name: <see cref="BenchComparison.AnotherRoute"/>, <see cref="BenchComparison.UnlikeConditions"/>,
/// <see cref="BenchComparison.BeganInLockstep"/>, <see cref="BenchComparison.DisturbedRun"/>, <see cref="BenchComparison.PartialRun"/> or <see cref="BenchComparison.MissingMetric"/>.</param>
/// <param name="Message">What differs, naming both sides.</param>
internal sealed record BenchRefusal(string Code, string Message);

/// <summary>One metric of a compared chapter.</summary>
/// <param name="Name">The metric's name.</param>
/// <param name="Baseline">The baseline's value.</param>
/// <param name="Candidate">The candidate's value.</param>
/// <param name="Unit">The unit.</param>
/// <param name="Kind">How the reading answers load and cadence.</param>
internal sealed record BenchDelta(string Name, double Baseline, double Candidate, string Unit, BenchmarkReadingKind Kind) {
    /// <summary>Gets the candidate less the baseline.</summary>
    public double Difference => (Candidate - Baseline);
    /// <summary>Gets the difference as a percentage of the baseline, or <see langword="null"/> when the baseline is zero.</summary>
    public double? Percent => ((Baseline == 0.0) ? null : ((Difference / Math.Abs(value: Baseline)) * 100.0));
}

/// <summary>One chapter's comparison.</summary>
/// <param name="Loop">The loop's kind: cold, warm or steady for a World-played route, settled or window for a tour,
/// reading for a counters run.</param>
/// <param name="Name">The chapter's name.</param>
/// <param name="Outcome">What the comparison is.</param>
/// <param name="Reason">Why the chapter is unavailable or a changed workload, or <see langword="null"/>.</param>
/// <param name="Hash">Whether the chapter's end state hash was compared and what it showed.</param>
/// <param name="Deltas">The metrics of a comparable chapter.</param>
/// <param name="Differences">Each exact count and pass state of a comparable chapter that the two runs must agree on and
/// do not.</param>
internal sealed record BenchChapterComparison(string Loop, string Name, BenchOutcome Outcome, string? Reason, string Hash, IReadOnlyList<BenchDelta> Deltas, IReadOnlyList<string> Differences);

/// <summary>One run's comparison: the refusals that stopped it, or its chapters.</summary>
/// <param name="Run">The run's name: its leg and backend.</param>
/// <param name="Refusals">What stopped the comparison; empty when it was made.</param>
/// <param name="Chapters">Each chapter's comparison.</param>
internal sealed record BenchRunComparison(string Run, IReadOnlyList<BenchRefusal> Refusals, IReadOnlyList<BenchChapterComparison> Chapters);

/// <summary>
/// The one comparison of two reports' counts: a route report's (<c>bench route</c>, <c>bench fold</c>) or a counters
/// report's (<c>bench counters</c>), run by run and chapter by chapter. A comparison is refused, by name, when it would set
/// unlike things side by side: another route, unlike conditions, a run that began in lockstep, or a metric one report lacks.
/// A chapter is comparable, a changed workload, or unavailable; the counts of a comparable chapter are set side by side
/// with the difference. An exact count (a deterministic or per-backend-deterministic class, held to its own backend), an
/// allocation reading (held to zero or not zero) and a pass state must agree, and each that does not is a difference;
/// cadence counts are set side by side and no threshold judges them; pacing counts and timings are never compared: one run
/// each is no comparison, and <c>puck measure</c> compares timings over interleaved pairs.
/// </summary>
internal sealed class BenchComparison {
    private const string Absent = "absent";

    private BenchComparison(IReadOnlyList<BenchRunComparison> runs) => Runs = runs;

    /// <summary>Gets each run's comparison.</summary>
    public IReadOnlyList<BenchRunComparison> Runs { get; }

    /// <summary>Gets every refusal of every run.</summary>
    public IEnumerable<BenchRefusal> Refusals => Runs.SelectMany(selector: static run => run.Refusals);

    /// <summary>Gets the chapters that were compared or described as a changed workload.</summary>
    public int Compared => Runs.Sum(selector: static run => run.Chapters.Count(predicate: static chapter => (chapter.Outcome != BenchOutcome.Unavailable)));

    /// <summary>Gets the chapters that could not be compared.</summary>
    public int Unavailable => Runs.Sum(selector: static run => run.Chapters.Count(predicate: static chapter => (chapter.Outcome == BenchOutcome.Unavailable)));

    /// <summary>Gets every exact count and pass state the two reports disagree on.</summary>
    public int Differences => Runs.Sum(selector: static run => run.Chapters.Sum(selector: static chapter => chapter.Differences.Count));

    /// <summary>Gets the exit status: <see cref="CliExit.Refused"/> when any comparison was refused,
    /// <see cref="CliExit.Failed"/> when no chapter could be compared or described (a run whose every chapter is
    /// unavailable is a failure, never a completed comparison) or an exact count or pass state differs, else
    /// <see cref="CliExit.Success"/>.</summary>
    public int ExitCode => (Refusals.Any() ? CliExit.Refused : (((Compared == 0) || (Differences > 0)) ? CliExit.Failed : CliExit.Success));

    /// <summary>The refusal for a baseline and a candidate that are not one route.</summary>
    public const string AnotherRoute = "another-route";
    /// <summary>The refusal for runs made under unlike conditions.</summary>
    public const string UnlikeConditions = "unlike-conditions";
    /// <summary>The refusal for a run that began with presentation locked to ticks.</summary>
    public const string BeganInLockstep = "began-in-lockstep";
    /// <summary>The refusal for a metric one report holds and the other lacks.</summary>
    public const string MissingMetric = "missing-metric";
    /// <summary>The refusal for a run whose conditions (competing load, another World, a held GPU clock) make its timings untrustworthy.</summary>
    public const string DisturbedRun = "disturbed-run";
    /// <summary>The refusal for a run the World stood unsettled in at its opening or close (owed work past its bound).</summary>
    public const string PartialRun = "partial-run";

    /// <summary>Compares two reports' runs, each candidate run with the baseline's run of the same leg, backend and sample.</summary>
    /// <param name="baseline">The baseline's runs: a route report's <c>benchmark</c> section, or a counters report as
    /// <see cref="OfCounters(WorldCountersReport)"/> reads it.</param>
    /// <param name="candidate">The candidate's runs.</param>
    /// <returns>The comparison.</returns>
    public static BenchComparison Of(JsonObject baseline, JsonObject candidate) {
        var runs = new List<BenchRunComparison>();
        var candidates = (candidate["runs"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
        var matched = 0;

        foreach (var run in candidates) {
            var key = KeyOf(run: run);
            var other = (baseline["runs"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(predicate: row => (KeyOf(run: row) == key));

            if (other is null) {
                continue;
            }

            matched++;
            runs.Add(item: CompareRun(name: key, baseline: other, candidate: run, baseRoute: RouteOf(run: other, report: baseline), candidateRoute: RouteOf(run: run, report: candidate)));
        }
        if (matched == 0) {
            var held = string.Join(separator: ", ", values: (baseline["runs"] as JsonArray ?? []).OfType<JsonObject>().Select(selector: KeyOf));
            var named = string.Join(separator: ", ", values: candidates.Select(selector: KeyOf));

            runs.Add(item: new BenchRunComparison(Run: "-", Chapters: [], Refusals: [new(Code: UnlikeConditions, Message: $"the baseline holds runs [{held}] and the candidate [{named}]: no run of one name and backend is in both")]));
        }

        return new BenchComparison(runs: runs);
    }

    /// <summary>Reads a counters report as the runs a comparison reads: one run per backend, its one reading a chapter
    /// holding every classed count and every pass's state.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The runs, as a route report's <c>benchmark</c> section holds its own.</returns>
    public static JsonObject OfCounters(WorldCountersReport report) => new() {
        ["route"] = $"{report.Workload} | {report.Script}",
        ["runs"] = new JsonArray([.. report.Runs.Select(selector: run => (JsonNode)OfCounters(run: run, workload: report.Workload, script: report.Script))]),
    };

    /// <summary>Reads one backend's counters run as a comparison reads it.</summary>
    /// <param name="run">The run.</param>
    /// <param name="workload">The workload's world document.</param>
    /// <param name="script">The workload's console script.</param>
    /// <returns>The run.</returns>
    public static JsonObject OfCounters(WorldCountersRun run, string workload, string script) => new() {
        ["leg"] = workload,
        ["backend"] = run.Backend,
        ["route"] = $"{workload} | {script}",
        ["start"] = "counters",
        ["conditions"] = new JsonObject { ["width"] = run.Width, ["height"] = run.Height },
        ["loops"] = new JsonArray(new JsonObject {
            ["index"] = 0,
            ["kind"] = "reading",
            ["chapters"] = new JsonArray(new JsonObject {
                ["name"] = "counters",
                ["status"] = "ended",
                ["arrival"] = "arrived",
                ["counts"] = new JsonArray([.. run.Counts.Select(selector: static count => (JsonNode)new JsonObject {
                    ["kind"] = count.Kind,
                    ["class"] = EnumWireName<WorkClass>.Of(value: count.Class),
                    ["value"] = count.Value,
                    ["source"] = count.Source,
                    ["node"] = count.Node,
                    ["pass"] = count.Pass,
                    ["detail"] = count.Detail,
                })]),
                ["passes"] = new JsonArray([.. run.Passes.Select(selector: static pass => (JsonNode)new JsonObject {
                    ["node"] = pass.Node,
                    ["label"] = pass.Label,
                    ["state"] = EnumWireName<GpuPassState>.Of(value: pass.State),
                    ["details"] = new JsonArray([.. pass.Details.Select(selector: static detail => (JsonNode)detail)]),
                })]),
            }),
        }),
    };

    /// <summary>Compares two backends' runs of one reading: their deterministic counts and their passes' states must
    /// agree, while a per-backend-deterministic count, an allocation reading and a pacing count may differ.</summary>
    /// <param name="left">The first backend's run.</param>
    /// <param name="right">The second backend's run.</param>
    /// <returns>One line per difference, naming its class, kind, pass, detail, node and source; empty when the runs agree.</returns>
    public static IReadOnlyList<string> AcrossBackends(JsonObject left, JsonObject right) {
        var leftName = (left["backend"]?.GetValue<string>() ?? "left");
        var rightName = (right["backend"]?.GetValue<string>() ?? "right");
        var differences = new List<string>();
        var leftChapter = FirstChapter(run: left);
        var rightChapter = FirstChapter(run: right);

        Agree(differences: differences, left: BenchmarkMetrics.Of(chapter: leftChapter), leftName: leftName, right: BenchmarkMetrics.Of(chapter: rightChapter), rightName: rightName, judged: static kind => (kind == BenchmarkReadingKind.Deterministic), classes: false);
        Passes(differences: differences, left: leftChapter, leftName: leftName, right: rightChapter, rightName: rightName);

        return differences;
    }

    // A run's name in a comparison: the leg it was played as, its backend and, past the first, its sample.
    private static string KeyOf(JsonObject run) => $"{(run["leg"]?.GetValue<string>() ?? "route")}/{(run["backend"]?.GetValue<string>() ?? "?")}{((run["sample"]?.GetValue<int>() is { } sample and > 1) ? $"#{sample}" : string.Empty)}";

    // The route a run played: its own, or the report's for a report whose runs name none.
    private static string RouteOf(JsonObject run, JsonObject report) => (run["route"]?.GetValue<string>() ?? report["route"]?.GetValue<string>() ?? string.Empty);

    private static JsonObject FirstChapter(JsonObject run) => (((run["loops"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault()?["chapters"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault() ?? []);

    private static BenchRunComparison CompareRun(string name, JsonObject baseline, JsonObject candidate, string baseRoute, string candidateRoute) {
        var refusals = new List<BenchRefusal>();

        if (!string.Equals(a: baseRoute, b: candidateRoute, comparisonType: StringComparison.Ordinal)) {
            refusals.Add(item: new(Code: AnotherRoute, Message: $"the baseline played '{baseRoute}' and the candidate '{candidateRoute}'"));
        } else if (ChapterNames(run: baseline) is var names && !names.SequenceEqual(second: ChapterNames(run: candidate), comparer: StringComparer.Ordinal)) {
            refusals.Add(item: new(Code: AnotherRoute, Message: $"the route '{baseRoute}' has chapters [{string.Join(separator: " | ", values: names)}] in the baseline and [{string.Join(separator: " | ", values: ChapterNames(run: candidate))}] in the candidate"));
        }

        var differences = ConditionDifferences(baseline: baseline, candidate: candidate).ToArray();

        if (differences.Length > 0) {
            refusals.Add(item: new(Code: UnlikeConditions, Message: string.Join(separator: "; ", values: differences)));
        }
        // Two runs differ on purpose only in their build; another machine, device or checkout is another experiment.
        if ((ProvenanceOf(run: baseline) is { } before) && (ProvenanceOf(run: candidate) is { } after)
            && before.Differences(other: after).Where(predicate: static part => (part is not ("build" or "checkout"))).ToArray() is { Length: > 0 } unlike) {
            refusals.Add(item: new(Code: UnlikeConditions, Message: $"the runs' provenance differs in {string.Join(separator: ", ", values: unlike)}: {before} against {after}"));
        }
        foreach (var (side, run) in new[] { ("baseline", baseline), ("candidate", candidate) }) {
            if (run["lockstepAtEntry"]?.GetValue<bool>() == true) {
                refusals.Add(item: new(Code: BeganInLockstep, Message: $"the {side} run began with presentation locked to ticks, which makes every frame of it a tick-paced frame"));
            }
        }
        foreach (var (side, run) in new[] { ("baseline", baseline), ("candidate", candidate) }) {
            if (BenchmarkConditions.ReasonsOf(run: run) is { Count: > 0 } reasons) {
                refusals.Add(item: new(Code: DisturbedRun, Message: $"the {side} run's conditions make its timings untrustworthy: {string.Join(separator: "; ", values: reasons)}"));
            }
            if (BenchmarkConditions.PartialOf(run: run) is { Count: > 0 } partial) {
                refusals.Add(item: new(Code: PartialRun, Message: $"the {side} run was not settled at an end: {string.Join(separator: "; ", values: partial)}"));
            }
        }
        if (refusals.Count > 0) {
            return new BenchRunComparison(Run: name, Chapters: [], Refusals: refusals);
        }

        var chapters = new List<BenchChapterComparison>();
        var fresh = ((baseline["start"]?.GetValue<string>() == "fresh") && (candidate["start"]?.GetValue<string>() == "fresh"));
        var loops = (baseline["loops"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
        var others = (candidate["loops"] as JsonArray ?? []).OfType<JsonObject>().ToArray();

        for (var index = 0; (index < Math.Min(val1: loops.Length, val2: others.Length)); index++) {
            var kind = (loops[index]["kind"]?.GetValue<string>() ?? $"loop {index}");
            var left = (loops[index]["chapters"] as JsonArray ?? []).OfType<JsonObject>().ToArray();
            var right = (others[index]["chapters"] as JsonArray ?? []).OfType<JsonObject>().ToArray();

            for (var chapter = 0; (chapter < Math.Min(val1: left.Length, val2: right.Length)); chapter++) {
                chapters.Add(item: CompareChapter(kind: kind, baseline: left[chapter], candidate: right[chapter], fresh: fresh, refusals: refusals));
            }
        }

        return new BenchRunComparison(Run: name, Chapters: chapters, Refusals: refusals);
    }

    private static Puck.Hosting.ReadingProvenance? ProvenanceOf(JsonObject run) => Puck.Hosting.ReadingProvenance.FromJson(json: run["machine"]?["provenance"]);

    private static string[] ChapterNames(JsonObject run) => (run["loops"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault()?["chapters"] is JsonArray chapters
        ? [.. chapters.OfType<JsonObject>().Select(selector: static chapter => (chapter["name"]?.GetValue<string>() ?? string.Empty))]
        : [];

    // Every condition one run states that the other states differently or not at all, each by key with both values.
    private static IEnumerable<string> ConditionDifferences(JsonObject baseline, JsonObject candidate) {
        var left = (baseline["conditions"] as JsonObject ?? []);
        var right = (candidate["conditions"] as JsonObject ?? []);

        foreach (var key in left.Select(selector: static pair => pair.Key).Union(second: right.Select(selector: static pair => pair.Key)).Order(comparer: StringComparer.Ordinal)) {
            var a = left[key]?.ToJsonString();
            var b = right[key]?.ToJsonString();

            if (!string.Equals(a: a, b: b, comparisonType: StringComparison.Ordinal)) {
                yield return $"{key} was {(a ?? "unstated")} in the baseline and {(b ?? "unstated")} in the candidate";
            }
        }
    }

    private static BenchChapterComparison CompareChapter(string kind, JsonObject baseline, JsonObject candidate, bool fresh, List<BenchRefusal> refusals) {
        var name = (candidate["name"]?.GetValue<string>() ?? string.Empty);

        if ((WhyUnavailable(side: "baseline", chapter: baseline) ?? WhyUnavailable(side: "candidate", chapter: candidate)) is { } why) {
            return new BenchChapterComparison(Loop: kind, Name: name, Outcome: BenchOutcome.Unavailable, Reason: why, Hash: "not compared", Deltas: [], Differences: []);
        }

        var identity = baseline["identity"]?.GetValue<string>();
        var other = candidate["identity"]?.GetValue<string>();

        if (!string.Equals(a: identity, b: other, comparisonType: StringComparison.Ordinal)) {
            return new BenchChapterComparison(Loop: kind, Name: name, Outcome: BenchOutcome.ChangedWorkload, Reason: $"the chapter's program is {identity} in the baseline and {other} in the candidate, so no difference is attributed to execution", Hash: "not compared", Deltas: [], Differences: []);
        }

        var left = BenchmarkMetrics.Of(chapter: baseline);
        var right = BenchmarkMetrics.Of(chapter: candidate);
        var missing = new List<string>();

        foreach (var metric in left.Keys.Union(second: right.Keys).Where(predicate: BenchmarkMetrics.IsRequired)) {
            if (!left.ContainsKey(key: metric)) {
                missing.Add(item: $"{metric} (absent from the baseline)");
            } else if (!right.ContainsKey(key: metric)) {
                missing.Add(item: $"{metric} (absent from the candidate)");
            }
        }
        if (missing.Count > 0) {
            refusals.Add(item: new(Code: BenchComparison.MissingMetric, Message: $"{kind} chapter \"{name}\": {string.Join(separator: ", ", values: missing)}"));

            return new BenchChapterComparison(Loop: kind, Name: name, Outcome: BenchOutcome.Unavailable, Reason: "a metric is missing", Hash: "not compared", Deltas: [], Differences: []);
        }

        // A timing read on one run each is never set beside another: puck measure compares timings, over pairs, alone.
        var deltas = left.Where(predicate: pair => (pair.Value.Kind != BenchmarkReadingKind.Load) && right.ContainsKey(key: pair.Key)).Select(selector: pair => new BenchDelta(Name: pair.Key, Baseline: pair.Value.Value, Candidate: right[pair.Key].Value, Unit: pair.Value.Unit, Kind: pair.Value.Kind)).ToArray();
        var hash = (!fresh ? "not compared (a run that was not fresh)" : (string.Equals(a: baseline["stateHash"]?.GetValue<string>(), b: candidate["stateHash"]?.GetValue<string>(), comparisonType: StringComparison.Ordinal) ? "same" : "different"));
        var differences = new List<string>();

        Agree(differences: differences, left: left, leftName: "baseline", right: right, rightName: "candidate", judged: static reading => (reading is BenchmarkReadingKind.Deterministic or BenchmarkReadingKind.PerBackend or BenchmarkReadingKind.ZeroNonzero), classes: true);
        Passes(differences: differences, left: baseline, leftName: "baseline", right: candidate, rightName: "candidate");

        return new BenchChapterComparison(Loop: kind, Name: name, Outcome: BenchOutcome.Comparable, Reason: null, Hash: hash, Deltas: deltas, Differences: differences);
    }

    // Every exact count the two sides must agree on and do not: one a side lacks, one whose class moved (between two runs
    // of one backend), an allocation reading that is zero on one side alone, or any other that differs at all. A count is
    // judged by its class on the side that has it, the first side's when both do.
    private static void Agree(List<string> differences, SortedDictionary<string, BenchmarkMetric> left, string leftName, SortedDictionary<string, BenchmarkMetric> right, string rightName, Func<BenchmarkReadingKind, bool> judged, bool classes) {
        foreach (var name in left.Keys.Union(second: right.Keys).Order(comparer: StringComparer.Ordinal)) {
            var hasLeft = left.TryGetValue(key: name, value: out var a);
            var hasRight = right.TryGetValue(key: name, value: out var b);
            var kind = (hasLeft ? a.Kind : b.Kind);

            if (classes && hasLeft && hasRight && (a.Kind != b.Kind) && (judged(arg: a.Kind) || judged(arg: b.Kind))) {
                differences.Add(item: $"{name} class {leftName}={Class(kind: a.Kind)} {rightName}={Class(kind: b.Kind)}");

                continue;
            }
            if (!judged(arg: kind)) {
                continue;
            }

            var agrees = (hasLeft && hasRight && ((kind == BenchmarkReadingKind.ZeroNonzero) ? ((a.Value == 0.0) == (b.Value == 0.0)) : (a.Value == b.Value)));

            if (!agrees) {
                differences.Add(item: $"{Class(kind: kind)} {name} {leftName}={(hasLeft ? Value(value: a.Value) : Absent)} {rightName}={(hasRight ? Value(value: b.Value) : Absent)}");
            }
        }
    }

    // Every pass whose state the two sides disagree on, and every detail one side's pass has and the other's lacks.
    private static void Passes(List<string> differences, JsonObject left, string leftName, JsonObject right, string rightName) {
        var leftPasses = PassesOf(chapter: left);
        var rightPasses = PassesOf(chapter: right);

        foreach (var key in leftPasses.Keys.Union(second: rightPasses.Keys).OrderBy(keySelector: static pass => pass.Node, comparer: StringComparer.Ordinal).ThenBy(keySelector: static pass => pass.Label, comparer: StringComparer.Ordinal)) {
            var leftPass = leftPasses.GetValueOrDefault(key: key);
            var rightPass = rightPasses.GetValueOrDefault(key: key);

            if (!string.Equals(a: (leftPass?.State ?? Absent), b: (rightPass?.State ?? Absent), comparisonType: StringComparison.Ordinal)) {
                differences.Add(item: $"pass state node={key.Node} pass={key.Label} {leftName}={(leftPass?.State ?? Absent)} {rightName}={(rightPass?.State ?? Absent)}");
            }
            foreach (var detail in (leftPass?.Details ?? []).Union(second: (rightPass?.Details ?? [])).Order(comparer: StringComparer.Ordinal)) {
                var inLeft = (leftPass?.Details.Contains(value: detail) == true);
                var inRight = (rightPass?.Details.Contains(value: detail) == true);

                if (inLeft != inRight) {
                    differences.Add(item: $"pass detail node={key.Node} pass={key.Label} detail={detail} {leftName}={(inLeft ? "present" : Absent)} {rightName}={(inRight ? "present" : Absent)}");
                }
            }
        }
    }

    private static Dictionary<(string Node, string Label), (string State, string[] Details)?> PassesOf(JsonObject chapter) =>
        (chapter["passes"] as JsonArray ?? []).OfType<JsonObject>().ToDictionary(
            keySelector: static pass => ((pass["node"]?.GetValue<string>() ?? string.Empty), (pass["label"]?.GetValue<string>() ?? string.Empty)),
            elementSelector: static pass => ((string State, string[] Details)?)((pass["state"]?.GetValue<string>() ?? Absent), [.. (pass["details"] as JsonArray ?? []).Select(selector: static detail => (detail?.GetValue<string>() ?? string.Empty))])
        );

    /// <summary>Returns whether a chapter of one run cannot stand in a comparison: it did not end, is off course or has no
    /// arrival read, or is disturbed.</summary>
    /// <param name="chapter">The chapter's report.</param>
    /// <returns><see langword="true"/> for an unavailable chapter.</returns>
    public static bool IsUnavailable(JsonObject chapter) => (WhyUnavailable(side: "run", chapter: chapter) is not null);

    // Why a chapter of one side cannot be compared, or null when it ended, arrived and was not disturbed.
    private static string? WhyUnavailable(string side, JsonObject chapter) {
        var status = chapter["status"]?.GetValue<string>();

        if (status != "ended") {
            return $"the {side} chapter is {status ?? "missing"}";
        }

        var arrival = chapter["arrival"]?.GetValue<string>();

        if (arrival != "arrived") {
            return ((arrival == "off course") ? $"the {side} chapter is off course: {string.Join(separator: "; ", values: (chapter["arrivalFailed"] as JsonArray ?? []).Select(selector: static gate => gate?.GetValue<string>()))}" : $"the {side} chapter's arrival is unmeasured");
        }
        if (chapter["disturbed"] is JsonArray { Count: > 0 } disturbed) {
            return $"the {side} chapter is disturbed: {string.Join(separator: "; ", values: disturbed.Select(selector: static reason => reason?.GetValue<string>()))}";
        }

        return null;
    }

    /// <summary>Writes the comparison as text: the refusals by name, then each chapter's outcome, every difference, and the
    /// headline of its numbers.</summary>
    /// <param name="writer">The destination.</param>
    /// <param name="all">Whether to write every metric of a comparable chapter and not its headline.</param>
    public void Write(TextWriter writer, bool all) {
        foreach (var run in Runs) {
            writer.WriteLine(value: $"[{run.Run}]");
            foreach (var refusal in run.Refusals) {
                writer.WriteLine(value: $"  REFUSED {refusal.Code}: {refusal.Message}");
            }
            foreach (var chapter in run.Chapters) {
                writer.WriteLine(value: $"  {chapter.Loop} \"{chapter.Name}\": {Describe(outcome: chapter.Outcome)}{((chapter.Reason is null) ? string.Empty : $": {chapter.Reason}")}");
                if (chapter.Outcome != BenchOutcome.Comparable) {
                    continue;
                }

                writer.WriteLine(value: $"    end state hash: {chapter.Hash}");
                foreach (var difference in chapter.Differences) {
                    writer.WriteLine(value: $"    DIFFERS {difference}");
                }
                foreach (var delta in chapter.Deltas.Where(predicate: delta => (all || Headline(name: delta.Name)))) {
                    var percent = delta.Percent;

                    writer.WriteLine(value: string.Create(provider: CultureInfo.InvariantCulture, handler: $"    {delta.Name}: {delta.Baseline:0.###} -> {delta.Candidate:0.###} {delta.Unit} ({delta.Difference:+0.###;-0.###;0}{((percent is { } share) ? $", {share:+0.#;-0.#;0}%" : string.Empty)}) [{Reading(kind: delta.Kind)}]"));
                }
            }
        }
        writer.WriteLine(value: $"compared {Compared} chapter(s); {Differences} difference(s); {Unavailable} unavailable; {Refusals.Count()} refusal(s). Only counts are compared: a timing read on one run each is no comparison, and puck measure compares timings over interleaved pairs.");
    }

    private static string Describe(BenchOutcome outcome) => outcome switch {
        BenchOutcome.Comparable => "comparable",
        BenchOutcome.ChangedWorkload => "changed workload",
        _ => "unavailable",
    };

    private static string Reading(BenchmarkReadingKind kind) => kind switch {
        BenchmarkReadingKind.Deterministic or BenchmarkReadingKind.PerBackend => "exact",
        BenchmarkReadingKind.ZeroNonzero => "zero or not",
        BenchmarkReadingKind.Cadence => "per frame",
        _ => "load-dependent",
    };

    // A count's class as a counters report names it.
    private static string Class(BenchmarkReadingKind kind) => kind switch {
        BenchmarkReadingKind.Deterministic => "deterministic",
        BenchmarkReadingKind.PerBackend => "per-backend-deterministic",
        BenchmarkReadingKind.ZeroNonzero => "allocation-zero-nonzero",
        BenchmarkReadingKind.Cadence => "cadence",
        _ => "pacing",
    };

    private static string Value(double value) => value.ToString(format: "0.###", provider: CultureInfo.InvariantCulture);

    private static bool Headline(string name) => (name is "frames.iterations" or "frames.averageRate" or "frames.interval.mean" or "frames.interval.p50" or "frames.interval.p99" or "frames.interval.p999" or "frames.interval.max" or "frames.work.p99" or "frames.over" or "frames.overTwice" or "hitches.count" or "frames.pauseLongestMs")
        || name.StartsWith(value: "gpu.", comparisonType: StringComparison.Ordinal);

    /// <summary>Writes the comparison as JSON.</summary>
    /// <returns>The comparison.</returns>
    public JsonObject ToJson() => new() {
        ["compared"] = Compared,
        ["differences"] = Differences,
        ["unavailable"] = Unavailable,
        ["exit"] = ExitCode,
        ["runs"] = new JsonArray([.. Runs.Select(selector: static run => (JsonNode)new JsonObject {
            ["run"] = run.Run,
            ["refusals"] = new JsonArray([.. run.Refusals.Select(selector: static refusal => (JsonNode)new JsonObject { ["code"] = refusal.Code, ["message"] = refusal.Message })]),
            ["chapters"] = new JsonArray([.. run.Chapters.Select(selector: static chapter => (JsonNode)new JsonObject {
                ["loop"] = chapter.Loop,
                ["name"] = chapter.Name,
                ["outcome"] = Describe(outcome: chapter.Outcome),
                ["reason"] = chapter.Reason,
                ["hash"] = chapter.Hash,
                ["differences"] = new JsonArray([.. chapter.Differences.Select(selector: static difference => (JsonNode)difference)]),
                ["metrics"] = new JsonArray([.. chapter.Deltas.Select(selector: static delta => (JsonNode)new JsonObject {
                    ["name"] = delta.Name, ["baseline"] = delta.Baseline, ["candidate"] = delta.Candidate, ["difference"] = delta.Difference, ["percent"] = delta.Percent, ["unit"] = delta.Unit, ["kind"] = Reading(kind: delta.Kind),
                })]),
            })]),
        })]),
    };
}
