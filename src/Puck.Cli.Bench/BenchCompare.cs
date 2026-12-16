using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Nodes;
using Puck.Abstractions;
using Puck.World;

namespace Puck.Cli.Bench;

/// <summary><c>puck bench compare</c>: the one comparison of two reports' counts, a route report's
/// (<c>bench route</c>, <c>bench fold</c>) or a counters report's (<c>bench counters</c>), through
/// <see cref="BenchComparison"/>.</summary>
public static class BenchCompare {
    private const string Verb = "bench compare";
    // The verbs whose puck.bench.v1 reports hold runs a comparison reads.
    private static readonly string[] RouteVerbs = ["bench route", "bench fold"];

    /// <summary>Creates the <c>compare</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() {
        var baseline = new Argument<string>("baseline") { Description = "The earlier report (report.json of bench route or bench fold, or a counters report), or the directory holding it." };
        var candidate = new Argument<string>("candidate") { Description = "The later report of the same kind, or the directory holding it." };
        var all = new Option<bool>("--all") { Description = "Write every metric of a comparable chapter and not its headline." };
        var json = new Option<bool>("--json") { Description = "Print the comparison as JSON." };
        var command = new Command("compare", "Compare two route or counters reports' counts, run by run and chapter by chapter.") { baseline, candidate, all, json };

        command.SetAction(parse => Run(baseline: parse.GetValue(baseline)!, candidate: parse.GetValue(candidate)!, all: parse.GetValue(all), json: parse.GetValue(json)));
        command.Detail($"""
            Holds each run of the candidate to the baseline's run of the same leg, backend and sample, loop by loop and chapter
            by chapter. A route report (puck.bench.v1 of bench route or bench fold) holds the runs it played; a counters report
            ({WorldCountersReport.SchemaVersion}) is read as one run per backend whose one chapter is the reading, every count
            tagged with its class. Both reports must be of one kind.
            Exact counts must agree: a deterministic or per-backend-deterministic count (held to its own backend), an
            allocation reading (held only to zero or not zero) and a pass's state and details; a count one side lacks, or
            whose class moved, is a difference too, and each is named as DIFFERS with both values. Cadence counts are set side
            by side with their difference and no threshold. Pacing counts and timings are never compared: one run each is no
            comparison, and `puck measure` compares timings over interleaved pairs. Refusals are named: another-route,
            unlike-conditions, began-in-lockstep, disturbed-run, partial-run and missing-metric; a chapter that is off course,
            disturbed, unfinished or missing is unavailable and nothing of it is compared, and a chapter whose program changed
            is described and not compared. A note on standard error says when two counters reports ran different sources.
            Exit 0: compared, and every exact count agrees. Exit 1: an exact count or pass state differs, or no chapter could
            be compared. Exit 2: refused, or a file that is not a readable report of either kind.
            """);

        return command;
    }

    private static int Run(string baseline, string candidate, bool all, bool json) {
        JsonObject left;
        JsonObject right;
        string leftKind;
        string rightKind;
        WorldCountersRevision? leftSource;
        WorldCountersRevision? rightSource;

        try {
            (left, leftKind, leftSource) = Load(path: baseline);
            (right, rightKind, rightSource) = Load(path: candidate);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException) {
            return CliExit.Refuse(Verb, "report", exception.Message);
        }
        if (leftKind != rightKind) {
            return CliExit.Refuse(Verb, "report", $"the baseline is a {leftKind} report and the candidate a {rightKind} report; a comparison holds two of one kind.");
        }
        if ((leftSource is not null) && (rightSource is not null) && (leftSource != rightSource)) {
            Console.Error.WriteLine(value: $"{Verb}: the reports ran different sources (baseline {leftSource.SourceState}, candidate {rightSource.SourceState}).");
        }

        var comparison = BenchComparison.Of(baseline: left, candidate: right);

        if (json) {
            Console.WriteLine(comparison.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        } else {
            comparison.Write(Console.Out, all);
        }

        return comparison.ExitCode;
    }

    /// <summary>Reads the runs a report holds for a comparison: a route report's <c>benchmark</c> section, or a counters
    /// report read as <see cref="BenchComparison.OfCounters(WorldCountersReport)"/> reads it.</summary>
    /// <param name="path">The report, or the directory holding it (its <c>report.json</c>, else its counters report).</param>
    /// <returns>The runs, the report's kind (<c>route</c> or <c>counters</c>), and a counters report's source.</returns>
    /// <exception cref="InvalidDataException">The file is not a report of either kind.</exception>
    internal static (JsonObject Runs, string Kind, WorldCountersRevision? Source) Load(string path) {
        var file = (Directory.Exists(path: path)
            ? new[] { "report.json", CountersBench.ReportFileName }.Select(selector: name => Path.Combine(path1: path, path2: name)).FirstOrDefault(predicate: File.Exists) ?? Path.Combine(path1: path, path2: "report.json")
            : path);

        if (!File.Exists(path: file)) {
            throw new FileNotFoundException(message: $"no report at {PuckPaths.Normalize(path: file)}");
        }

        var root = (JsonNode.Parse(json: File.ReadAllText(path: file)) as JsonObject) ?? throw new InvalidDataException(message: $"{PuckPaths.Normalize(path: file)} is not a JSON object");
        var schema = root["schema"]?.GetValue<string>();

        if (schema == WorldCountersReport.SchemaVersion) {
            if (!CountersBench.TryReadReport(path: file, reason: out var reason, report: out var counters)) {
                throw new InvalidDataException(message: $"{PuckPaths.Normalize(path: file)} is {reason}");
            }

            return (BenchComparison.OfCounters(report: counters), "counters", counters.Revision);
        }
        if ((schema == BenchReport.SchemaName) && RouteVerbs.Contains(value: root["verb"]?.GetValue<string>()) && (root["benchmark"] is JsonObject runs)) {
            return (runs, "route", null);
        }

        throw new InvalidDataException(message: $"{PuckPaths.Normalize(path: file)} is neither a {BenchReport.SchemaName} report of {string.Join(separator: " or ", values: RouteVerbs)} nor a {WorldCountersReport.SchemaVersion} report");
    }
}
