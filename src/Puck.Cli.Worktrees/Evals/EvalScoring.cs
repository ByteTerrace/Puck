using System.Globalization;
using System.Text.Json;

namespace Puck.Cli.Evals;

/// <summary>A run left out of a comparable score, and why.</summary>
/// <param name="Case">The case name.</param>
/// <param name="Arm">The arm.</param>
/// <param name="Run">The run's one-based index in its arm.</param>
/// <param name="Reason">Why it is infrastructure evidence rather than a verdict on the teaching.</param>
public sealed record EvalExclusion(string Case, string Arm, int Run, string Reason);

/// <summary>One arm's cost across a set of cases.</summary>
/// <param name="CostUsd">Total list-price cost of the arm's runs, in US dollars, judge included.</param>
/// <param name="JudgeCostUsd">Judge portion of <paramref name="CostUsd"/>, in US dollars.</param>
/// <param name="Runs">Number of runs summed, including runs left out of the score.</param>
public sealed record EvalArmCost(double CostUsd, double JudgeCostUsd, int Runs) {
    /// <summary>Gets the mean cost per run, or 0 when no run was summed.</summary>
    public double PerRun => ((Runs == 0) ? 0 : (CostUsd / Runs));
}

/// <summary>One case's comparable score in one arm.</summary>
/// <param name="Vector">Each included run's score, in run order.</param>
/// <param name="Perfect">How many included runs passed every comparable grader.</param>
/// <param name="GraderShare">The largest share of a run's score one comparable grader carries; a difference in means
/// above it takes more than one grader moving.</param>
/// <param name="Excluded">The runs left out, with their reasons.</param>
public sealed record EvalArmScore(IReadOnlyList<double> Vector, int Perfect, double GraderShare, IReadOnlyList<EvalExclusion> Excluded) {
    /// <summary>Gets the mean of <see cref="Vector"/>, or <see langword="null"/> when no run was included.</summary>
    public double? Mean => ((Vector.Count == 0) ? null : Vector.Average());
    /// <summary>Gets whether every included run was perfect (pass^k at k = the included runs), or
    /// <see langword="null"/> when no run was included.</summary>
    public bool? PassAll => ((Vector.Count == 0) ? null : (Perfect == Vector.Count));
    /// <summary>Formats the vector as <c>[1.00 0.67 1.00]</c>.</summary>
    /// <returns>The vector's text.</returns>
    public string FormatVector() => $"[{string.Join(separator: ' ', values: Vector.Select(selector: static score => score.ToString(format: "0.00", provider: CultureInfo.InvariantCulture)))}]";
}

