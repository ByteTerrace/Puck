using System.Text.Json.Serialization;

using Puck.Abstractions;

namespace Puck.Cli.Agents;

/// <summary>A run in a few members: the line a listing gives it, and the receipt a start, send, relay, stop or wait
/// answers with. Its full status (<see cref="AgentStatus"/>) holds the rest. A member with nothing to say is left
/// out.</summary>
/// <param name="Id">The run's id.</param>
/// <param name="Cli">The CLI.</param>
/// <param name="State">The latest turn's state.</param>
/// <param name="Turn">The latest turn's number.</param>
/// <param name="Worktree">The directory the agent works in, with forward slashes.</param>
/// <param name="EndedUtc">When the latest turn ended, to the second.</param>
/// <param name="QuietMinutes">How long the running turn has been quiet.</param>
/// <param name="Activity">The running agent's latest step, clipped.</param>
/// <param name="Error">Why the turn did not succeed; clipped, except in a finished wait's receipt.</param>
/// <param name="Message">What the agent said last, in a finished wait's receipt.</param>
/// <param name="Relay">The hand-off after this run; receipts only.</param>
/// <param name="Next">What to call next, as the caller's own door spells it; receipts only.</param>
public sealed record AgentRunBrief(
    string Id,
    AgentCli Cli,
    AgentRunState State,
    int Turn,
    string Worktree,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? EndedUtc = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? QuietMinutes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Activity = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Error = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Message = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AgentBriefRelay? Relay = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Next = null
) {
    // The longest step and error a brief carries; the status holds them whole.
    private const int ClippedLength = 120;

    /// <summary>The line a listing gives a run.</summary>
    /// <param name="status">The run's status, brief or full.</param>
    /// <returns>The brief.</returns>
    public static AgentRunBrief Of(AgentStatus status) => new(
        Activity: ((status.State == AgentRunState.Running) ? AgentText.Truncate(length: ClippedLength, text: status.Activity) : null),
        Cli: status.Cli,
        EndedUtc: ((status.EndedUtc is { } ended) ? ended.AddTicks(ticks: -(ended.Ticks % TimeSpan.TicksPerSecond)) : null),
        Error: AgentText.Truncate(length: ClippedLength, text: status.Error),
        Id: status.Id,
        QuietMinutes: status.QuietMinutes,
        State: status.State,
        Turn: status.Turn,
        Worktree: PuckPaths.Slashed(path: status.Worktree)
    );
    /// <summary>The receipt an operation on a run answers with: the run's line, the hand-off after it and what to call
    /// next.</summary>
    /// <param name="status">The run's full status.</param>
    /// <param name="tools">Whether the caller holds the Operator's tools, so <see cref="Next"/> names one; otherwise it
    /// names a <c>puck agents</c> command.</param>
    /// <param name="message">Whether to carry the ended turn's whole message and error, as a wait for them does.</param>
    /// <returns>The receipt.</returns>
    public static AgentRunBrief Receipt(AgentStatus status, bool tools, bool message = false) {
        var brief = Of(status: status);
        var ended = (status.State != AgentRunState.Running);
        var relay = AgentBriefRelay.After(id: status.Id, relay: status.Relay);

        // A send can resume an earlier leg once the whole chain is idle. A fired or held hand-off
        // then belongs to an older turn. Waiting on that relay would return its tail's stale result.
        if (!ended && (relay is { Waiting: false })) { relay = null; }
        var following = ((status.Relay?.Next is not null) || (status.Relay?.Legs.LastOrDefault()?.State == AgentRunState.Running));

        return brief with {
            Error = ((message && ended) ? status.Error : brief.Error),
            Message = ((message && ended) ? status.Message : null),
            Next = (relay, ended) switch {
                ({ Next: not null }, _) when following => (tools ? $"puck_wait with relay {status.Id}" : $"puck agents wait {status.Id} --relay"),
                (_, true) => (tools ? "puck_agent_status" : $"puck agents status {status.Id}"),
                _ => (tools ? "puck_agent_wait" : $"puck agents wait {status.Id}"),
            },
            Relay = relay,
        };
    }
}

/// <summary>The hand-off after a run, as its receipt gives it.</summary>
/// <param name="Waiting">Whether the next leg still waits for this run's turn to end; otherwise it has started or is
/// held.</param>
/// <param name="Next">The next leg's run id, or <see langword="null"/> when its request is held.</param>
/// <param name="Held">Why the request did not fire.</param>
public sealed record AgentBriefRelay(
    bool Waiting,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Next = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] AgentHoldReason? Held = null
) {
    /// <summary>Reads the hand-off after one leg of a relay.</summary>
    /// <param name="id">The leg.</param>
    /// <param name="relay">The relay it is a leg of, or <see langword="null"/>.</param>
    /// <returns>The hand-off, or <see langword="null"/> when none was asked of the leg.</returns>
    internal static AgentBriefRelay? After(string id, AgentRelayStatus? relay) {
        if (relay is null) { return null; }
        if (relay.Legs.SkipWhile(predicate: leg => (leg.Id != id)).Skip(count: 1).FirstOrDefault() is { } started) { return new AgentBriefRelay(Next: started.Id, Waiting: false); }
        if (relay.Next is { } next) { return new AgentBriefRelay(Next: next.Id, Waiting: true); }
        return ((relay.Held is { } held) ? new AgentBriefRelay(Held: held, Waiting: false) : null);
    }
}

/// <summary>One page of a listing that is kept oldest first and read newest first. The page after it is the one before
/// its oldest entry, so entries added meanwhile move nothing.</summary>
/// <typeparam name="T">What the listing holds.</typeparam>
/// <param name="Items">The page, newest first.</param>
/// <param name="Older">How many entries are older than the page.</param>
/// <param name="Before">The id to ask for the next page with, or <see langword="null"/> when nothing is older.</param>
internal readonly record struct AgentPage<T>(IReadOnlyList<T> Items, int Older, string? Before) {
    /// <summary>Takes a page.</summary>
    /// <param name="all">The listing, oldest first.</param>
    /// <param name="id">An entry's id.</param>
    /// <param name="before">The id the page ends before, or <see langword="null"/> for the newest page.</param>
    /// <param name="count">The most entries a page holds.</param>
    /// <param name="admits">Which entries are paged, or <see langword="null"/> for all.</param>
    /// <returns>The page.</returns>
    public static AgentPage<T> Of(IReadOnlyList<T> all, Func<T, string> id, string? before, int count, Func<T, bool>? admits = null) {
        var rest = ((before is null) ? all : all.TakeWhile(predicate: entry => (id(arg: entry) != before)))
            .Where(predicate: entry => (admits?.Invoke(arg: entry) ?? true))
            .Reverse()
            .ToArray();
        var items = rest[..Math.Min(val1: count, val2: rest.Length)];
        var older = (rest.Length - items.Length);

        return new AgentPage<T>(Before: ((older > 0) ? id(arg: items[^1]) : null), Items: items, Older: older);
    }
}
