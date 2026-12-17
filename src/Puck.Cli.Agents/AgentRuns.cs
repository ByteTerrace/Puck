using System.ComponentModel;
using System.Globalization;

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
public sealed record AgentStartRequest(string Cli, string Worktree, string Prompt, string? Model = null, string? Effort = null, string? Id = null,
    int? TimeoutMinutes = null, IReadOnlyList<string>? Extra = null, string? RelayOf = null);

/// <summary>What <see cref="AgentRuns.Prune"/> removed.</summary>
/// <param name="Store">The run store.</param>
/// <param name="DryRun">Whether nothing was removed: <paramref name="Removed"/> names what would have been.</param>
/// <param name="Removed">The runs removed, oldest first.</param>
/// <param name="Running">The runs whose latest turn is running, which are kept with every leg of their relay.</param>
/// <param name="Failed">The runs that could not be removed, each with why.</param>
public sealed record AgentPruneReport(string Store, bool DryRun, IReadOnlyList<string> Removed, IReadOnlyList<string> Running, IReadOnlyList<string> Failed);

/// <summary>
/// The operations on agent runs that <c>puck agents</c> and the Operator's <c>puck_agent_*</c> tools share: start a run,
/// read its status, wait for its turn to end, continue it, relay it, stop it, list, report and prune runs. A run's state
/// is only what its store records and its processes show, so any process (another agent, another session, the CLI after
/// the MCP adapter that started the run has gone) reads and drives it the same way.
/// </summary>
public sealed class AgentRuns {
    /// <summary>How long a launch can take, from its turn's claim to its supervisor recorded, while the turn still reads
    /// running: a first launch of a build copies the CLI into the store before the supervisor starts.</summary>
    public static readonly TimeSpan LaunchGrace = TimeSpan.FromMinutes(minutes: 2);
    /// <summary>How old a supervisor's beat can be while it still shows its turn alive. A reader inside a sandbox can
    /// neither see nor open the supervisor's process, but it reads the summary the supervisor publishes on every beat.</summary>
    public static readonly TimeSpan HeartbeatFresh = (3 * AgentSupervisor.Heartbeat);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(seconds: 2);
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(seconds: 30);
    private readonly TimeProvider m_clock;
    private readonly IAgentLauncher m_launcher;
    private readonly AgentRelays m_relays;
    private readonly AgentStatistics m_statistics;
    private readonly AgentStatuses m_statuses;
    private readonly AgentTurns m_turns;

    /// <summary>Opens the operations on a store.</summary>
    /// <param name="store">The run store.</param>
    /// <param name="clock">The clock every time and wait runs on.</param>
    /// <param name="launcher">The turn launcher; by default this machine's detached supervisor launcher.</param>
    public AgentRuns(AgentRunStore store, TimeProvider clock, IAgentLauncher? launcher = null) {
        var changes = new AgentChanges(store: store);

        Store = store;
        m_clock = clock;
        m_turns = new AgentTurns(clock: clock, store: store);
        m_relays = new AgentRelays(changes: changes, startLeg: StartAsync, store: store, turns: m_turns);
        m_statuses = new AgentStatuses(relays: m_relays, store: store, turns: m_turns);
        m_statistics = new AgentStatistics(changes: changes, store: store, turns: m_turns);
        m_launcher = (launcher ?? new AgentLauncher(store: store, turns: m_turns));
    }

    /// <summary>Gets the store.</summary>
    public AgentRunStore Store { get; }

