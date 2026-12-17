using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Puck.Cli.Agents;

/// <summary>A request to start an agent run.</summary>
/// <param name="Cli">The CLI's name or alias.</param>
/// <param name="Worktree">The directory the agent works in.</param>
/// <param name="Prompt">The first turn's prompt.</param>
/// <param name="Model">The model to ask for, or <see langword="null"/> for the repository's default, else the CLI's default.</param>
/// <param name="Effort">The effort to ask for, or <see langword="null"/> for the repository's default, else the CLI's default.</param>
/// <param name="Id">The run's name, or <see langword="null"/> to name it from the CLI and the time.</param>
/// <param name="TimeoutMinutes">When the supervisor stops the first turn, or <see langword="null"/> for never.</param>
/// <param name="Extra">Further CLI arguments every turn passes.</param>
/// <param name="RelayOf">The run this one takes the work over from, or <see langword="null"/>.</param>
public sealed record AgentStartRequest(string Cli, string Worktree, string Prompt, string? Model = null, string? Effort = null, string? Id = null, int? TimeoutMinutes = null, IReadOnlyList<string>? Extra = null, string? RelayOf = null);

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
public sealed record AgentRelayRequest(string Cli, string? Model = null, string? Effort = null, string? Id = null, string? Note = null, int? TimeoutMinutes = null, IReadOnlyList<string>? Extra = null, IReadOnlyList<AgentLegSpec>? Then = null, bool Cycle = false, int? MaxLegs = null);

/// <summary>An operation's answer: the run's status, or why the operation was refused.</summary>
/// <param name="Status">The run's status, or <see langword="null"/> when refused before there was one.</param>
/// <param name="Refusal">Why the operation was refused, or <see langword="null"/>.</param>
public sealed record AgentAnswer(JsonObject? Status, string? Refusal);

/// <summary>
/// The operations on agent runs that <c>puck agents</c> and the Operator's <c>puck_agent_*</c> tools share: start a run,
/// read its status, wait for its turn to end, continue it, relay it, stop it, and list runs. A run's state is
/// only what its store records and its processes show, so any process (another agent, another session, the CLI after the
/// MCP adapter that started the run has gone) reads and drives it the same way.
/// </summary>
/// <param name="store">The run store.</param>
/// <param name="clock">The clock every time and wait runs on.</param>
/// <param name="launcher">The turn launcher, by default the local machine's detached supervisor launcher.</param>
public sealed partial class AgentRuns(AgentRunStore store, TimeProvider clock, IAgentLauncher? launcher = null) {
    private readonly IAgentLauncher m_launcher = (launcher ?? new AgentLauncher(store: store));
    /// <summary>A run's states, as <see cref="StatusAsync"/> reports them.</summary>
    public static readonly IReadOnlyList<string> States = ["running", "succeeded", "failed", "exhausted", "stopped", "timed-out", "lost"];
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(seconds: 2);
    // How long a launch, from its prompt written to its supervisor recorded, can take: a first launch of a build copies
    // the CLI into the store before the supervisor starts.
    private static readonly TimeSpan LaunchGrace = TimeSpan.FromMinutes(minutes: 2);
    // How old a supervisor's heartbeat may be while it still counts as alive (it beats every AgentSupervisor.Heartbeat).
    // A reader inside a sandbox can neither see nor open the supervisor's process, but it reads the heartbeat file.
    private static readonly TimeSpan HeartbeatFresh = (3 * AgentSupervisor.Heartbeat);

    /// <summary>Gets the store.</summary>
    public AgentRunStore Store => store;

