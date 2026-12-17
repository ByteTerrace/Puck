using System.Diagnostics;
using System.Text;

namespace Puck.Cli.Agents;

/// <summary>A request to hand a run's work to another CLI as the next leg of a relay.</summary>
/// <param name="Cli">The next leg's CLI's name or alias.</param>
/// <param name="Model">Its model, or <see langword="null"/> for the repository's default, else the CLI's default.</param>
/// <param name="Effort">Its effort, or <see langword="null"/> for the repository's default, else the CLI's default.</param>
/// <param name="Id">The next leg's run name, or <see langword="null"/> to name it from this run and the CLI.</param>
/// <param name="Note">What to add to the baton, or <see langword="null"/>.</param>
/// <param name="TimeoutMinutes">When the next leg's supervisor stops it, or <see langword="null"/> for never.</param>
/// <param name="Extra">Further CLI arguments the next leg passes.</param>
/// <param name="Then">The legs after the next one. A successful leg must commit to advance the plan.</param>
/// <param name="Cycle">Whether the plan repeats until a leg changes nothing or <paramref name="MaxLegs"/>.</param>
/// <param name="MaxLegs">The most legs the relay runs, its first included; <see langword="null"/> for no bound.</param>
public sealed record AgentRelayRequest(string Cli, string? Model = null, string? Effort = null, string? Id = null, string? Note = null, int? TimeoutMinutes = null,
    IReadOnlyList<string>? Extra = null, IReadOnlyList<AgentLegSpec>? Then = null, bool Cycle = false, int? MaxLegs = null);

/// <summary>
/// The relay of a run's work from leg to leg: a request records one successor in <c>relay.json</c>; once the leg's latest
/// turn has ended the request fires, starting the next leg in the same worktree with a baton made from the store, or holds
/// with why in <c>relay.held.json</c>, so every request ends fired or held. A plan writes each leg's own request before
/// the leg starts, so it carries on without a caller. The chain is read back from each leg's <c>relayOf</c> and each
/// started successor.
/// </summary>
/// <param name="store">The run store.</param>
/// <param name="turns">The turns' states.</param>
/// <param name="changes">The commits each leg made.</param>
/// <param name="startLeg">Starts the next leg of a relay, writing its own plan leg first.</param>
internal sealed class AgentRelays(AgentRunStore store, AgentTurns turns, AgentChanges changes, Func<AgentStartRequest, AgentRelayRecord, CancellationToken, Task<AgentAnswer>> startLeg) {
    // The longest stem a derived leg name takes, leaving room for a numeric suffix within a run id's 80 characters.
    private const int StemLength = 76;
    // What every leg is told of the relay it joins: it owns the work, and a leg that changes nothing ends the relay.
    private const string Protocol =
        "You own the work now, not a review of it. Read the goal and the work as it stands (the commits below and the tree), then fix directly " +
        "whatever you judge wrong and carry the work on toward the goal. Put your effort where it moves the goal, not into matters of taste. " +
        "Commit as you go. When you stop, end with a hand-off for whoever comes next: what you changed and why, what you verified and how, and " +
        "what remains open.\n\n" +
        "If you judge that the work already meets the goal and find nothing worth changing, change nothing and say so: a leg that changes " +
        "nothing ends the relay.\n\n";

    /// <summary>Records a relay of <paramref name="source"/> to <paramref name="cli"/>, then fires it if the source's turn has
    /// already ended. A request already pending is settled first; one that is held can be replaced.</summary>
    /// <returns>Why the request was refused, or <see langword="null"/> once it is recorded.</returns>
    public async Task<string?> RequestAsync(AgentRunRecord source, AgentCli cli, AgentRelayRequest request, CancellationToken cancellationToken) {
        var id = source.Id;
        var asked = store.Relay(id: id);

        // Settle a request already asked before judging this one: once the turn has ended it fires, or holds if it never can
        // (its leg was lost, or the supervisor that would have settled it was gone first).
        if ((asked is not null) && (store.RelayHold(id: id) is null) && (Successor(id: id, relay: asked) is null)) {
            await FireAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false);
        }
        var held = ((asked is null) ? null : store.RelayHold(id: id));

        if ((asked is not null) && ((held is null) || (Successor(id: id, relay: asked) is not null))) { return $"{id} is already relayed to {asked.Next} ({asked.Cli.Name})."; }
        var next = (request.Id ?? NextLegName(cli: cli, id: id));

