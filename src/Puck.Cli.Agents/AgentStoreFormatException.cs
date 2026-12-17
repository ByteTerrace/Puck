using System.Globalization;

namespace Puck.Cli.Agents;

/// <summary>
/// An agent run or store operation refused because the record or store uses a format version this CLI does not understand
/// (<see cref="AgentRunStore.Format"/>): judging liveness or quiet time from an unfamiliar layout could mark a live agent
/// lost and fire a competing leg into its worktree. Names which build or checkout wrote it so the caller can read it there.
/// </summary>
public sealed class AgentStoreFormatException(
    string store,
    string? runId,
    int? recorded,
    string? rawFormat,
    int spoken,
    AgentStoreWriter? writer = null
) : InvalidOperationException(message: FormatMessage(store: store, runId: runId, recorded: recorded, rawFormat: rawFormat, spoken: spoken, writer: writer)) {
    /// <summary>Gets the shared agent run store directory.</summary>
    public string Store { get; } = store;

    /// <summary>Gets the run id that carried the unsupported format, or <see langword="null"/> for a store-level check.</summary>
    public string? RunId { get; } = runId;

    /// <summary>Gets the format version recorded, or <see langword="null"/> when the format value was not a valid integer.</summary>
    public int? Recorded { get; } = recorded;

    /// <summary>Gets the highest format version this CLI speaks.</summary>
    public int Spoken { get; } = spoken;

    /// <summary>Gets the writer that created the record or store format stamp, when recorded.</summary>
    public AgentStoreWriter? Writer { get; } = writer;

    /// <summary>Where a caller can run a CLI speaking the recorded format.</summary>
    public static string FormatAdvice(int? recorded, AgentStoreWriter? writer) {
        if (writer?.Checkout is { Length: > 0 } checkout) {
            return $"Run 'puck agents' in {checkout}{(writer.Revision is { Length: > 0 } rev ? $" (written by {rev})" : string.Empty)}, or merge that revision and rerun puck here.";
        }
        if (writer?.Build is { Length: > 0 } build) {
            return $"Read it with the build at {build}{(writer.Revision is { Length: > 0 } rev ? $" ({rev})" : string.Empty)}, or merge a revision speaking format {recorded?.ToString(CultureInfo.InvariantCulture) ?? "that"} or later and rerun puck here.";
        }
        if (writer?.Revision is { Length: > 0 } revision) {
            return $"Merge revision {revision} and rerun puck here.";
        }
        return $"Run 'puck agents' from a checkout speaking format {recorded?.ToString(CultureInfo.InvariantCulture) ?? "a newer"} or later, or merge it and rerun puck here.";
    }

    private static string FormatMessage(string store, string? runId, int? recorded, string? rawFormat, int spoken, AgentStoreWriter? writer) {
        var subject = (runId is not null)
            ? $"run '{runId}' in {CliPaths.ToDisplay(fullPath: store)}"
            : $"the agent run store {CliPaths.ToDisplay(fullPath: store)}";
        var version = (recorded is > 0)
            ? $"uses agent store format {recorded}, and this CLI speaks format {spoken}: liveness and quiet time cannot be judged safely."
            : $"uses an unrecognized agent store format ({rawFormat ?? "invalid"}), and this CLI speaks formats 1-{spoken}: liveness and quiet time cannot be judged safely.";

        return $"{subject} {version} {FormatAdvice(recorded: recorded, writer: writer)}";
    }
}
