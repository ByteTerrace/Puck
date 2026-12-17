using System.Globalization;
using System.Text;

using Puck.Abstractions.Documents;

namespace Puck.Cli.Agents;

/// <summary>How <c>puck agents</c> and the Operator's text answers describe runs, reports and states for a reader: the
/// fields a reader scans first, a line each. Every state and reason is spelled as its record writes it.</summary>
public static class AgentText {
    /// <summary>A state's name.</summary>
    public static string Name(AgentRunState state) => EnumWireName<AgentRunState>.Of(value: state);
    /// <summary>An end reason's name.</summary>
    public static string Name(AgentEndReason reason) => EnumWireName<AgentEndReason>.Of(value: reason);
    /// <summary>A hold reason's name.</summary>
    public static string Name(AgentHoldReason reason) => EnumWireName<AgentHoldReason>.Of(value: reason);

    public static string Describe(AgentRelayResult relay) =>
        $"{relay.Id}  {relay.Reason}  {string.Join(separator: " -> ", values: relay.Legs)}" +
        ((relay.State is { } state) ? $" ({Name(state: state)})" : string.Empty) +
        ((relay.Next is { } next) ? $"  requested {next}" : string.Empty) +
        ((relay.Error is { } error) ? $"  {error}" : string.Empty);

    /// <summary>Describes a status: a summary line, then the worktree, the run's tokens, the latest step, the error, the relay,
    /// the commits and the message.</summary>
    /// <param name="status">The status.</param>
    /// <returns>The text.</returns>
    public static string Describe(AgentStatus status) {
        var text = new StringBuilder();

        text.Append(handler: $"{status.Id}  {status.Cli.Name}  {Name(state: status.State)}  turn {status.Turn}  events {status.Events}{Quiet(minutes: status.QuietMinutes)}");
        if (status.Session is { } session) { text.Append(handler: $"  session {session}"); }
        if (status.Commits is { } commits) { text.Append(handler: $"  commits {commits.Count}"); }
        if (status.UncommittedFiles is { } dirty) { text.Append(handler: $"  uncommitted {dirty}"); }
        text.Append(handler: $"\n  worktree {status.Worktree}");
        if (status.Tokens != default) { text.Append(handler: $"\n  tokens: {Tokens(tokens: status.Tokens)}"); }
        if (status.Activity is { } activity) { text.Append(handler: $"\n  last step: {activity}"); }
        if (status.Error is { } error) { text.Append(handler: $"\n  error: {error}"); }
        if (status.RelayOf is { } relayOf) { text.Append(handler: $"\n  took the work over from {relayOf}"); }
        if (status.Relay is { } relay) {
            var legs = relay.Legs.Select(selector: static leg => $"{leg.Id} ({leg.Cli.Name}, {Name(state: leg.State)}, {Count(value: leg.Commits)} commits)");

            text.Append(handler: $"\n  relay: {string.Join(separator: " -> ", values: legs)}");
            if (relay.Next is { } next) { text.Append(handler: $" -> {next.Id} ({next.Cli.Name}, waiting for this turn to end)"); }
            if (relay.Converged) {
                text.Append(value: "; converged: its last leg changed nothing");
            } else if (relay.Held is { } held) {
                text.Append(handler: $"; ended: {Name(reason: held)}");
            }
        }
        foreach (var commit in status.Commits ?? []) { text.Append(handler: $"\n  commit {commit.Commit} {commit.Subject}"); }
        if (status.Message is { } message) { text.Append(handler: $"\n  message:\n{message}"); }
        return text.ToString();
    }
    /// <summary>Describes a status on one line, as a list shows it.</summary>
    /// <param name="status">The status.</param>
    /// <returns>The line.</returns>
    public static string Line(AgentStatus status) =>
        $"{status.Id}  {status.Cli.Name}  {Name(state: status.State)}  turn {status.Turn}{Quiet(minutes: status.QuietMinutes)}  {status.Worktree}" +
        ((status.Activity is { } activity) ? $"  · {activity}" : string.Empty);
    /// <summary>Describes a stats report: one line per CLI, model and effort; with <paramref name="runs"/>, one per run after
    /// them.</summary>
    /// <param name="report">The report.</param>
    /// <param name="runs">Whether to list each run too.</param>
    /// <returns>The text.</returns>
    public static string Describe(AgentStatsReport report, bool runs) {
        var text = new StringBuilder();

        foreach (var group in report.Groups) {
            if (text.Length > 0) { text.Append(value: '\n'); }
            var states = group.States.Select(selector: static state => $"{state.Value} {Name(state: state.Key)}");

            text.Append(handler: $"{group.Cli.Name} {group.Model} effort {group.Effort}: {group.Runs} runs ({string.Join(separator: ", ", values: states)})");
            text.Append(handler: $", median {Number(value: group.MedianMinutes)} min, {Tokens(tokens: group.Tokens)}");
            if ((group.UnreportedUsageRuns > 0) && (group.Tokens != default)) { text.Append(handler: $" ({group.UnreportedUsageRuns} reported no usage)"); }
            text.Append(handler: $", {group.Commits} commits, {group.LinesChanged} lines");
            if (group.SharedWorktreeRuns > 0) { text.Append(handler: $" (not counting {group.SharedWorktreeRuns} that shared a worktree)"); }
            text.Append(handler: $"; {group.FollowedRuns} taken over after, who changed {group.LinesChangedAfter} lines; {group.ConvergedLegs} converged legs");
        }
        foreach (var row in (runs ? report.Runs : [])) {
            text.Append(handler: $"\n  {row.Id}  {row.Cli.Name} {row.Model} {row.Effort}  {Name(state: row.State)}  {Number(value: row.Minutes)} min");
            text.Append(handler: $"  {Count(value: row.Commits)} commits {Count(value: row.LinesChanged)} lines  {Tokens(tokens: row.Tokens)}");
            if (row.FollowedBy is { } next) { text.Append(handler: $"  then {next.Id} ({next.Cli.Name}): {Count(value: next.Commits)} commits {Count(value: next.LinesChanged)} lines"); }
            if (row.Converged) { text.Append(value: "  converged"); }
            if (row.SharedWorktree) { text.Append(value: "  (shared its worktree: changes not its own alone)"); }
        }
        return text.ToString();
    }
    /// <summary>Describes a probe report: one line for the machine, one per CLI, then one per run (every run's when the report
    /// holds them all, else each running one's). What each run said is left to the report itself, so the text grows by a
    /// line a run however much the runs said.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The text.</returns>
    public static string Describe(AgentProbeReport report) {
        var text = new StringBuilder();
        var machine = report.Machine;

        text.Append(handler: $"machine {machine.Name}: {machine.Cores} cores, {Number(value: machine.MemoryGb)} GB memory ({Number(value: machine.FreeMemoryGb)} free)");
        text.Append(handler: $", CPU {Number(value: machine.CpuPercent)}%");
        if (machine.GpuMemoryGb is { } gpu) {
            text.Append(handler: $", GPU memory {Number(value: gpu)} GB{((machine.GpuMemoryUsedGb is { } used) ? $" ({Number(value: used)} used)" : string.Empty)}");
        }
        if (machine.GpuHolder is { } holder) { text.Append(handler: $", GPU held by {holder}"); }
        foreach (var cli in report.Clis) {
            if (!cli.Installed) {
                text.Append(handler: $"\n{cli.Name}: not installed");
                continue;
            }
            text.Append(handler: $"\n{cli.Name} ({cli.Product} {cli.Version}): {((cli.SignedIn is true) ? "signed in" : "NOT signed in")}");
            if (cli.Default is { Error: { } unreadable }) {
                text.Append(handler: $"; repository default unreadable: {unreadable}");
            } else if (cli.Default is { } chosen) {
                text.Append(handler: $"; repository default {chosen.Model ?? $"(no model of {chosen.Family})"}{((chosen.Effort is { } effort) ? $" at {effort}" : string.Empty)}");
            }
            if (cli.Models is { } models) { text.Append(handler: $"; models {string.Join(separator: ", ", values: models.Select(selector: static model => model.Slug))}"); }
        }
        if (report.Runs?.All is { } all) {
            foreach (var status in all) { text.Append(value: '\n').Append(value: Line(status: status)); }
        } else if (report.Runs is { } runs) {
            text.Append(handler: $"\nruns running: {runs.Running.Count}");
            foreach (var run in runs.Running) { text.Append(handler: $"\n  {run.Id} ({run.Cli.Name}) in {run.Worktree}"); }
        }
        return text.ToString();
    }
    /// <summary>Describes what a prune removed.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The text.</returns>
    public static string Describe(AgentPruneReport report) {
        var text = new StringBuilder();

        text.Append(handler: $"{(report.DryRun ? "would remove" : "removed")} {report.Removed.Count} runs from {report.Store}");
        foreach (var id in report.Removed) { text.Append(handler: $"\n  {id}"); }
        if (report.Running.Count > 0) { text.Append(handler: $"\nkept {report.Running.Count} running, with every leg of their relays: {string.Join(separator: ", ", values: report.Running)}"); }
        foreach (var failure in report.Failed) { text.Append(handler: $"\ncould not remove {failure}"); }
        return text.ToString();
    }
    /// <summary>A waiting caller's line of what a running turn is doing.</summary>
    internal static string Progress(AgentTurnView view) =>
        $"{view.Run.Id}: running turn {view.Number}, {view.Reading.Events} events{((view.Reading.Activity is { } activity) ? $"; last step: {activity}" : string.Empty)}";
    /// <summary>A commit's short form, or <c>?</c> when it is unknown.</summary>
    internal static string Short(string? commit) => ((commit is null) ? "?" : commit[..Math.Min(val1: 10, val2: commit.Length)]);
    /// <summary>Cuts <paramref name="text"/> to at most <paramref name="length"/> characters, its lines kept.</summary>
    internal static string? Truncate(string? text, int length) => (((text is null) || (text.Length <= length)) ? text : (text[..(length - 1)] + "…"));

    // A quiet of a minute or more is worth a reader's notice.
    private static string Quiet(double? minutes) => ((minutes is >= 1) ? $"  quiet {Number(value: minutes.Value)} min" : string.Empty);
    private static string Count(int? value) => ((value is { } count) ? count.ToString(provider: CultureInfo.InvariantCulture) : "?");
    private static string Count(long? value) => ((value is { } count) ? count.ToString(provider: CultureInfo.InvariantCulture) : "?");
    // Each class apart, ? where the CLI's stream does not report one.
    private static string Tokens(AgentTokens tokens) => ((tokens == default)
        ? "no token usage reported"
        : $"{Count(value: tokens.FreshInput)} fresh in / {Count(value: tokens.CacheWrites)} cache writes / {Count(value: tokens.CacheReads)} cache reads / {Count(value: tokens.Output)} out tokens");
    private static string Number(double value) => value.ToString(provider: CultureInfo.InvariantCulture);
}