/// <summary>The comparable recompute: one score per run that two result documents can be compared on whatever ablation
/// mode each ran in. The runner scores activation graders under <c>--ablation none</c> and excludes them under
/// <c>with-without</c>, so its own scores differ between the modes by those graders alone; this score leaves them out
/// of every run. It counts only graders that executed, and leaves out a run whose turns reached the case's cap, that
/// ended on an error, that a mock aborted, or whose judge graders the cost ceiling skipped, listing each.</summary>
public static class EvalScoring {
    /// <summary>Indicates whether a verdict counts toward the comparable score.</summary>
    /// <param name="evalCase">The case the verdict belongs to.</param>
    /// <param name="verdict">The verdict.</param>
    /// <returns><see langword="true"/> for an executed grader that is not an activation grader.</returns>
    public static bool Counts(EvalCase evalCase, EvalGraderVerdict verdict) =>
        ((verdict.Passed is not null) && !verdict.WithOnly && !(evalCase.Definition(name: verdict.Name)?.IsActivation ?? false));
    /// <summary>Returns why a run is left out of the comparable score, or <see langword="null"/> when it counts.</summary>
    /// <param name="evalCase">The case.</param>
    /// <param name="run">The run.</param>
    /// <returns>The reason, or <see langword="null"/>.</returns>
    public static string? ExclusionReason(EvalCase evalCase, EvalRun run) {
        if (run.Error is { } error) { return $"error: {error}"; }
        if (run.Turns >= evalCase.MaxTurns) { return $"reached max_turns ({run.Turns} of {evalCase.MaxTurns})"; }
        if (run.Aborted) { return "a mock aborted it"; }
        if (run.SkippedPaidGraders) { return "the cost ceiling skipped its judge graders"; }
        return (run.Graders.Any(predicate: verdict => Counts(evalCase: evalCase, verdict: verdict)) ? null : "no comparable grader executed");
    }
    /// <summary>Sums an arm's cost across <paramref name="cases"/>, including runs left out of the score.</summary>
    /// <param name="cases">The cases to sum.</param>
    /// <param name="arm">The arm, <c>with</c> or <c>without</c>.</param>
    /// <returns>The summed total cost, judge cost and run count.</returns>
    public static EvalArmCost Cost(IEnumerable<EvalCase> cases, string arm) {
        var total = 0.0;
        var judge = 0.0;
        var count = 0;

        foreach (var evalCase in cases) {
            if (!evalCase.Arms.TryGetValue(key: arm, value: out var runs)) { continue; }
            foreach (var run in runs) {
                total += run.CostUsd;
                judge += run.JudgeCostUsd;
                count++;
            }
        }
        return new EvalArmCost(CostUsd: total, JudgeCostUsd: judge, Runs: count);
    }
    /// <summary>Reports whether <paramref name="run"/> invoked the <c>Skill</c> tool: from the case's <c>tool_used</c>
    /// grader on <c>Skill</c> when one ran, else from the run's copied or recorded transcript when readable.</summary>
    /// <param name="evalCase">The case.</param>
    /// <param name="run">The run.</param>
    /// <param name="tracesDirectory">The copied <c>traces/</c> directory beside the result, or <see langword="null"/>.</param>
    /// <param name="arm">The arm name, used to locate a copied transcript.</param>
    /// <returns><see langword="true"/> when the run called <c>Skill</c>, <see langword="false"/> when it did not, or
    /// <see langword="null"/> when neither a grader verdict nor a trace is available.</returns>
    public static bool? CalledSkill(EvalCase evalCase, EvalRun run, string? tracesDirectory = null, string? arm = null) {
        foreach (var definition in evalCase.Graders) {
            if ((definition.Type != "tool_used") || (definition.Tool != "Skill")) { continue; }
            var verdict = run.Graders.FirstOrDefault(predicate: item => (item.Name == definition.Name));

            if (verdict?.Passed is { } passed) { return ((definition.Max == 0) ? !passed : passed); }
        }
        var copied = (((tracesDirectory is not null) && (arm is not null)) ? Path.Combine(path1: tracesDirectory, path2: evalCase.Name, path3: $"{arm}-{run.Index}.jsonl") : null);
        var trace = (((copied is not null) && File.Exists(path: copied)) ? copied : (((run.TracePath is not null) && File.Exists(path: run.TracePath)) ? run.TracePath : null));

        if (trace is null) { return null; }
        try {
            foreach (var line in File.ReadLines(path: trace)) {
                if (!line.Contains(value: "\"Skill\"", comparisonType: StringComparison.Ordinal)) { continue; }
                using var document = JsonDocument.Parse(json: line);
                var root = document.RootElement;

                if (!root.TryGetProperty(propertyName: "type", value: out var type) || (type.GetString() != "assistant")) { continue; }
                if (!root.TryGetProperty(propertyName: "message", value: out var message) || !message.TryGetProperty(propertyName: "content", value: out var content) || (content.ValueKind != JsonValueKind.Array)) { continue; }
                foreach (var block in content.EnumerateArray()) {
                    if ((block.ValueKind == JsonValueKind.Object)
                        && block.TryGetProperty(propertyName: "type", value: out var blockType) && (blockType.GetString() == "tool_use")
                        && block.TryGetProperty(propertyName: "name", value: out var name) && (name.GetString() == "Skill")) {
                        return true;
                    }
                }
            }
            return false;
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException) {
            return null;
        }
    }
    /// <summary>Scores one case's arm.</summary>
    /// <param name="evalCase">The case.</param>
    /// <param name="arm">The arm, <c>with</c> or <c>without</c>.</param>
    /// <param name="include">Optional run filter; runs for which it returns <see langword="false"/> are omitted rather
    /// than recorded as exclusions.</param>
    /// <returns>The score, with an empty vector when the arm has no included run or did not run.</returns>
    public static EvalArmScore Score(EvalCase evalCase, string arm, Func<EvalRun, bool>? include = null) {
        var vector = new List<double>();
        var excluded = new List<EvalExclusion>();
        var perfect = 0;
        var share = 0.0;

        foreach (var run in (evalCase.Arms.TryGetValue(key: arm, value: out var runs) ? runs : [])) {
            if ((include is not null) && !include(arg: run)) { continue; }
            if (ExclusionReason(evalCase: evalCase, run: run) is { } reason) {
                excluded.Add(item: new EvalExclusion(Arm: arm, Case: evalCase.Name, Reason: reason, Run: run.Index));
                continue;
            }
            var counted = run.Graders.Where(predicate: verdict => Counts(evalCase: evalCase, verdict: verdict)).ToList();
            var total = counted.Sum(selector: static verdict => verdict.Weight);
            var passed = counted.Where(predicate: static verdict => (verdict.Passed == true)).Sum(selector: static verdict => verdict.Weight);

            vector.Add(item: (passed / total));
            share = Math.Max(val1: share, val2: (counted.Max(selector: static verdict => verdict.Weight) / total));
            if (counted.All(predicate: static verdict => (verdict.Passed == true))) { perfect++; }
        }
        return new EvalArmScore(Excluded: excluded, GraderShare: share, Perfect: perfect, Vector: vector);
    }
    /// <summary>Judges whether the difference between two arms' scores is real: the run vectors do not overlap, and
    /// either the case carries one comparable grader (so non-overlapping vectors are 0 against 1 across every run) or
    /// the means differ by more than one grader's share of a run's score.</summary>
    /// <param name="a">The first score.</param>
    /// <param name="b">The second score.</param>
    /// <returns><see langword="true"/> for a real difference; <see langword="false"/> when either side has no included
    /// run.</returns>
    public static bool IsReal(EvalArmScore a, EvalArmScore b) {
        if ((a.Mean is not { } meanA) || (b.Mean is not { } meanB)) { return false; }
        var separated = ((a.Vector.Max() < b.Vector.Min()) || (b.Vector.Max() < a.Vector.Min()));
        var singleGrader = ((a.GraderShare >= 1.0) && (b.GraderShare >= 1.0));

        return (separated && (singleGrader || (Math.Abs(value: (meanB - meanA)) > Math.Max(val1: a.GraderShare, val2: b.GraderShare))));
    }
}
