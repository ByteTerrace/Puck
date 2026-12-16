using System.Text.Json.Nodes;
using Puck.Cli.Host;
using Puck.Hosting;

namespace Puck.Cli.Bench;

/// <summary>
/// The machine's conditions a benchmark run is written with, and the verdict on them: a run is disturbed when the rest of the
/// machine used enough CPU, another World was live, or the adapter's clock was held, and a disturbed run's timings are not a
/// verdict on the build. A run the World stood unsettled in at its opening or close is partial instead: its numbers are
/// kept as the device's finding and are no verdict either. The World records the adapter (<c>adapter</c> of its run, and of each chapter); the verb records the
/// competition and joins both into a run's <c>machine</c> object, which the comparer reads.
/// </summary>
internal static class BenchmarkConditions {
    /// <summary>The verdict of a run whose conditions are quiet.</summary>
    public const string Clean = "clean";
    /// <summary>The verdict of a run whose conditions make its timings untrustworthy.</summary>
    public const string Disturbed = "disturbed";
    /// <summary>The verdict of an undisturbed run the World stood unsettled in at its opening or close: owed work past its
    /// bound, the device's own finding. Its numbers are kept and are no verdict on the build.</summary>
    public const string Partial = "partial";
    /// <summary>The verdict of a run no verb watched (one typed into a World by hand and folded): only the adapter's clock
    /// was judged, and what the rest of the machine did is unknown.</summary>
    public const string Unwatched = "unwatched";

    /// <summary>Joins the competition the verb read and the adapter the World read into one run's <c>machine</c> object.</summary>
    /// <param name="run">The World's own report of the run, whose <c>adapter</c> holds the adapter's state.</param>
    /// <param name="competition">What the rest of the machine did while the run played, or <see langword="null"/> when none was recorded.</param>
    /// <returns>The object: the verdict, the reasons for it, the competition and the thresholds both judgements used.</returns>
    public static JsonObject Machine(JsonObject run, HostCompetitionReport? competition) {
        var reasons = new JsonArray();

        foreach (var reason in (competition?.Disturbed ?? [])) {
            reasons.Add(item: reason);
        }
        if (run["adapter"]?["heldReason"]?.GetValue<string>() is { } held) {
            reasons.Add(item: held);
        }

        // The World stamped the run from inside (its build, device, whether it settled at both ends and whether a quiet
        // reservation covered its window); the verb's competition reads the load from outside the measured tree, so it
        // replaces the World's own reading of it, in the quiet stamp too.
        var provenance = ReadingProvenance.FromJson(json: run["provenance"]);

        if ((provenance is not null) && (competition is not null)) {
            provenance = (provenance with { Load = competition.Load, Quiet = (provenance.Quiet is { } window) ? (window with { Competitors = competition.Top, Load = competition.Load }) : null });
        }
        if (provenance is null) {
            reasons.Add(item: "the run carries no provenance");
        } else {
            // The competition names a load past its limit itself; what the quiet stamp adds is a window no reservation covered.
            if (provenance.Quiet is null) {
                reasons.Add(item: $"{QuietWindow.NoVerdict}: the run's provenance carries no quiet stamp");
            } else if (provenance.Quiet is { Reserved: false } unreserved) {
                reasons.Add(item: $"{QuietWindow.NoVerdict}: {unreserved.SharedReason}");
            }
        }

        // What the World stood with at the run's opening or close is not interference: owed work past its bound is the
        // device's finding, which leaves the run partial, its numbers kept and no verdict drawn from them.
        var partial = new JsonArray([.. (provenance?.UnsettledReasons ?? []).Select(selector: static reason => (JsonNode)reason)]);

        return new JsonObject {
            ["verdict"] = ((reasons.Count > 0) ? Disturbed : ((partial.Count > 0) ? Partial : ((competition is null) ? Unwatched : Clean))),
            ["disturbed"] = reasons,
            ["partial"] = partial,
            ["competition"] = ((competition is null) ? new JsonObject { ["recorded"] = false } : Competition(report: competition)),
            ["provenance"] = provenance?.ToJson(),
        };
    }

