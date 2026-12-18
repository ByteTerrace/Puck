using System.Text.Json;

using Puck.Hosting;

namespace Puck.Cli.Agents;

/// <summary>What ended a relay wait, with the original id, the chain from its first leg, the last
/// leg's state and any successor still due. A hold uses the store's own reason.</summary>
public sealed record AgentRelayResult(string Id, string Reason, IReadOnlyList<string> Legs, AgentRunState? State = null, string? Next = null, string? Error = null) {
    public int ExitCode => Reason switch {
        "converged" => 4,
        "max-legs" => 5,
        "stopped" => 6,
        "checks-failed" => 7,
        "ended" when (State == AgentRunState.Succeeded) => CliExit.Success,
        "pending" => AgentsCommand.StillRunning,
        "no-run" or "not-relay" => 2,
        _ => CliExit.Failed,
    };
}

/// <summary>Observes the same chain and turn liveness as status. Never settles a request or
/// consults Git. Only a change, a liveness check or a launch deadline calls for another look.</summary>
internal sealed class AgentRelayWait(AgentRunStore store, TimeProvider clock) {
    private static readonly TimeSpan ReadBound = TimeSpan.FromSeconds(seconds: 10);
    private static readonly TimeSpan Retry = TimeSpan.FromSeconds(seconds: 1);

    private readonly AgentTurns m_turns = new(clock: clock, store: store);

    public async Task<AgentRelayResult> WaitAsync(string id, TimeSpan? timeout, CancellationToken cancellationToken) {
        using var signal = new DirectoryChangeSignal(filter: "*.json");
        using var bound = new CancellationTokenSource(delay: (timeout ?? Timeout.InfiniteTimeSpan), timeProvider: clock);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token1: bound.Token, token2: cancellationToken);
        var last = new AgentRelayResult(Id: id, Legs: [], Reason: "pending");
        var failures = 0;

        try {
            while (true) {
                waiting.Token.ThrowIfCancellationRequested();
                TimeSpan check;

                try {
                    // A blocked filesystem read must not trap the caller. Bound even the number of
                    // stranded reads. A late answer has no side effects and cannot replace a newer one.
                    var snapshot = await Task.Run(function: () => Read(id: id), cancellationToken: waiting.Token)
                        .WaitAsync(timeout: ReadBound, timeProvider: clock, cancellationToken: waiting.Token).ConfigureAwait(continueOnCapturedContext: false);

                    (var result, check) = snapshot;
                    if ((result.Reason == "no-run") && (last.Legs.Count > 0)) { throw new IOException(message: AgentRefusals.NoRun(id: id)); }
                    if (result.Reason != "pending") { return result; }
                    last = result;
                    failures = 0;
                } catch (Exception error) when ((error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or TimeoutException)) {
                    if (++failures >= 3) { return last with { Reason = "unreadable", Error = error.Message }; }
                    await Task.Delay(delay: Retry, timeProvider: clock, cancellationToken: waiting.Token).ConfigureAwait(continueOnCapturedContext: false);
                    continue;
                }

                var tail = store.RunDirectory(id: last.Legs[^1]);

                signal.Watch(directories: (((last.Next is { } next) && (last.State != AgentRunState.Running)) ? [tail, store.RunDirectory(id: next)] : [tail]));
                // A newly installed watch requires an immediate reread to close the read/watch race.
                if (signal.TakeChanged()) { continue; }
                try {
                    await signal.WhenChanged().WaitAsync(timeout: ((signal.Blind && (Retry < check)) ? Retry : check), timeProvider: clock, cancellationToken: waiting.Token).ConfigureAwait(continueOnCapturedContext: false);
                } catch (TimeoutException) { }
                signal.TakeChanged();
            }
        } catch (OperationCanceledException) when (bound.IsCancellationRequested) {
            return last;
        }
    }

    private (AgentRelayResult Result, TimeSpan Check) Read(string id) {
        if (store.Run(id: id) is not { } run) {
            return (new AgentRelayResult(Id: id, Legs: [], Reason: "no-run", Error: AgentRefusals.NoRun(id: id)), default);
        }
        var legs = AgentRelays.Legs(run: run, store: store);
        var tail = legs[^1];
        var request = store.Relay(id: tail.Id);
        var held = store.RelayHold(id: tail.Id);
        var ended = (m_turns.IsRunning(run: tail) ? null : m_turns.Latest(run: tail));
        var state = (ended?.State ?? AgentRunState.Running);
        var status = new AgentRelayResult(Id: id, Legs: [.. legs.Select(selector: static leg => leg.Id)], Reason: "pending", State: state, Next: request?.Next);

        if ((request is not null) && !AgentRunStore.IsValidId(id: request.Next)) { throw new InvalidDataException(message: $"Invalid successor of {tail.Id}."); }
        if ((legs.Count == 1) && (request is null)) { return (status with { Reason = "not-relay" }, default); }
        if (held is not null) { return (status with { Reason = AgentText.Name(reason: held.Reason) }, default); }
        if (state == AgentRunState.Lost) {
            var reason = (((ended?.Number == 0) && (legs.Count > 1)) ? "successor-timeout" : "lost");

            return (status with { Reason = reason, Error = ended?.Error }, default);
        }
        if (state == AgentRunState.Running) {
            var number = store.LastTurn(id: tail.Id);
            var until = ((number == 0) ? (tail.CreatedUtc + AgentRuns.LaunchGrace) :
                (store.BeatUtc(id: tail.Id, launch: store.Turn(id: tail.Id, turn: number), turn: number, summary: store.Summary(id: tail.Id, turn: number)) + AgentRuns.HeartbeatFresh));
            var remaining = (until - clock.GetUtcNow());

            return (status, (((remaining is { } live) && (live > TimeSpan.Zero) && (live <= AgentRuns.HeartbeatFresh)) ? live : AgentSupervisor.Heartbeat));
        }
        if (request is null) {
            var outcome = ((state == AgentRunState.Succeeded) ? ((ended?.End?.Converged == true) ? "converged" : "ended") : AgentText.Name(state: state));

            return (status with { Reason = outcome, Error = ended?.Error }, default);
        }
        // A manual request may arrive much later than the end. Repeating a wait never restarts grace.
        var since = (((ended?.End?.EndedUtc is { } end) && (end > request.RequestedUtc)) ? end : request.RequestedUtc);
        var left = (AgentRuns.NextLegLaunch - (clock.GetUtcNow() - since));

        if (left > TimeSpan.Zero) { return (status, left); }
        // The successor could have appeared between walking the chain and reading the end.
        if (AgentRelays.Successor(store: store, id: tail.Id, relay: request) is not null) {
            if (legs.Any(predicate: leg => (leg.Id == request.Next))) { throw new InvalidDataException(message: $"Cycle at {tail.Id}."); }
            return (status, TimeSpan.Zero);
        }
        return (status with { Reason = "successor-timeout" }, default);
    }
}