    /// <summary>Starts a run: records it, writes its first prompt and starts the supervisor that runs its first turn.</summary>
    /// <param name="request">The run.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The run's status, or the refusal.</returns>
    public Task<AgentAnswer> StartAsync(AgentStartRequest request, CancellationToken cancellationToken = default) =>
        StartAsync(request: request, relay: null, cancellationToken: cancellationToken);
    private async Task<AgentAnswer> StartAsync(AgentStartRequest request, AgentRelayRecord? relay, CancellationToken cancellationToken) {
        if (AgentCli.Named(name: request.Cli) is not { } cli) { return Refused(why: $"names no CLI: {request.Cli} (one of {string.Join(separator: ", ", values: AgentCli.All.Select(selector: static known => known.Name))})."); }
        if (!Directory.Exists(path: request.Worktree)) { return Refused(why: $"the worktree {request.Worktree} does not exist."); }
        if (string.IsNullOrWhiteSpace(value: request.Prompt)) { return Refused(why: "the prompt is empty."); }
        if ((request.Id is { } named) && !AgentRunStore.IsValidId(id: named)) { return Refused(why: $"{named} is no run name: letters, digits, '-', '_' and '.', starting with a letter or digit, at most 80 characters."); }
        if (!m_launcher.Installed(cli: cli)) { return Refused(why: $"{cli.Product} ({cli.Name}) is not installed on this machine: it is not on PATH."); }
        var worktree = Path.GetFullPath(path: request.Worktree);
        // What the run asks for: as given, and what it leaves unset from the repository's defaults.
        var (model, effort, defaulted, unresolved) = await AgentDefaults.ResolveAsync(cancellationToken: cancellationToken, cli: cli, effort: request.Effort, model: request.Model, worktree: worktree).ConfigureAwait(continueOnCapturedContext: false);

        if (unresolved is not null) { return Refused(why: unresolved); }
        var head = await CliGit.ReadOnlyAsync(arguments: ["rev-parse", "HEAD"], cancellationToken: cancellationToken, repository: worktree).ConfigureAwait(continueOnCapturedContext: false);
        var now = clock.GetUtcNow();
        var id = (request.Id ?? $"{cli.Name}-{now:yyyyMMdd-HHmmss}");
        var run = new AgentRunRecord(BaseCommit: ((head.ExitCode == 0) ? head.Stdout.Trim() : null), Cli: cli.Name, CreatedUtc: now, Defaulted: defaulted, Effort: effort, Extra: (request.Extra ?? []), Id: id, Machine: Environment.MachineName, Model: model, RelayOf: request.RelayOf, Worktree: worktree);

        for (var suffix = 2; !store.TryCreate(run: run); suffix++) {
            if (request.Id is not null) { return Refused(why: $"a run named {request.Id} already exists; name another or continue it with send."); }
            run = run with { Id = $"{id}-{suffix}" };
        }
        // Even a turn that exits before its launcher returns must find its own part of the plan.
        if (relay is not null) { QueueFollowingLeg(relay: relay); }
        return await LaunchAsync(cancellationToken: cancellationToken, prompt: request.Prompt, run: run, session: null, timeoutMinutes: request.TimeoutMinutes, turn: 1).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>
    /// Hands a run's work to another CLI as the next leg of a relay: once the run's latest turn has ended, a new run of
    /// <paramref name="request"/>'s CLI starts in the same worktree, on the same branch, with a baton made from the run
    /// store: the relay's goal (its first leg's first prompt), the previous leg's hand-off, the commits so far and the
    /// asker's note. The next leg owns the work: it fixes what it judges wrong and carries the work on, rather than
    /// reporting findings back. A successful leg with no commits ends a plan as <c>converged</c>. The supervisor evaluates
    /// a queued request after turn cleanup. A request made after the turn ends fires immediately regardless of outcome.
    /// A held request can be replaced.
    /// </summary>
    /// <param name="id">The run to hand over.</param>
    /// <param name="request">The next leg.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The run's status (with its relay), or the refusal.</returns>
    public async Task<AgentAnswer> RelayAsync(string id, AgentRelayRequest request, CancellationToken cancellationToken = default) {
        if (store.Run(id: id) is null) { return Refused(why: $"no run is named {id}."); }
        if (AgentCli.Named(name: request.Cli) is not { } cli) { return Refused(why: $"names no CLI: {request.Cli} (one of {string.Join(separator: ", ", values: AgentCli.All.Select(selector: static known => known.Name))})."); }
        if ((request.Id is { } named) && !AgentRunStore.IsValidId(id: named)) { return Refused(why: $"{named} is no run name: letters, digits, '-', '_' and '.', starting with a letter or digit, at most 80 characters."); }
        if (!m_launcher.Installed(cli: cli)) { return Refused(why: $"{cli.Product} ({cli.Name}) is not installed on this machine: it is not on PATH."); }
        var asked = store.Relay(id: id);

        // Settle a request already asked before judging this one: once the turn has ended it fires, or holds if it never
        // can (its leg was lost, or the supervisor that would have settled it was gone first).
        if ((asked is not null) && (store.RelayHold(id: id) is null) && (store.Run(id: asked.Next) is null)) {
            await FireRelayAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false);
        }
        var held = ((asked is null) ? null : store.RelayHold(id: id));

        if ((asked is not null) && ((held is null) || (store.Run(id: asked.Next) is not null))) { return Refused(why: $"{id} is already relayed to {asked.Next} ({asked.Cli})."); }
        var next = (request.Id ?? NextLegName(cli: cli, id: id));

        if (store.Run(id: next) is not null) { return Refused(why: $"a run named {next} already exists; name the next leg."); }
        if (request.Cycle && ((request.MaxLegs is null) || (request.MaxLegs < 2))) { return Refused(why: "a cycling relay needs --max-legs of 2 or more, so it ends even if no leg converges."); }
        // Only replace a held request after validating the new one. Record whether the caller could already see
        // the outcome so the supervisor and requester make the same decision if they race to fire the relay.
        var afterEnd = !Running(id: id, turn: store.LastTurn(id: id));

        if (!store.TryWriteRelay(id: id, replace: held, relay: new AgentRelayRecord(AfterEnd: afterEnd, Cli: cli.Name, Cycle: request.Cycle, Effort: request.Effort, Extra: (request.Extra ?? []), MaxLegs: request.MaxLegs, Model: request.Model, Next: next, Note: request.Note, RequestedUtc: clock.GetUtcNow(), Then: request.Then, TimeoutMinutes: request.TimeoutMinutes))) {
            return Refused(why: $"{id} was relayed by someone else at the same time.");
        }
        // Fired here when the turn has already ended; otherwise the supervisor fires it when the turn ends. Asked just as
        // the turn ended, both may try, and the next leg's fixed name lets only one succeed.
        if (await FireRelayAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false) is { Refusal: { } refusal }) {
            return Refused(why: $"the relay could not start: {refusal}");
        }
        return await AnswerAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Settles the relay asked of a run once its latest turn has ended: starts the next leg if the request and
    /// the turn's end allow it, and otherwise holds the request with why, so a caller can ask again. While the turn runs,
    /// the request waits. Called by the run's supervisor when its turn ends, by <see cref="StopAsync"/>, by a launch that
    /// failed, and by <see cref="RelayAsync"/>.</summary>
    /// <param name="id">The run whose relay to fire.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The next leg's answer, or <see langword="null"/> when no leg is due to start.</returns>
    public async Task<AgentAnswer?> FireRelayAsync(string id, CancellationToken cancellationToken = default) {
        if ((store.Run(id: id) is not { } run) || (store.Relay(id: id) is not { } relay) || (store.Run(id: relay.Next) is not null) || (store.RelayHold(id: id) is not null)) { return null; }
        var (state, end) = State(id: id, turn: store.LastTurn(id: id));

        if (state == "running") { return null; }
        // A caller asking after the end knows the outcome. An automatic hand-off requires success, except when
        // the provider refused the account and a different CLI can take over the unfinished work. A turn that was
        // stopped, never started or was lost holds its request as well: nothing else would ever fire it.
        if (!relay.AfterEnd) {
            if ((state != "succeeded") && !((state == "exhausted") && (relay.Cli != run.Cli))) {
                Hold(id: id, reason: state);
                return null;
            }
            if ((state == "succeeded") && relay.WhenChanged) {
                var commits = await LegCommitsAsync(cancellationToken: cancellationToken, run: run, until: (end?.EndCommit ?? "HEAD")).ConfigureAwait(continueOnCapturedContext: false);

                if (commits is null or 0) {
                    Hold(id: id, reason: ((commits is null) ? "unknown-commits" : "converged"));
                    return null;
                }
            }
        }
        if ((relay.MaxLegs is { } most) && (Legs(id: id).Count >= most)) {
            Hold(id: id, reason: "max-legs");
            return null;
        }
        var answer = await StartAsync(cancellationToken: cancellationToken, relay: relay, request: new AgentStartRequest(
            Cli: relay.Cli,
            Effort: relay.Effort,
            Extra: relay.Extra,
            Id: relay.Next,
            Model: relay.Model,
            Prompt: await BatonAsync(cancellationToken: cancellationToken, note: relay.Note, previous: run).ConfigureAwait(continueOnCapturedContext: false),
            RelayOf: run.Id,
            TimeoutMinutes: relay.TimeoutMinutes,
            Worktree: run.Worktree
        )).ConfigureAwait(continueOnCapturedContext: false);

        if (answer.Refusal is null) { return answer; }
        // Another firing that won the name is no failure. A next leg refused before it was created (its CLI gone, its
        // default unresolvable, its worktree removed) holds the request, which a caller can ask again.
        if (store.Run(id: relay.Next) is not null) { return null; }
        Hold(id: id, reason: "not-started");
        return answer;
    }
    private void Hold(string id, string reason) => store.TryWriteRelayHold(hold: new AgentRelayHold(HeldUtc: clock.GetUtcNow(), Reason: reason), id: id);
    // A cycling plan puts the leg about to start back at the end.
    private void QueueFollowingLeg(AgentRelayRecord relay) {
        List<AgentLegSpec> plan = [.. (relay.Then ?? []), .. (relay.Cycle ? (AgentLegSpec[])[new AgentLegSpec(Cli: relay.Cli, Effort: relay.Effort, Model: relay.Model)] : [])];

        if ((plan.Count > 0) && (AgentCli.Named(name: plan[0].Cli) is { } following)) {
            store.TryWriteRelay(id: relay.Next, relay: new AgentRelayRecord(
                Cli: following.Name,
                Cycle: relay.Cycle,
                Effort: plan[0].Effort,
                Extra: [],
                MaxLegs: relay.MaxLegs,
                Model: plan[0].Model,
                Next: NextLegName(cli: following, id: relay.Next),
                Note: relay.Note,
                RequestedUtc: clock.GetUtcNow(),
                Then: plan[1..],
                TimeoutMinutes: relay.TimeoutMinutes,
                WhenChanged: true
            ));
        }
    }
    // A missing count proves neither a change nor convergence.
    private static async Task<int?> LegCommitsAsync(AgentRunRecord run, string? until, CancellationToken cancellationToken) {
        if ((run.BaseCommit is not { } from) || (until is null) || !Directory.Exists(path: run.Worktree)) { return null; }
        var count = await CliGit.ReadOnlyAsync(arguments: ["rev-list", "--count", $"{from}..{until}"], cancellationToken: cancellationToken, repository: run.Worktree).ConfigureAwait(continueOnCapturedContext: false);

        return (((count.ExitCode == 0) && int.TryParse(provider: System.Globalization.CultureInfo.InvariantCulture, result: out var made, s: count.Stdout.Trim())) ? made : null);
    }
    // The relay's legs, first to last: back through each leg's predecessor, then forward through each started next leg.
    private List<AgentRunRecord> Legs(string id) {
        List<AgentRunRecord> legs = [];
        HashSet<string> seen = new(comparer: StringComparer.Ordinal);

        // Detect a loop by id. Truncating a long chain would lose its goal and defeat a larger --max-legs.
        for (var leg = store.Run(id: id); (leg is not null) && seen.Add(item: leg.Id); leg = ((leg.RelayOf is { } previous) ? store.Run(id: previous) : null)) { legs.Add(item: leg); }
        legs.Reverse();
        for (var leg = legs.LastOrDefault(); (leg is not null) && (store.Relay(id: leg.Id) is { } relay) && (store.Run(id: relay.Next) is { } next) && (next.RelayOf == leg.Id) && seen.Add(item: next.Id); leg = next) { legs.Add(item: next); }
        return legs;
    }
    private string NextLegName(string id, AgentCli cli) {
        var stem = (((id.Length + cli.Name.Length + 1) <= 76) ? $"{id}-{cli.Name}" : $"{id[..(75 - cli.Name.Length)]}-{cli.Name}");

        for (var suffix = 2; ; suffix++) {
            var name = ((suffix == 2) ? stem : $"{stem}{suffix}");

            if (store.Run(id: name) is null) { return name; }
        }
    }
    // The prompt the next leg of a relay starts from: the relay's protocol, its goal, the previous leg's hand-off, the
    // commits so far and the asker's note.
    private async Task<string> BatonAsync(AgentRunRecord previous, string? note, CancellationToken cancellationToken) {
        var legs = Legs(id: previous.Id);
        var first = legs[0];
        var goal = (TryRead(path: store.PromptOf(id: first.Id, turn: 1)) ?? "(the goal's prompt could not be read)");
        var previousCli = AgentCli.Named(name: previous.Cli);
        var lastTurn = store.LastTurn(id: previous.Id);
        var handOff = ((previousCli is null) ? null : Reading(cli: previousCli, id: previous.Id, turn: lastTurn).Message);
        var (state, _) = State(id: previous.Id, turn: lastTurn);
        var commits = "(not a git worktree)";

        if (first.BaseCommit is { } baseCommit) {
            var log = await CliGit.ReadOnlyAsync(arguments: ["log", "--reverse", "--format=%h %s", $"{baseCommit}..HEAD"], cancellationToken: cancellationToken, repository: previous.Worktree).ConfigureAwait(continueOnCapturedContext: false);

            commits = ((log.ExitCode != 0) ? $"(git log failed: {log.Stderr.Trim()})" : ((log.Stdout.Trim().Length == 0) ? "(none yet)" : log.Stdout.Trim()));
        }
        var baton = new System.Text.StringBuilder();

        baton.Append(value: $"You are leg {legs.Count + 1} of a relay, as run {store.Relay(id: previous.Id)?.Next}. You take this work over from {previousCli?.Product ?? previous.Cli} (run {previous.Id}), in its worktree {previous.Worktree}, on its branch. Nobody else works in it while you do.\n\n");
        baton.Append(value: "You own the work now, not a review of it. Read the goal and the work as it stands (the commits below and the tree), then fix directly whatever you judge wrong and carry the work on toward the goal. Put your effort where it moves the goal, not into matters of taste. Commit as you go. When you stop, end with a hand-off for whoever comes next: what you changed and why, what you verified and how, and what remains open.\n\n");
        baton.Append(value: "If you judge that the work already meets the goal and find nothing worth changing, change nothing and say so: a leg that changes nothing ends the relay.\n\n");
        if (state == "exhausted") { baton.Append(value: $"The previous leg did not finish: its provider refused it for its account ({Exhaustion(id: previous.Id, turn: lastTurn)}). Its work so far is in the tree and the commits below; carry it on from there.\n\n"); }
        baton.Append(value: $"## The goal (the first leg's brief, run {first.Id})\n\n{goal.Trim()}\n\n");
        baton.Append(value: $"## The previous leg's hand-off (run {previous.Id}, {previous.Cli}, {state})\n\n{(handOff?.Trim() is { Length: > 0 } said ? said : "(it left no message)")}\n\n");
        baton.Append(value: $"## Commits so far ({ShortCommit(commit: first.BaseCommit)}..HEAD)\n\n{commits}\n");
        if ((store.Relay(id: previous.Id) is { } asked) && (AgentCli.Named(name: asked.Cli)?.BatonHint is { } hint)) { baton.Append(value: $"\n## Your environment\n\n{hint}\n"); }
        if (note is { Length: > 0 }) { baton.Append(value: $"\n## A note from whoever started this leg\n\n{note.Trim()}\n"); }
        return baton.ToString();
    }
    private static string ShortCommit(string? commit) => ((commit is null) ? "?" : commit[..Math.Min(val1: 10, val2: commit.Length)]);
    private static string? TryRead(string path) {
        try { return File.ReadAllText(path: path); } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return null; }
    }
    // The relay a status reports: each leg with its CLI, state and the commits it made, and whether the relay converged
    // (its last leg ended succeeded without a commit of its own).
    private async Task<JsonObject?> RelayStatusAsync(string id, CancellationToken cancellationToken) {
        var legs = Legs(id: id);

        if ((legs.Count < 2) && (store.Relay(id: id) is null)) { return null; }
        var entries = new JsonArray();
        string? lastState = null;
        int? lastCommits = null;

        for (var index = 0; index < legs.Count; index++) {
            var leg = legs[index];
            var (state, end) = State(id: leg.Id, turn: store.LastTurn(id: leg.Id));
            var until = (end?.EndCommit ?? (((index + 1) < legs.Count) ? legs[index + 1].BaseCommit : "HEAD"));
            var commits = await LegCommitsAsync(cancellationToken: cancellationToken, run: leg, until: until).ConfigureAwait(continueOnCapturedContext: false);

            entries.Add(item: new JsonObject { ["id"] = leg.Id, ["cli"] = leg.Cli, ["state"] = state, ["commits"] = commits });
            lastState = state;
            lastCommits = commits;
        }
        var held = store.RelayHold(id: legs[^1].Id);
        var pending = ((held is null) && (store.Relay(id: legs[^1].Id) is { } relay) && (store.Run(id: relay.Next) is null)) ? relay : null;

        return new JsonObject {
            ["legs"] = entries,
            ["next"] = ((pending is null) ? null : new JsonObject { ["id"] = pending.Next, ["cli"] = pending.Cli, ["waiting"] = true, ["onlyIfChanged"] = pending.WhenChanged, ["then"] = new JsonArray([.. (pending.Then ?? []).Select(selector: static leg => (JsonNode)leg.ToString())]), ["cycle"] = pending.Cycle, ["maxLegs"] = pending.MaxLegs }),
            ["held"] = held?.Reason,
            ["converged"] = ((pending is null) && (legs.Count > 1) && (lastState == "succeeded") && (lastCommits == 0)),
        };
    }
    /// <summary>Continues a run with another turn in the same CLI session.</summary>
    /// <param name="id">The run.</param>
    /// <param name="prompt">The turn's prompt.</param>
    /// <param name="timeoutMinutes">When the supervisor stops the turn, or <see langword="null"/> for never.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The run's status, or the refusal.</returns>
    public async Task<AgentAnswer> SendAsync(string id, string prompt, int? timeoutMinutes = null, CancellationToken cancellationToken = default) {
        if ((store.Run(id: id) is not { } run) || (AgentCli.Named(name: run.Cli) is not { } cli)) { return Refused(why: $"no run is named {id}."); }
        if (string.IsNullOrWhiteSpace(value: prompt)) { return Refused(why: "the prompt is empty."); }
        var last = store.LastTurn(id: id);

        if (last == 0) { return Refused(why: $"No turn of {id} has launched yet."); }
        if (Running(id: id, turn: last)) { return Refused(why: $"turn {last} of {id} is still running; wait for it or stop it first."); }
        var session = Enumerable.Range(start: 1, count: last).Select(selector: turn => Reading(cli: cli, id: id, turn: turn).Session).FirstOrDefault(predicate: static found => (found is not null));

        if (session is null) { return Refused(why: $"{id} never reported a session to continue; start a new run instead."); }
        return await LaunchAsync(cancellationToken: cancellationToken, prompt: prompt, run: run, session: session, timeoutMinutes: timeoutMinutes, turn: (last + 1)).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Stops a run's running turn: records it stopped, then ends the agent's whole process tree and its supervisor.</summary>
    /// <param name="id">The run.</param>
    /// <returns>The run's status, or the refusal.</returns>
    public async Task<AgentAnswer> StopAsync(string id) {
        if ((store.Run(id: id) is not { } run) || (AgentCli.Named(name: run.Cli) is null)) { return Refused(why: $"no run is named {id}."); }
        var turn = store.LastTurn(id: id);

        if (turn == 0) { return Refused(why: $"No turn of {id} has launched yet."); }
        if (State(id: id, turn: turn).State != "running") { return await AnswerAsync(id: id).ConfigureAwait(continueOnCapturedContext: false); }
        store.TryWriteEnd(end: new AgentEndRecord(Detail: "stopped by puck agents stop", EndedUtc: clock.GetUtcNow(), ExitCode: null, Reason: "stopped"), id: id, turn: turn);
        // Ending the supervisor closes the turn's job, which ends every process the agent started, an orphaned background
        // task included; the agent's own tree is ended too where there is no job.
        if (store.Turn(id: id, turn: turn) is { } launch) { Kill(processId: launch.SupervisorId, startTicks: launch.SupervisorStartTicks); }
        if (store.Process(id: id, turn: turn) is { } agent) { Kill(processId: agent.ProcessId, startTicks: agent.StartTicks); }
        // The supervisor that would have settled a queued relay is gone: hold it here, so the caller can ask again.
        await FireRelayAsync(id: id).ConfigureAwait(continueOnCapturedContext: false);
        return await AnswerAsync(id: id).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Waits for a run's latest turn to end, or for <paramref name="timeout"/>.</summary>
    /// <param name="id">The run.</param>
    /// <param name="timeout">How long to wait; <see langword="null"/> waits until the turn ends.</param>
    /// <param name="cancellationToken">Ends the wait early.</param>
    /// <param name="progress">Told, every <paramref name="every"/> while the turn runs, a line of what the agent is doing;
    /// <see langword="null"/> for silence.</param>
    /// <param name="every">How often <paramref name="progress"/> is told; 30 seconds when <see langword="null"/>.</param>
    /// <returns>The run's status when the wait ended, or the refusal.</returns>
    public async Task<AgentAnswer> WaitAsync(string id, TimeSpan? timeout, CancellationToken cancellationToken = default, Action<string>? progress = null, TimeSpan? every = null) {
        if ((store.Run(id: id) is not { } run) || (AgentCli.Named(name: run.Cli) is null)) { return Refused(why: $"no run is named {id}."); }
        if (store.LastTurn(id: id) == 0) { return Refused(why: $"No turn of {id} has launched yet."); }
        using var deadline = ((timeout is { } bound) ? new CancellationTokenSource(delay: bound, timeProvider: clock) : null);
        using var limit = ((deadline is null) ? null : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token));
        var token = (limit?.Token ?? cancellationToken);
        var told = clock.GetUtcNow();

        while (Running(id: id, turn: store.LastTurn(id: id)) && !token.IsCancellationRequested) {
            try { await Task.Delay(cancellationToken: token, delay: PollInterval, timeProvider: clock).ConfigureAwait(continueOnCapturedContext: false); } catch (OperationCanceledException) { }
            if ((progress is not null) && ((clock.GetUtcNow() - told) >= (every ?? TimeSpan.FromSeconds(seconds: 30)))) {
                told = clock.GetUtcNow();
                var turn = store.LastTurn(id: id);
                var reading = Reading(cli: AgentCli.Named(name: run.Cli)!, id: id, turn: turn);

                progress(obj: $"{id}: running turn {turn}, {reading.Events} events{((reading.Activity is { } activity) ? $"; last step: {activity}" : string.Empty)}");
            }
        }
        return await AnswerAsync(id: id).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Reads every run's status, newest last.</summary>
    /// <param name="running">Whether to list only runs whose latest turn is running.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The statuses.</returns>
    public async Task<IReadOnlyList<JsonObject>> ListAsync(bool running, CancellationToken cancellationToken = default) {
        List<JsonObject> statuses = [];

        foreach (var id in store.Ids()) {
            cancellationToken.ThrowIfCancellationRequested();
            if (running && !Running(id: id, turn: store.LastTurn(id: id))) { continue; }
            if (await StatusAsync(cancellationToken: cancellationToken, id: id, brief: true).ConfigureAwait(continueOnCapturedContext: false) is { } status) { statuses.Add(item: status); }
        }
        return statuses;
    }
    /// <summary>Reads a run's status: its record, its latest turn's state and what the agent last did, said and spent, the
    /// commits its worktree gained since it started, and where its logs are.</summary>
    /// <param name="id">The run.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <param name="brief">Whether to skip Git and log paths and clip the last message.</param>
    /// <returns>The status, or <see langword="null"/> when no run is named <paramref name="id"/>.</returns>
    public async Task<JsonObject?> StatusAsync(string id, CancellationToken cancellationToken = default, bool brief = false) {
        if ((store.Run(id: id) is not { } run) || (AgentCli.Named(name: run.Cli) is not { } cli)) { return null; }
        var turn = store.LastTurn(id: id);
        var launch = store.Turn(id: id, turn: turn);
        var (state, end) = State(id: id, turn: turn);
        var reading = Reading(cli: cli, id: id, turn: turn);
        var session = (reading.Session ?? launch?.Session);
        var error = reading.Error;

        if ((state == "failed") && (error is null) && (end?.Reason == "exited")) {
            var tail = Tail(path: store.ErrorsOf(id: id, turn: turn));

            error = $"{cli.Name} exited {end.ExitCode} without ending its turn{((tail is null) ? "." : $": {tail}")}";
        }
        if ((state == "failed") && (error is null) && (end?.Reason == "not-started")) { error = end.Detail; }
        if (state == "exhausted") { error = $"the provider refused the turn for its account: {Exhaustion(id: id, turn: turn)}"; }
        if (state == "lost") {
            error = (((launch is null) && (store.Process(id: id, turn: turn) is null))
                ? "the turn's launch never recorded a supervisor: whoever launched it was ended mid-launch."
                : "the turn's supervisor is gone and recorded no end: the machine restarted, or its process was ended from outside.");
        }
        var status = new JsonObject {
            ["id"] = run.Id,
            ["cli"] = run.Cli,
            ["state"] = state,
            ["worktree"] = run.Worktree,
            ["model"] = run.Model,
            ["effort"] = run.Effort,
            ["session"] = session,
            ["turn"] = turn,
            ["createdUtc"] = run.CreatedUtc,
            ["machine"] = run.Machine,
            ["startedUtc"] = launch?.CreatedUtc,
            ["endedUtc"] = end?.EndedUtc,
            ["exitCode"] = end?.ExitCode,
            ["peakCommitGb"] = ((end?.PeakCommitGb is { } peak) ? Math.Round(digits: 2, value: peak) : null),
            ["detached"] = launch?.Detached,
            ["events"] = reading.Events,
            // How long the agent has said nothing: a running turn quiet for long may be stuck. It is reported, never acted
            // on; a run has no time limit unless its caller asked for one.
            ["quietMinutes"] = ((state == "running") ? QuietMinutes(id: id, turn: turn) : null),
            ["activity"] = reading.Activity,
            ["error"] = error,
            ["usage"] = reading.Usage?.DeepClone(),
            ["relayOf"] = run.RelayOf,
        };

        if (!brief || (state != "running")) { status["message"] = (brief ? Clip(text: reading.Message, length: 400) : reading.Message); }
        if (!brief && run.BaseCommit is { } baseCommit && Directory.Exists(path: run.Worktree)) {
            var log = await CliGit.ReadOnlyAsync(arguments: ["log", "--reverse", "--format=%h%x09%s", $"{baseCommit}..HEAD"], cancellationToken: cancellationToken, repository: run.Worktree).ConfigureAwait(continueOnCapturedContext: false);
            var changes = await CliGit.ReadOnlyAsync(arguments: ["status", "--porcelain", "--untracked-files=normal"], cancellationToken: cancellationToken, repository: run.Worktree).ConfigureAwait(continueOnCapturedContext: false);

            if (log.ExitCode == 0) {
                status["commits"] = new JsonArray([.. log.Stdout.Split(separator: '\n', options: StringSplitOptions.RemoveEmptyEntries).Select(selector: static line => line.TrimEnd(trimChar: '\r').Split(count: 2, separator: '\t')).Select(selector: static fields => (JsonNode)new JsonObject { ["commit"] = fields[0], ["subject"] = ((fields.Length > 1) ? fields[1] : string.Empty) })]);
            }
            if (changes.ExitCode == 0) { status["uncommittedFiles"] = changes.Stdout.Split(separator: '\n', options: StringSplitOptions.RemoveEmptyEntries).Length; }
        }
        if (!brief && (await RelayStatusAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false) is { } relay)) { status["relay"] = relay; }
        if (!brief) {
            status["files"] = new JsonObject {
                ["prompt"] = store.PromptOf(id: id, turn: turn),
                ["events"] = store.EventsOf(id: id, turn: turn),
                ["stderr"] = store.ErrorsOf(id: id, turn: turn),
                ["supervisor"] = store.SupervisorLogOf(id: id, turn: turn),
            };
        }
        return status;
    }

    // Records a turn's prompt, starts its detached supervisor, then records the launch.
    private async Task<AgentAnswer> LaunchAsync(AgentRunRecord run, int turn, string prompt, string? session, int? timeoutMinutes, CancellationToken cancellationToken) {
        var promptPath = store.PromptOf(id: run.Id, turn: turn);

        try {
            using var file = new FileStream(access: FileAccess.Write, mode: FileMode.CreateNew, path: promptPath, share: FileShare.None);
            using var writer = new StreamWriter(stream: file);

            writer.Write(value: prompt);
        } catch (IOException) when (File.Exists(path: promptPath)) {
            return Refused(why: $"turn {turn} of {run.Id} was launched by someone else at the same time.");
        }
        try {
            await m_launcher.LaunchAsync(run: run, session: session, timeoutMinutes: timeoutMinutes, turn: turn).ConfigureAwait(continueOnCapturedContext: false);
        } catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException) {
            store.TryWriteEnd(end: new AgentEndRecord(Detail: $"the supervisor did not start: {exception.Message}", EndedUtc: clock.GetUtcNow(), ExitCode: null, Reason: "not-started"), id: run.Id, turn: turn);
            // No supervisor will settle the plan leg queued on this run: hold it as failed.
            await FireRelayAsync(cancellationToken: cancellationToken, id: run.Id).ConfigureAwait(continueOnCapturedContext: false);
            return Refused(why: $"the supervisor did not start: {exception.Message}");
        }
        return await AnswerAsync(cancellationToken: cancellationToken, id: run.Id).ConfigureAwait(continueOnCapturedContext: false);
    }
    private async Task<AgentAnswer> AnswerAsync(string id, CancellationToken cancellationToken = default) {
        var status = await StatusAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false);

        return ((status is null) ? Refused(why: $"No status is available for {id}.") : new AgentAnswer(Refusal: null, Status: status));
    }
    // Waiting and filtering need no event stream: a turn with no end record is running exactly when something shows it
    // alive (Live), and one with an end record is not.
    private bool Running(string id, int turn) => ((store.End(id: id, turn: turn) is null) && Live(id: id, turn: turn));
    // The state of one turn: running while it is alive and no end is recorded; otherwise what the end record and the CLI's
    // own end-of-turn event say.
    private (string State, AgentEndRecord? End) State(string id, int turn) {
        var end = store.End(id: id, turn: turn);

        if (end is null) {
            if (Live(id: id, turn: turn)) { return ("running", null); }
            // The supervisor can finish between the end-record read and the liveness check.
            if ((end = store.End(id: id, turn: turn)) is null) { return ("lost", null); }
        }
        return (end.Reason switch {
            "stopped" => "stopped",
            "timed-out" => "timed-out",
            "exited" when (store.Run(id: id) is { } run) && (AgentCli.Named(name: run.Cli) is { } cli) && Reading(cli: cli, id: id, turn: turn).Succeeded => "succeeded",
            "exited" when (Exhaustion(id: id, turn: turn) is not null) => "exhausted",
            _ => "failed",
        }, end);
    }
    // Whether a turn with no end record is alive: its supervisor's heartbeat is fresh, or its supervisor (or, when its
    // launcher ended before recording the launch, the agent the supervisor recorded) still runs; or it is being launched
    // now. A run with no turn is one whose first launch is writing its prompt.
    private bool Live(string id, int turn) {
        var now = clock.GetUtcNow();

        if (turn == 0) { return ((store.Run(id: id) is { } run) && ((now - run.CreatedUtc) < LaunchGrace)); }
        if (store.Heartbeat(id: id, turn: turn) is { } beat && ((now - beat) < HeartbeatFresh)) { return true; }
        if (store.Turn(id: id, turn: turn) is { } launch) { return Alive(processId: launch.SupervisorId, startTicks: launch.SupervisorStartTicks); }
        if (store.Process(id: id, turn: turn) is { } agent) { return Alive(processId: agent.ProcessId, startTicks: agent.StartTicks); }
        return ((now.UtcDateTime - File.GetLastWriteTimeUtc(path: store.PromptOf(id: id, turn: turn))) < LaunchGrace);
    }
    // What the provider said when it refused a turn for its account: from the CLI's failure events, or failing those from
    // what it wrote to standard error; null when it did not refuse.
    private string? Exhaustion(string id, int turn) {
        if ((store.Run(id: id) is not { } run) || (AgentCli.Named(name: run.Cli) is not { } cli)) { return null; }
        return (Reading(cli: cli, id: id, turn: turn).Exhausted ?? AgentCli.ExhaustionIn(text: Tail(path: store.ErrorsOf(id: id, turn: turn))));
    }
    private double? QuietMinutes(string id, int turn) {
        var events = store.EventsOf(id: id, turn: turn);
        var since = (File.Exists(path: events) ? File.GetLastWriteTimeUtc(path: events) : (store.Turn(id: id, turn: turn)?.CreatedUtc.UtcDateTime ?? (DateTime?)null));

        return ((since is { } at) ? Math.Round(digits: 1, value: Math.Max(val1: 0, val2: (clock.GetUtcNow().UtcDateTime - at).TotalMinutes)) : null);
    }
    private AgentTurnReading Reading(AgentCli cli, string id, int turn) => cli.Read(lines: store.Events(id: id, turn: turn));
    private string? Tail(string path) {
        try {
            if (!File.Exists(path: path)) { return null; }
            using var stream = new FileStream(access: FileAccess.Read, mode: FileMode.Open, path: path, share: (FileShare.ReadWrite | FileShare.Delete));
            using var reader = new StreamReader(stream: stream);
            var lines = reader.ReadToEnd().Split(separator: '\n', options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

            return ((lines.Length == 0) ? null : Clip(text: string.Join(separator: " | ", values: lines.TakeLast(count: 3)), length: 400));
        } catch (IOException) {
            return null;
        }
    }
    private static string? Clip(string? text, int length) => ((text is null) || (text.Length <= length)) ? text : (text[..(length - 1)] + "…");
    private static AgentAnswer Refused(string why) => new(Refusal: why, Status: null);
    private static bool Alive(int processId, long startTicks) {
        try {
            using var process = Process.GetProcessById(processId: processId);

            return (!process.HasExited && (process.StartTime.ToUniversalTime().Ticks == startTicks));
        } catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) {
            return false;
        }
    }
    internal static void Kill(int processId, long startTicks) {
        try {
            using var process = Process.GetProcessById(processId: processId);

            if (process.StartTime.ToUniversalTime().Ticks == startTicks) { process.Kill(entireProcessTree: true); }
        } catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    /// <summary>Serializes an answer's status for text output: the fields a reader scans first, one per line.</summary>
    /// <param name="status">The status.</param>
    /// <returns>The text.</returns>
    public static string Describe(JsonObject status) {
        var text = new System.Text.StringBuilder();

        text.Append(value: $"{status["id"]}  {status["cli"]}  {status["state"]}  turn {status["turn"]}  events {status["events"]}");
        if (status["quietMinutes"] is JsonValue quiet && (quiet.GetValue<double>() >= 1)) { text.Append(value: $"  quiet {quiet} min"); }
        if (status["session"] is { } session) { text.Append(value: $"  session {session}"); }
        if (status["commits"] is JsonArray commits) { text.Append(value: $"  commits {commits.Count}"); }
        if (status["uncommittedFiles"] is { } dirty) { text.Append(value: $"  uncommitted {dirty}"); }
        text.Append(value: '\n').Append(value: $"  worktree {status["worktree"]}");
        if (status["activity"] is { } activity) { text.Append(value: '\n').Append(value: $"  last step: {activity}"); }
        if (status["error"] is { } error) { text.Append(value: '\n').Append(value: $"  error: {error}"); }
        if (status["relayOf"] is { } relayOf) { text.Append(value: '\n').Append(value: $"  took the work over from {relayOf}"); }
        if (status["relay"] is JsonObject relay) {
            text.Append(value: '\n').Append(value: $"  relay: {string.Join(separator: " -> ", values: ((relay["legs"] as JsonArray) ?? []).Select(selector: static leg => $"{leg?["id"]} ({leg?["cli"]}, {leg?["state"]}, {leg?["commits"]?.ToString() ?? "?"} commits)"))}");
            if (relay["next"] is JsonObject next) { text.Append(value: $" -> {next["id"]} ({next["cli"]}, waiting for this turn to end)"); }
            if (relay["converged"]?.GetValue<bool>() is true) { text.Append(value: "; converged: its last leg changed nothing"); } else if (relay["held"] is { } held) { text.Append(value: $"; ended: {held}"); }
        }
        if (status["commits"] is JsonArray listed) {
            foreach (var commit in listed) { text.Append(value: '\n').Append(value: $"  commit {commit?["commit"]} {commit?["subject"]}"); }
        }
        if (status["message"] is JsonValue message) { text.Append(value: '\n').Append(value: "  message:").Append(value: '\n').Append(value: message.GetValue<string>()); }
        return text.ToString();
    }

    /// <summary>The JSON options a status is written with.</summary>
    public static JsonSerializerOptions JsonOptions => AgentRunStore.Json;
}