        if (store.Run(id: next) is not null) { return $"a run named {next} already exists; name the next leg."; }
        if (request.Cycle && (request.MaxLegs is not >= 2)) { return "a cycling relay needs --max-legs of 2 or more, so it ends even if no leg converges."; }
        // A held request is replaced only once the new one is valid. Whether the caller could already see the outcome is
        // recorded, so the supervisor and the asker decide alike if they race to fire it.
        var relay = new AgentRelayRecord(
            AfterEnd: !turns.IsRunning(run: source),
            Cli: cli,
            Cycle: request.Cycle,
            Effort: request.Effort,
            Extra: (request.Extra ?? []),
            MaxLegs: request.MaxLegs,
            Model: request.Model,
            Next: next,
            Note: request.Note,
            RequestedUtc: turns.Clock.GetUtcNow(),
            Then: request.Then,
            TimeoutMinutes: request.TimeoutMinutes
        );

        if (!store.TryWriteRelay(id: id, relay: relay, replace: held)) { return $"{id} was relayed by someone else at the same time."; }
        // Fired here when the turn has already ended; otherwise the supervisor fires it when the turn ends. Asked just as the
        // turn ended, both may try, and the next leg's fixed name lets only one succeed.
        return ((await FireAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false) is { Refused: true } fired)
            ? $"the relay could not start: {fired.Refusal}"
            : null);
    }
    /// <summary>Settles the relay asked of a run once its latest turn has ended: starts the next leg if the request and the
    /// turn's end allow it, and otherwise holds the request with why, so a caller can ask again. While the turn runs, the
    /// request waits.</summary>
    /// <returns>The next leg's answer, or <see langword="null"/> when no leg is due to start.</returns>
    public async Task<AgentAnswer?> FireAsync(string id, CancellationToken cancellationToken) {
        if ((store.Run(id: id) is not { } run) || (store.Relay(id: id) is null)) { return null; }
        // The asker and the supervisor can both see the end. Serialize settlement with retries and reread the
        // request under the hold so neither can mistake a half-created successor for a failed start.
        using var hold = await store.HoldRelayAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false);

        if ((store.Relay(id: id) is not { } relay) || (Successor(id: run.Id, relay: relay) is not null) || (store.RelayHold(id: id) is not null)) { return null; }
        var leg = turns.Latest(run: run);

        if (leg.State == AgentRunState.Running) { return null; }
        if (await HoldFor(relay: relay, leg: leg, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false) is { } reason) {
            Hold(id: id, reason: reason);
            return null;
        }
        var answer = await startLeg(arg1: new AgentStartRequest(
            Cli: relay.Cli.Name,
            Effort: relay.Effort,
            Extra: relay.Extra,
            Id: relay.Next,
            Model: relay.Model,
            Prompt: await BatonAsync(cancellationToken: cancellationToken, leg: leg, relay: relay).ConfigureAwait(continueOnCapturedContext: false),
            RelayOf: run.Id,
            TimeoutMinutes: relay.TimeoutMinutes,
            Worktree: run.Worktree
        ), arg2: relay, arg3: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

        if (!answer.Refused) { return answer; }
        // Another firing that won the name is no failure. A next leg refused before it was created (its CLI gone, its default
        // unresolvable, its worktree removed) holds the request, which a caller can ask again.
        if (Successor(id: run.Id, relay: relay) is not null) { return null; }
        Hold(id: id, reason: AgentHoldReason.NotStarted);
        return answer;
    }
    /// <summary>Writes, on the leg about to start, its own part of the plan: the next plan leg, which needs a commit to
    /// fire. A cycling plan puts the leg about to start back at its end.</summary>
    public void QueueFollowingLeg(AgentRelayRecord relay) {
        List<AgentLegSpec> plan = [.. (relay.Then ?? []), .. (relay.Cycle ? (AgentLegSpec[])[new AgentLegSpec(Cli: relay.Cli, Effort: relay.Effort, Model: relay.Model)] : [])];

        if (plan is not [var following, .. var later]) { return; }
        store.TryWriteRelay(id: relay.Next, relay: new AgentRelayRecord(
            Cli: following.Cli,
            Cycle: relay.Cycle,
            Effort: following.Effort,
            Extra: [],
            MaxLegs: relay.MaxLegs,
            Model: following.Model,
            Next: NextLegName(cli: following.Cli, id: relay.Next),
            Note: relay.Note,
            RequestedUtc: turns.Clock.GetUtcNow(),
            Then: later,
            TimeoutMinutes: relay.TimeoutMinutes,
            WhenChanged: true
        ));
    }
    /// <summary>The relay a run is a leg of: each leg with its CLI, state and the commits it made, and whether the relay
    /// converged; <see langword="null"/> for a run that is no leg of one.</summary>
    public async Task<AgentRelayStatus?> StatusAsync(AgentTurnView view, CancellationToken cancellationToken) {
        var run = view.Run;
        var legs = Legs(id: run.Id);

        if ((legs.Count < 2) && (store.Relay(id: run.Id) is null)) { return null; }
        List<AgentRelayLeg> entries = [];

        for (var index = 0; index < legs.Count; index++) {
            var leg = ((legs[index].Id == run.Id) ? view : turns.Latest(run: legs[index]));
            var commits = await CommitsAsync(cancellationToken: cancellationToken, leg: leg, next: legs.ElementAtOrDefault(index: (index + 1))).ConfigureAwait(continueOnCapturedContext: false);

            entries.Add(item: new AgentRelayLeg(Cli: leg.Run.Cli, Commits: commits, Id: leg.Run.Id, State: leg.State));
        }
        var last = legs[^1];
        var held = store.RelayHold(id: last.Id);
        var pending = (((held is null) && (store.Relay(id: last.Id) is { } relay) && (Successor(id: last.Id, relay: relay) is null)) ? relay : null);

        return new AgentRelayStatus(
            Converged: ((pending is null) && (legs.Count > 1) && entries[^1] is { State: AgentRunState.Succeeded, Commits: 0 }),
            Held: held?.Reason,
            Legs: entries,
            Next: ((pending is null) ? null : new AgentRelayNext(
                Cli: pending.Cli,
                Cycle: pending.Cycle,
                Id: pending.Next,
                MaxLegs: pending.MaxLegs,
                OnlyIfChanged: pending.WhenChanged,
                Then: [.. (pending.Then ?? []).Select(selector: static spec => spec.ToString())],
                Waiting: true
            ))
        );
    }
    /// <summary>The relay's legs, first to last: back through each leg's predecessor, then forward through each started
    /// successor. A loop is cut by id; a long chain is never truncated, which would lose its goal and defeat a larger
    /// --max-legs.</summary>
    public List<AgentRunRecord> Legs(string id) {
        List<AgentRunRecord> legs = [];
        HashSet<string> seen = new(comparer: StringComparer.Ordinal);

        for (var leg = store.Run(id: id); (leg is not null) && seen.Add(item: leg.Id); leg = ((leg.RelayOf is { } previous) ? store.Run(id: previous) : null)) {
            legs.Add(item: leg);
        }
        legs.Reverse();
        while ((legs.LastOrDefault() is { } leg) && (store.Relay(id: leg.Id) is { } relay) &&
            (Successor(id: leg.Id, relay: relay) is { } next) && seen.Add(item: next.Id)) {
            legs.Add(item: next);
        }
        return legs;
    }
    /// <summary>The run a relay of <paramref name="id"/> started, or <see langword="null"/>: a name can be taken while a relay
    /// waits, so only the run that names this source back is its successor.</summary>
    public AgentRunRecord? Successor(string id, AgentRelayRecord relay) =>
        (((store.Run(id: relay.Next) is { } next) && (next.RelayOf == id)) ? next : null);

    // Why a leg's ended turn holds its relay rather than firing it, or null when it fires. A caller asking after the end
    // knows the outcome. An automatic hand-off requires success, except when the provider refused the account and a
    // different CLI can take over the unfinished work; a plan leg also requires a commit.
    private async Task<AgentHoldReason?> HoldFor(AgentRelayRecord relay, AgentTurnView leg, CancellationToken cancellationToken) {
        if (!relay.AfterEnd) {
            switch (leg.State) {
                case AgentRunState.Succeeded when relay.WhenChanged:
                    var commits = await CommitsAsync(cancellationToken: cancellationToken, leg: leg, next: null).ConfigureAwait(continueOnCapturedContext: false);

                    if (commits is null or 0) { return ((commits is null) ? AgentHoldReason.UnknownCommits : AgentHoldReason.Converged); }
                    break;
                case AgentRunState.Succeeded:
                    break;
                case AgentRunState.Exhausted when (relay.Cli != leg.Run.Cli):
                    break;
                case var ended:
                    return Held(state: ended);
            }
        }
        return (((relay.MaxLegs is { } most) && (Legs(id: leg.Run.Id).Count >= most)) ? AgentHoldReason.MaxLegs : null);
    }
    // The commits a leg made: from its base to the commit its last turn ended on, else the next leg's base, else HEAD.
    private async Task<int?> CommitsAsync(AgentTurnView leg, AgentRunRecord? next, CancellationToken cancellationToken) =>
        (await changes.OfAsync(
            cancellationToken: cancellationToken,
            run: leg.Run,
            until: (leg.End?.EndCommit ?? next?.BaseCommit ?? "HEAD")
        ).ConfigureAwait(continueOnCapturedContext: false))?.Commits;
    private void Hold(string id, AgentHoldReason reason) => store.TryWriteRelayHold(hold: new AgentRelayHold(HeldUtc: turns.Clock.GetUtcNow(), Reason: reason), id: id);
    private static AgentHoldReason Held(AgentRunState state) => state switch {
        AgentRunState.Failed => AgentHoldReason.Failed,
        AgentRunState.TimedOut => AgentHoldReason.TimedOut,
        AgentRunState.Exhausted => AgentHoldReason.Exhausted,
        AgentRunState.Stopped => AgentHoldReason.Stopped,
        AgentRunState.Lost => AgentHoldReason.Lost,
        AgentRunState.Running or AgentRunState.Succeeded => throw new UnreachableException(message: $"a {state} leg holds nothing."),
        _ => throw new UnreachableException(message: $"{state} is no state."),
    };
    private string NextLegName(string id, AgentCli cli) {
        var stem = $"{id[..Math.Min(val1: id.Length, val2: (StemLength - 1 - cli.Name.Length))]}-{cli.Name}";

        for (var suffix = 2; ; suffix++) {
            var name = ((suffix == 2) ? stem : $"{stem}{suffix}");

            if (store.Run(id: name) is null) { return name; }
        }
    }
    // The prompt the next leg of a relay starts from: the relay's protocol, its goal, the previous leg's hand-off, the
    // commits so far and the asker's note.
    private async Task<string> BatonAsync(AgentTurnView leg, AgentRelayRecord relay, CancellationToken cancellationToken) {
        var previous = leg.Run;
        var legs = Legs(id: previous.Id);
        var first = legs[0];
        var goal = (ReadPrompt(path: store.PromptOf(id: first.Id, turn: 1)) ?? "(the goal's prompt could not be read)");
        var commits = first.BaseCommit switch {
            null => "(not a git worktree)",
            var from => (await AgentGit.LogAsync(cancellationToken: cancellationToken, from: from, worktree: previous.Worktree).ConfigureAwait(continueOnCapturedContext: false)) switch {
                null => "(git could not list them)",
                [] => "(none yet)",
                var log => string.Join(separator: '\n', values: log.Select(selector: static commit => $"{commit.Commit} {commit.Subject}")),
            },
        };
        var baton = new StringBuilder();

        var handOff = ((leg.Reading.Message?.Trim() is { Length: > 0 } said) ? said : "(it left no message)");

        baton.Append(handler: $"You are leg {legs.Count + 1} of a relay, as run {relay.Next}. You take this work over from {previous.Cli.Product} (run {previous.Id}), ");
        baton.Append(handler: $"in its worktree {previous.Worktree}, on its branch. Nobody else works in it while you do.\n\n");
        baton.Append(value: Protocol);
        if (leg.State == AgentRunState.Exhausted) {
            baton.Append(handler: $"The previous leg did not finish: its provider refused it for its account ({leg.Refusal}). ");
            baton.Append(value: "Its work so far is in the tree and the commits below; carry it on from there.\n\n");
        }
        baton.Append(handler: $"## The goal (the first leg's brief, run {first.Id})\n\n{goal.Trim()}\n\n");
        baton.Append(handler: $"## The previous leg's hand-off (run {previous.Id}, {previous.Cli.Name}, {AgentText.Name(state: leg.State)})\n\n{handOff}\n\n");
        baton.Append(handler: $"## Commits so far ({AgentText.Short(commit: first.BaseCommit)}..HEAD)\n\n{commits}\n");
        if (relay.Cli.BatonHint is { } hint) { baton.Append(handler: $"\n## Your environment\n\n{hint}\n"); }
        if (relay.Note is { Length: > 0 } note) { baton.Append(handler: $"\n## A note from whoever started this leg\n\n{note.Trim()}\n"); }
        return baton.ToString();
    }
    private static string? ReadPrompt(string path) {
        try {
            return File.ReadAllText(path: path);
        } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            return null;
        }
    }
}