    /// <summary>Starts a run: records it, claims its first turn, writes its prompt and starts the supervisor that runs it.</summary>
    /// <param name="request">The run.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The run's status, or the refusal.</returns>
    public Task<AgentAnswer> StartAsync(AgentStartRequest request, CancellationToken cancellationToken = default) =>
        StartAsync(cancellationToken: cancellationToken, relay: null, request: request);
    /// <summary>Hands a run's work to another CLI as the next leg of a relay: once the run's latest turn has ended, a new run
    /// of <paramref name="request"/>'s CLI starts in the same worktree, on the same branch, with a baton made from the run
    /// store. A request made after the turn ends fires at once, whatever its outcome; one asked while the turn runs is
    /// settled by its supervisor. A held request can be replaced.</summary>
    /// <param name="id">The run to hand over.</param>
    /// <param name="request">The next leg.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The run's status (with its relay), or the refusal.</returns>
    public async Task<AgentAnswer> RelayAsync(string id, AgentRelayRequest request, CancellationToken cancellationToken = default) {
        if (Store.Run(id: id) is not { } source) { return AgentAnswer.Refuse(why: AgentRefusals.NoRun(id: id)); }
        if (AgentCli.Named(name: request.Cli) is not { } cli) { return AgentAnswer.Refuse(why: AgentRefusals.UnknownCli(name: request.Cli)); }
        if (Admit(cli: cli, id: request.Id) is { } refused) { return AgentAnswer.Refuse(why: refused); }
        if (await m_relays.RequestAsync(cancellationToken: cancellationToken, cli: cli, request: request, source: source).ConfigureAwait(continueOnCapturedContext: false) is { } why) {
            return AgentAnswer.Refuse(why: why);
        }
        return await AnswerAsync(cancellationToken: cancellationToken, run: source).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Settles the relay asked of a run once its latest turn has ended: starts the next leg, or holds the request
    /// with why. Called by the run's supervisor when its turn ends, by <see cref="StopAsync"/>, by a launch that failed, and
    /// by <see cref="RelayAsync"/>.</summary>
    /// <param name="id">The run whose relay to fire.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The next leg's answer, or <see langword="null"/> when no leg is due to start.</returns>
    public Task<AgentAnswer?> FireRelayAsync(string id, CancellationToken cancellationToken = default) => m_relays.FireAsync(cancellationToken: cancellationToken, id: id);
    /// <summary>Continues a run with another turn in the same CLI session.</summary>
    /// <param name="id">The run.</param>
    /// <param name="prompt">The turn's prompt.</param>
    /// <param name="timeoutMinutes">When the supervisor stops the turn, or <see langword="null"/> for never.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The run's status, or the refusal.</returns>
    public async Task<AgentAnswer> SendAsync(string id, string prompt, int? timeoutMinutes = null, CancellationToken cancellationToken = default) {
        if (Store.Run(id: id) is not { } run) { return AgentAnswer.Refuse(why: AgentRefusals.NoRun(id: id)); }
        if (string.IsNullOrWhiteSpace(value: prompt)) { return AgentAnswer.Refuse(why: AgentRefusals.EmptyPrompt); }
        var last = Store.LastTurn(id: id);

        if (last == 0) { return AgentAnswer.Refuse(why: AgentRefusals.NoTurn(id: id)); }
        if (m_turns.IsRunning(run: run)) { return AgentAnswer.Refuse(why: $"turn {last} of {id} is still running; wait for it or stop it first."); }
        var session = Enumerable.Range(start: 1, count: last).Select(selector: turn => m_turns.Reading(number: turn, run: run).Session).FirstOrDefault(predicate: static found => (found is not null));

        if (session is null) { return AgentAnswer.Refuse(why: $"{id} never reported a session to continue; start a new run instead."); }
        return await LaunchAsync(
            cancellationToken: cancellationToken,
            prompt: prompt,
            run: run,
            session: session,
            timeoutMinutes: timeoutMinutes,
            turn: (last + 1)
        ).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Stops a run's running turn: records it stopped, then ends its supervisor (whose job ends every process the
    /// agent started) and the agent's own tree. A queued relay holds as stopped.</summary>
    /// <param name="id">The run.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The run's status, or the refusal.</returns>
    public async Task<AgentAnswer> StopAsync(string id, CancellationToken cancellationToken = default) {
        if (Store.Run(id: id) is not { } run) { return AgentAnswer.Refuse(why: AgentRefusals.NoRun(id: id)); }
        var turn = Store.LastTurn(id: id);

        if (turn == 0) { return AgentAnswer.Refuse(why: AgentRefusals.NoTurn(id: id)); }
        if (m_turns.IsRunning(run: run)) {
            await EndAsync(
                cancellationToken: cancellationToken,
                detail: "stopped by puck agents stop",
                reason: AgentEndReason.Stopped,
                run: run,
                turn: turn
            ).ConfigureAwait(continueOnCapturedContext: false);
            // The end is recorded before the process records are read, and the supervisor reads the end after writing the
            // process record, so a stop racing the agent's start is seen by one of the two.
            if (Store.Supervisor(id: id, turn: turn) is { } supervisor) { AgentProcesses.Kill(processId: supervisor.ProcessId, startTicks: supervisor.StartTicks); }
            if (Store.Process(id: id, turn: turn) is { } agent) { AgentProcesses.Kill(processId: agent.ProcessId, startTicks: agent.StartTicks); }
            // The supervisor that would have settled a queued relay is gone: hold it here, so the caller can ask again.
            await m_relays.FireAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false);
        }
        return await AnswerAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Waits for a run's latest turn to end, or for <paramref name="timeout"/>, on the runs' clock.</summary>
    /// <param name="id">The run.</param>
    /// <param name="timeout">How long to wait; <see langword="null"/> waits until the turn ends.</param>
    /// <param name="cancellationToken">Ends the wait early; the status is still read.</param>
    /// <param name="progress">Told, every <paramref name="every"/> while the turn runs, a line of what the agent is doing;
    /// <see langword="null"/> for silence.</param>
    /// <param name="every">How often <paramref name="progress"/> is told; 30 seconds when <see langword="null"/>.</param>
    /// <returns>The run's status when the wait ended, or the refusal.</returns>
    public async Task<AgentAnswer> WaitAsync(string id, TimeSpan? timeout, CancellationToken cancellationToken = default, Action<string>? progress = null, TimeSpan? every = null) {
        if (Store.Run(id: id) is not { } run) { return AgentAnswer.Refuse(why: AgentRefusals.NoRun(id: id)); }
        if (Store.LastTurn(id: id) == 0) { return AgentAnswer.Refuse(why: AgentRefusals.NoTurn(id: id)); }
        using var bound = ((timeout is { } limit) ? new CancellationTokenSource(delay: limit, timeProvider: m_clock) : new CancellationTokenSource());
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(token1: bound.Token, token2: cancellationToken);
        var told = m_clock.GetUtcNow();

        while (m_turns.IsRunning(run: run) && !waiting.IsCancellationRequested) {
            try {
                await Task.Delay(cancellationToken: waiting.Token, delay: PollInterval, timeProvider: m_clock).ConfigureAwait(continueOnCapturedContext: false);
            } catch (OperationCanceledException) {
                // The bound or the caller ended the wait: the loop's condition sees it, and the status is read below.
            }
            if ((progress is not null) && ((m_clock.GetUtcNow() - told) >= (every ?? ProgressInterval))) {
                told = m_clock.GetUtcNow();
                progress(obj: AgentText.Progress(view: m_turns.Latest(run: run)));
            }
        }
        // An ended wait still reports where the turn is, so the status's Git calls are not the wait's to cancel.
        return await AnswerAsync(cancellationToken: CancellationToken.None, run: run).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Reads a run's full status: its record, its latest turn's state and what the agent last did, said and spent,
    /// the commits its worktree gained since it started, its relay and where its logs are.</summary>
    /// <param name="id">The run.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The status, or <see langword="null"/> when no run is named <paramref name="id"/>.</returns>
    public async Task<AgentStatus?> StatusAsync(string id, CancellationToken cancellationToken = default) =>
        ((Store.Run(id: id) is { } run) ? await m_statuses.FullAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false) : null);
    /// <summary>Reads every run's brief status, oldest first: no Git, relay or log paths, and the message clipped.</summary>
    /// <param name="running">Whether to list only runs whose latest turn is running.</param>
    /// <param name="cancellationToken">Ends the listing early.</param>
    /// <returns>The statuses.</returns>
    public IReadOnlyList<AgentStatus> List(bool running, CancellationToken cancellationToken = default) {
        List<AgentStatus> statuses = [];

        foreach (var run in Store.Runs()) {
            cancellationToken.ThrowIfCancellationRequested();
            var status = m_statuses.Brief(run: run);

            if (!running || (status.State == AgentRunState.Running)) { statuses.Add(item: status); }
        }
        return statuses;
    }
    /// <summary>Reports what the store's runs did, by CLI, model and effort (<see cref="AgentStatistics"/>).</summary>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The report.</returns>
    public Task<AgentStatsReport> StatsAsync(CancellationToken cancellationToken = default) => m_statistics.ReportAsync(cancellationToken: cancellationToken);
    /// <summary>Removes the runs whose latest turn ended at least <paramref name="age"/> ago. A relay's legs go together or
    /// not at all, so a chain with a leg still running, or one that ended more recently, is kept whole; a running run is
    /// never removed.</summary>
    /// <param name="age">How long ago a run must have ended.</param>
    /// <param name="dryRun">Whether to report what would be removed and remove nothing.</param>
    /// <param name="cancellationToken">Ends the pruning early; what was removed stays removed.</param>
    /// <returns>What was removed, what was kept running, and what could not be removed.</returns>
    public AgentPruneReport Prune(TimeSpan age, bool dryRun, CancellationToken cancellationToken = default) {
        var cutoff = (m_clock.GetUtcNow() - age);
        var runs = Store.Runs();
        var views = runs.ToDictionary(comparer: StringComparer.Ordinal, elementSelector: run => m_turns.Latest(run: run), keySelector: static run => run.Id);
        List<string> removed = [];
        List<string> failed = [];

        foreach (var chain in Chains(runs: runs)) {
            cancellationToken.ThrowIfCancellationRequested();
            if (!chain.All(predicate: run => (views[run.Id] is { State: not AgentRunState.Running } view) && (EndedUtc(view: view) <= cutoff))) { continue; }
            foreach (var run in chain) {
                if (dryRun) { removed.Add(item: run.Id); continue; }
                try {
                    Store.Remove(id: run.Id);
                    removed.Add(item: run.Id);
                } catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
                    failed.Add(item: $"{run.Id}: {exception.Message}");
                }
            }
        }
        return new AgentPruneReport(
            DryRun: dryRun,
            Failed: failed,
            Removed: removed,
            Running: [.. views.Values.Where(predicate: static view => (view.State == AgentRunState.Running)).Select(selector: static view => view.Run.Id)],
            Store: Store.Root
        );

        // A run ended when its latest turn's end was recorded; a lost one when its turn was launched.
        static DateTimeOffset EndedUtc(AgentTurnView view) => (view.End?.EndedUtc ?? view.Launch?.CreatedUtc ?? view.Run.CreatedUtc);
    }

    // A run's name and its CLI, judged before anything is recorded.
    private string? Admit(AgentCli cli, string? id) {
        if ((id is not null) && !AgentRunStore.IsValidId(id: id)) { return AgentRefusals.InvalidId(id: id); }
        return (m_launcher.Installed(cli: cli) ? null : AgentRefusals.NotInstalled(cli: cli));
    }
    // A run, or the next leg of a relay, whose own part of the plan is written before its first turn launches: even a turn
    // that ends before its launcher returns must find it.
    private async Task<AgentAnswer> StartAsync(AgentStartRequest request, AgentRelayRecord? relay, CancellationToken cancellationToken) {
        if (AgentCli.Named(name: request.Cli) is not { } cli) { return AgentAnswer.Refuse(why: AgentRefusals.UnknownCli(name: request.Cli)); }
        if (!Directory.Exists(path: request.Worktree)) { return AgentAnswer.Refuse(why: $"the worktree {request.Worktree} does not exist."); }
        if (string.IsNullOrWhiteSpace(value: request.Prompt)) { return AgentAnswer.Refuse(why: AgentRefusals.EmptyPrompt); }
        if (Admit(cli: cli, id: request.Id) is { } refused) { return AgentAnswer.Refuse(why: refused); }
        var worktree = Path.GetFullPath(path: request.Worktree);
        // What the run asks for: as given, and what it leaves unset from the repository's defaults.
        var asked = await AgentDefaults.ResolveAsync(
            cancellationToken: cancellationToken,
            cli: cli,
            effort: request.Effort,
            model: request.Model,
            worktree: worktree
        ).ConfigureAwait(continueOnCapturedContext: false);

        if (asked.Refusal is { } unresolved) { return AgentAnswer.Refuse(why: unresolved); }
        var now = m_clock.GetUtcNow();
        var id = (request.Id ?? string.Create(provider: CultureInfo.InvariantCulture, handler: $"{cli.Name}-{now:yyyyMMdd-HHmmss}"));
        var run = new AgentRunRecord(
            BaseCommit: await AgentGit.HeadAsync(cancellationToken: cancellationToken, worktree: worktree).ConfigureAwait(continueOnCapturedContext: false),
            Cli: cli,
            CreatedUtc: now,
            Defaulted: asked.Defaulted,
            Effort: asked.Effort,
            Extra: (request.Extra ?? []),
            Id: id,
            Machine: Environment.MachineName,
            Model: asked.Model,
            RelayOf: request.RelayOf,
            Worktree: worktree
        );

        for (var suffix = 2; !Store.TryCreate(run: run); suffix++) {
            if (request.Id is not null) { return AgentAnswer.Refuse(why: $"a run named {request.Id} already exists; name another or continue it with send."); }
            run = run with { Id = string.Create(provider: CultureInfo.InvariantCulture, handler: $"{id}-{suffix}") };
        }
        if (relay is not null) { m_relays.QueueFollowingLeg(relay: relay); }
        return await LaunchAsync(
            cancellationToken: cancellationToken,
            prompt: request.Prompt,
            run: run,
            session: null,
            timeoutMinutes: request.TimeoutMinutes,
            turn: 1
        ).ConfigureAwait(continueOnCapturedContext: false);
    }
    // Claims a turn, writes its prompt and starts its detached supervisor. A supervisor that does not start ends the turn
    // as not started, and the relay queued on the run, which no supervisor will settle, is settled here.
    private async Task<AgentAnswer> LaunchAsync(AgentRunRecord run, int turn, string prompt, string? session, int? timeoutMinutes, CancellationToken cancellationToken) {
        if (!Store.TryClaimTurn(id: run.Id, turn: new AgentTurnRecord(CreatedUtc: m_clock.GetUtcNow(), Session: session, TimeoutMinutes: timeoutMinutes, Turn: turn)) ||
            !Store.TryWritePrompt(id: run.Id, prompt: prompt, turn: turn)) {
            return AgentAnswer.Refuse(why: $"turn {turn} of {run.Id} was launched by someone else at the same time.");
        }
        try {
            await m_launcher.LaunchAsync(run: run, turn: turn).ConfigureAwait(continueOnCapturedContext: false);
        } catch (Exception exception) when (exception is Win32Exception or IOException or UnauthorizedAccessException) {
            var why = $"the supervisor did not start: {exception.Message}";

            await EndAsync(cancellationToken: cancellationToken, detail: why, reason: AgentEndReason.NotStarted, run: run, turn: turn).ConfigureAwait(continueOnCapturedContext: false);
            await m_relays.FireAsync(cancellationToken: cancellationToken, id: run.Id).ConfigureAwait(continueOnCapturedContext: false);
            return AgentAnswer.Refuse(why: why);
        }
        return await AnswerAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);
    }
    // Records how a turn ended, with the commit its worktree is on, unless its supervisor recorded it first.
    private async Task EndAsync(AgentRunRecord run, int turn, AgentEndReason reason, string detail, CancellationToken cancellationToken) {
        var head = await AgentGit.HeadAsync(cancellationToken: cancellationToken, worktree: run.Worktree).ConfigureAwait(continueOnCapturedContext: false);

        Store.TryWriteEnd(end: new AgentEndRecord(Detail: detail, EndCommit: head, EndedUtc: m_clock.GetUtcNow(), ExitCode: null, Reason: reason), id: run.Id, turn: turn);
    }
    private async Task<AgentAnswer> AnswerAsync(AgentRunRecord run, CancellationToken cancellationToken) =>
        AgentAnswer.Of(status: await m_statuses.FullAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false));
    // The store's runs grouped by relay: each run with every run it took the work over from or handed it to.
    private static IEnumerable<IReadOnlyList<AgentRunRecord>> Chains(IReadOnlyList<AgentRunRecord> runs) {
        var byId = runs.ToDictionary(comparer: StringComparer.Ordinal, keySelector: static run => run.Id);
        var roots = new Dictionary<string, string>(comparer: StringComparer.Ordinal);

        string Root(string id) {
            var root = id;

            while (roots.TryGetValue(key: root, value: out var parent) && (parent != root)) { root = parent; }
            return (roots[id] = root);
        }
        foreach (var run in runs) {
            roots.TryAdd(key: run.Id, value: run.Id);
            if ((run.RelayOf is { } previous) && byId.ContainsKey(key: previous)) {
                roots.TryAdd(key: previous, value: previous);
                roots[Root(id: run.Id)] = Root(id: previous);
            }
        }
        return runs.GroupBy(keySelector: run => Root(id: run.Id), comparer: StringComparer.Ordinal).Select(selector: static chain => (IReadOnlyList<AgentRunRecord>)[.. chain]);
    }

}