    private static JsonObject Competition(HostCompetitionReport report) => new() {
        ["recorded"] = true,
        ["wallSeconds"] = report.Load.WallSeconds,
        ["logicalProcessors"] = report.Load.Processors,
        ["othersCpuSeconds"] = report.Load.OthersCpuSeconds,
        ["othersShare"] = report.Load.OthersShare,
        ["othersCores"] = report.Load.OthersCores,
        ["ownCpuSeconds"] = report.OwnCpuSeconds,
        ["attributedSeconds"] = report.AttributedSeconds,
        ["baselineCores"] = report.Load.BaselineCores,
        ["excessCores"] = report.Load.ExcessCores,
        ["disturbedAboveCores"] = report.Load.LimitCores,
        ["top"] = new JsonArray([.. report.Top.Select(selector: static competitor => (JsonNode)new JsonObject { ["name"] = competitor.Name, ["processes"] = competitor.Processes, ["cpuSeconds"] = competitor.CpuSeconds })]),
        ["worlds"] = new JsonArray([.. report.Worlds.Select(selector: static world => (JsonNode)world)]),
        ["leaseHolders"] = new JsonArray([.. report.LeaseHolders.Select(selector: static holder => (JsonNode)holder)]),
        ["readings"] = report.Readings,
    };

    /// <summary>Returns the reasons a run is disturbed.</summary>
    /// <param name="run">One run of a report.</param>
    /// <returns>The reasons; empty for a quiet run or one that recorded no conditions.</returns>
    public static IReadOnlyList<string> ReasonsOf(JsonObject run) => Strings(node: run["machine"]?["disturbed"]);
    /// <summary>Returns the reasons a run is partial: what the World stood unsettled with at its opening or close.</summary>
    /// <param name="run">One run of a report.</param>
    /// <returns>The reasons; empty for a run settled at both ends or one that recorded no conditions.</returns>
    public static IReadOnlyList<string> PartialOf(JsonObject run) => Strings(node: run["machine"]?["partial"]);

    private static string[] Strings(JsonNode? node) => (node as JsonArray ?? []).Select(selector: static reason => (reason?.GetValue<string>() ?? string.Empty)).ToArray();

    /// <summary>Writes the verdict over every run of a report as one line, or <see langword="null"/> when they are all quiet.</summary>
    /// <param name="runs">The report's runs.</param>
    /// <returns>The line, <c>DISTURBED: &lt;backend&gt;: &lt;reasons&gt; | ...</c>, <c>PARTIAL, no verdict: ...</c> when
    /// none is disturbed and one stood unsettled at an end, <c>UNWATCHED: ...</c> when a run no verb watched is among them
    /// and none is either, or <see langword="null"/>.</returns>
    public static string? Describe(IEnumerable<JsonObject> runs) {
        var all = runs.ToArray();
        var disturbed = all.Select(selector: static run => (Backend: (run["backend"]?.GetValue<string>() ?? "?"), Reasons: ReasonsOf(run: run))).Where(predicate: static run => (run.Reasons.Count > 0)).ToArray();

        if (disturbed.Length > 0) {
            return $"DISTURBED, its timings are not a verdict: {string.Join(separator: " | ", values: disturbed.Select(selector: static run => $"{run.Backend}: {string.Join(separator: "; ", values: run.Reasons)}"))}";
        }

        var partial = all.Select(selector: static run => (Backend: (run["backend"]?.GetValue<string>() ?? "?"), Reasons: PartialOf(run: run))).Where(predicate: static run => (run.Reasons.Count > 0)).ToArray();

        if (partial.Length > 0) {
            return $"PARTIAL, no verdict: {string.Join(separator: " | ", values: partial.Select(selector: static run => $"{run.Backend}: {string.Join(separator: "; ", values: run.Reasons)}"))}";
        }

        return all.Any(predicate: static run => (run["machine"]?["verdict"]?.GetValue<string>() == Unwatched))
            ? "UNWATCHED: no verb read what the rest of the machine did while a run played; only the adapter's clock was judged"
            : null;
    }
}
