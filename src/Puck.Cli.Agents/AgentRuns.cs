using System.ComponentModel;
using System.Globalization;

using Puck.Abstractions;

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
/// <param name="Constraints">Replaceable instructions shared by the chain.</param>
/// <param name="Obligations">Stable evidence ids.</param>
public sealed record AgentStartRequest(string Cli, string Worktree, string Prompt, string? Model = null, string? Effort = null, string? Id = null,
    int? TimeoutMinutes = null, IReadOnlyList<string>? Extra = null, string? Constraints = null, IReadOnlyList<string>? Obligations = null);
/// <summary>
/// The operations on agent runs that <c>puck agents</c> and the Operator's <c>puck_agent_*</c> tools share: start a run,
/// read its status, wait for its turn to end, continue it, relay it, stop it, list, report and prune runs. A run's state
/// is only what its store records and its processes show, so any process (another agent, another session, the CLI after
/// the MCP adapter that started the run has gone) reads and drives it the same way.
/// </summary>
public sealed class AgentRuns {
    /// <summary>How long a launch can take, from its turn's claim to its supervisor recorded, while the turn still reads
    /// running.</summary>
    public static readonly TimeSpan LaunchGrace = TimeSpan.FromMinutes(minutes: 2);
    /// <summary>How old a supervisor's beat can be while it still shows its turn alive. A reader inside a sandbox can
    /// neither see nor open the supervisor's process, but it reads the summary the supervisor publishes on every beat.</summary>
    public static readonly TimeSpan HeartbeatFresh = (3 * AgentSupervisor.Heartbeat);
    /// <summary>How long <see cref="NextLegAsync"/> gives a relay's next leg to launch once the leg before it has ended:
    /// its launch resolves the repository's defaults, which can list the CLI's models, before it claims the first turn.</summary>
    public static readonly TimeSpan NextLegLaunch = TimeSpan.FromMinutes(minutes: 2);

    /// <summary>How many runs that are not running <see cref="Overview"/> lists: the last day or two of a busy store, at a
    /// couple of hundred characters each.</summary>
    public const int RecentRuns = 8;

    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(seconds: 2);
    private static readonly TimeSpan ProgressInterval = TimeSpan.FromSeconds(seconds: 30);

    private readonly AgentChanges m_changes;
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
        Store = store;
        m_changes = new AgentChanges(store: store);
        m_clock = clock;
        m_turns = new AgentTurns(clock: clock, store: store);
        m_relays = new AgentRelays(changes: m_changes, startLeg: StartAsync, store: store, turns: m_turns);
        m_statuses = new AgentStatuses(relays: m_relays, store: store, turns: m_turns);
        m_statistics = new AgentStatistics(changes: m_changes, store: store, turns: m_turns);
        m_launcher = (launcher ?? new AgentLauncher(clock: clock, store: store));
    }

    /// <summary>Gets the store.</summary>
    public AgentRunStore Store { get; }

    /// <summary>Checks what a start request can settle before creating a worktree: CLI, prompt and run name.</summary>
    /// <param name="cli">The CLI's name or alias.</param>
    /// <param name="prompt">The first turn's prompt.</param>
    /// <param name="id">The run's name, or <see langword="null"/> to name it at start.</param>
    /// <returns>Why the request is refused, or <see langword="null"/> when it passes upfront checks.</returns>
    public string? ValidateStart(string cli, string prompt, string? id = null) {
        if (AgentCli.Named(name: cli) is not { } resolved) { return AgentRefusals.UnknownCli(name: cli); }
        if (string.IsNullOrWhiteSpace(value: prompt)) { return AgentRefusals.EmptyPrompt; }
        if (Admit(cli: resolved, id: id) is { } refused) { return refused; }
        if ((id is not null) && Store.Exists(id: id)) { return $"a run named {id} already exists; name another or continue it with send."; }
        return null;
    }
    /// <summary>Starts a run: records it, claims its first turn, writes its prompt and starts the supervisor that runs it.</summary>
    /// <param name="request">The run.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The run's status, or the refusal.</returns>
    public async Task<AgentAnswer> StartAsync(AgentStartRequest request, CancellationToken cancellationToken = default) {
        try {
            return await StartAsync(cancellationToken: cancellationToken, handoff: null, request: request).ConfigureAwait(continueOnCapturedContext: false);
        } catch (AgentStoreFormatException error) {
            return AgentAnswer.Refuse(why: error.Message);
        }
    }
    /// <summary>Hands a run's work to another CLI as the next leg of a relay: once the run's latest turn has ended, a new run
    /// of <paramref name="request"/>'s CLI starts in the same worktree, on the same branch, with a baton made from the run
    /// store. A request made after the turn ends fires at once, whatever its outcome; one asked while the turn runs is
    /// settled by its supervisor. A held request can be replaced.</summary>
    /// <param name="id">The run to hand over.</param>
    /// <param name="request">The next leg.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The run's status (with its relay), or the refusal.</returns>
    public async Task<AgentAnswer> RelayAsync(string id, AgentRelayRequest request, CancellationToken cancellationToken = default) {
        try {
            using var hold = await HoldRunAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false);

            if ((hold is null) || (Store.Run(id: id) is not { } source)) { return AgentAnswer.Refuse(why: AgentRefusals.NoRun(id: id)); }
            if (AgentCli.Named(name: request.Cli) is not { } cli) { return AgentAnswer.Refuse(why: AgentRefusals.UnknownCli(name: request.Cli)); }
            if (Admit(cli: cli, id: request.Id) is { } refused) { return AgentAnswer.Refuse(why: refused); }
            using var chain = await m_relays.HoldAsync(cancellationToken: cancellationToken, run: source).ConfigureAwait(continueOnCapturedContext: false);

            if (await m_relays.RequestAsync(cancellationToken: cancellationToken, cli: cli, request: request, source: source).ConfigureAwait(continueOnCapturedContext: false) is { } why) {
                return AgentAnswer.Refuse(why: why);
            }
            return await AnswerAsync(cancellationToken: cancellationToken, run: source).ConfigureAwait(continueOnCapturedContext: false);
        } catch (AgentStoreFormatException error) {
            return AgentAnswer.Refuse(why: error.Message);
        }
    }
    /// <summary>Settles a run whose latest turn has ended: keeps what the run's commits changed through the commit the turn
    /// ended on, while its worktree and branch can still say, so removing them later erases nothing; then starts the next
    /// leg of the relay asked of the run, or holds the request with why. While the turn runs, the request waits. Called by
    /// the run's supervisor once it has recorded the end; <see cref="StopAsync"/>, a launch that failed and
    /// <see cref="RelayAsync"/> settle in its place.</summary>
    /// <param name="id">The run.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The next leg's answer, or <see langword="null"/> when no leg is due to start.</returns>
    public async Task<AgentAnswer?> SettleAsync(string id, CancellationToken cancellationToken = default) {
        using var hold = await Store.HoldAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

        if (Store.Run(id: id) is not { } run) { return null; }
        using var chain = await m_relays.HoldAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);

        return await SettleHeldAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);
    }
    /// <summary>Waits for the leg a run's relay starts once the run's turn has ended: until that leg's first turn is claimed,
    /// the request is held, or <see cref="NextLegLaunch"/> passes on the runs' clock.</summary>
    /// <param name="id">The run whose next leg to wait for.</param>
    /// <param name="cancellationToken">Ends the wait early.</param>
    /// <returns>The next leg's full status, or <see langword="null"/> when no leg started: none was asked, the request was
    /// held, or the leg did not launch in time.</returns>
    public async Task<AgentStatus?> NextLegAsync(string id, CancellationToken cancellationToken = default) {
        if (Store.Run(id: id) is not { } source) { return null; }
        var deadline = (m_clock.GetUtcNow() + NextLegLaunch);

        while (true) {
            if (Store.Relay(id: id) is not { } relay) { return null; }
            if ((AgentRelays.Successor(store: Store, id: source.Id, relay: relay) is { } next) && (Store.LastTurn(id: next.Id) > 0)) {
                return await m_statuses.FullAsync(cancellationToken: cancellationToken, run: next).ConfigureAwait(continueOnCapturedContext: false);
            }
            if ((Store.RelayHold(id: id) is not null) || (m_clock.GetUtcNow() >= deadline)) { return null; }
            await Task.Delay(cancellationToken: cancellationToken, delay: PollInterval, timeProvider: m_clock).ConfigureAwait(continueOnCapturedContext: false);
        }
    }
    /// <summary>Continues a run with another turn in the same CLI session.</summary>
    /// <param name="id">The run.</param>
    /// <param name="prompt">The turn's prompt.</param>
    /// <param name="timeoutMinutes">When the supervisor stops the turn, or <see langword="null"/> for never.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The run's status, or the refusal.</returns>
    /// <param name="goal">An optional replacement goal.</param>
    /// <param name="constraints">An optional replacement for current constraints.</param>
    public async Task<AgentAnswer> SendAsync(string id, string prompt, int? timeoutMinutes = null, CancellationToken cancellationToken = default, string? goal = null, string? constraints = null) {
        try {
            using var hold = await HoldRunAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false);

            if ((hold is null) || (Store.Run(id: id) is not { } run)) { return AgentAnswer.Refuse(why: AgentRefusals.NoRun(id: id)); }
            if (string.IsNullOrWhiteSpace(value: prompt)) { return AgentAnswer.Refuse(why: AgentRefusals.EmptyPrompt); }
            using var chain = await m_relays.HoldAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);
            var last = Store.LastTurn(id: id);

            if (last == 0) { return AgentAnswer.Refuse(why: AgentRefusals.NoTurn(id: id)); }
            if ((goal is not null) && string.IsNullOrWhiteSpace(value: goal)) { return AgentAnswer.Refuse(why: "the corrected goal is empty."); }
            var mission = AgentMission.Read(store: Store, run: run);
            var updated = mission with { Goal = (goal ?? mission.Goal), Constraints = (constraints ?? mission.Constraints) };

            if (m_turns.IsRunning(run: run)) {
                if (updated != mission) { updated.Save(store: Store, run: run); }
                new AgentMail(store: Store, id: run.Id, turn: last).Enqueue(text: prompt);
                var status = await m_statuses.FullAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);
                var mode = ((run.Cli == AgentCli.Antigravity) ? "queued for the next turn when this one ends" : "queued for live delivery, otherwise the next turn");

                return AgentAnswer.Of(status: status with { Activity = mode });
            }
            if (!Directory.Exists(path: run.Worktree)) { return AgentAnswer.Refuse(why: AgentRefusals.MissingWorktree(path: run.Worktree)); }
            var session = Enumerable.Range(count: last, start: 1).Select(selector: turn => m_turns.Reading(number: turn, run: run).Session).FirstOrDefault(predicate: static found => (found is not null));

            if (session is null) { return AgentAnswer.Refuse(why: $"{id} never reported a session to continue; start a new run instead."); }
            // The end can already be visible while the supervisor is still on its way here. Never let a new
            // claim replace the turn whose changes and relay decision are due.
            await SettleHeldAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);
            if (m_relays.Conflict(run: run) is { } why) { return AgentAnswer.Refuse(why: why); }
            if (updated != mission) { updated.Save(store: Store, run: run); }
            if ((Store.RelayHold(id: id)?.Reason == AgentHoldReason.Stopped) && (Store.Relay(id: id) is { } plan)) {
                Store.ReplaceHeldRelay(id: id, relay: plan with { RequestedUtc = m_clock.GetUtcNow(), AfterEnd = false });
            }
            // Messages queued for the last turn that it never took (it stopped or failed) open this one.
            string[] carried = [.. new AgentMail(store: Store, id: id, turn: last).Waiting().Select(selector: static entry => entry.Text), prompt];

            return await LaunchAsync(
                cancellationToken: cancellationToken,
                prompt: string.Join(separator: "\n\n", values: carried),
                run: run,
                session: session,
                timeoutMinutes: timeoutMinutes,
                turn: (last + 1)
            ).ConfigureAwait(continueOnCapturedContext: false);
        } catch (AgentStoreFormatException error) {
            return AgentAnswer.Refuse(why: error.Message);
        }
    }
    /// <summary>Stops a run's running turn: records it stopped, then ends its supervisor (whose job ends every process the
    /// agent started) and the agent's own tree. A queued relay holds as stopped.</summary>
    /// <param name="id">The run.</param>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The run's status, or the refusal.</returns>
    public async Task<AgentAnswer> StopAsync(string id, CancellationToken cancellationToken = default) {
        try {
            using var hold = await HoldRunAsync(cancellationToken: cancellationToken, id: id).ConfigureAwait(continueOnCapturedContext: false);

            if ((hold is null) || (Store.Run(id: id) is not { } run)) { return AgentAnswer.Refuse(why: AgentRefusals.NoRun(id: id)); }
            using var chain = await m_relays.HoldAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);
            var turn = Store.LastTurn(id: id);

            if (turn == 0) { return AgentAnswer.Refuse(why: AgentRefusals.NoTurn(id: id)); }
            if (m_turns.IsRunning(run: run) && await TryEndAsync(
                    cancellationToken: cancellationToken,
                    detail: "stopped by puck agents stop",
                    reason: AgentEndReason.Stopped,
                    run: run,
                    turn: turn
                ).ConfigureAwait(continueOnCapturedContext: false)) {
                // The end is recorded before the process records are read, and the supervisor reads the end after writing the
                // process record, so a stop racing the agent's start is seen by one of the two.
                if (OperatingSystem.IsWindows() && (run.Machine == Environment.MachineName) && (Store.Supervisor(id: id, turn: turn) is { } supervisor)) { RecordedProcess.Kill(processId: supervisor.ProcessId, startTicks: supervisor.StartTicks); }
                if ((run.Machine == Environment.MachineName) && (Store.Process(id: id, turn: turn) is { } agent)) { RecordedProcess.Kill(processId: agent.ProcessId, startTicks: agent.StartTicks); }
                // The supervisor that would have settled the turn is gone: a queued relay holds here, so the caller can ask again.
                await SettleHeldAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);
            }
            return await AnswerAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);
        } catch (AgentStoreFormatException error) {
            return AgentAnswer.Refuse(why: error.Message);
        }
    }
    /// <summary>Follows the whole relay from any leg until it needs its caller or the optional wait expires.</summary>
    public Task<AgentRelayResult> WaitRelayAsync(string id, TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        new AgentRelayWait(store: Store.ForWait(), clock: m_clock).WaitAsync(cancellationToken: cancellationToken, id: id, timeout: timeout);
    /// <summary>Waits for a run's latest turn to end, or for <paramref name="timeout"/>, on the runs' clock.</summary>
    /// <param name="id">The run.</param>
    /// <param name="timeout">How long to wait; <see langword="null"/> waits until the turn ends.</param>
    /// <param name="cancellationToken">Ends the wait early; the status is still read.</param>
    /// <param name="progress">Told, every <paramref name="every"/> while the turn runs, a line of what the agent is doing;
    /// <see langword="null"/> for silence.</param>
    /// <param name="every">How often <paramref name="progress"/> is told; 30 seconds when <see langword="null"/>.</param>
    /// <returns>The run's status when the wait ended, or the refusal.</returns>
    public async Task<AgentAnswer> WaitAsync(string id, TimeSpan? timeout, CancellationToken cancellationToken = default, Action<string>? progress = null, TimeSpan? every = null) {
        try {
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
        } catch (AgentStoreFormatException error) {
            return AgentAnswer.Refuse(why: error.Message);
        }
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
            // An ended run is passed over from its end record alone, its stream unread; one that ends while it is read is
            // passed over by its status.
            if (running && !m_turns.IsRunning(run: run)) { continue; }
            var status = m_statuses.Brief(run: run);

            if (!running || (status.State == AgentRunState.Running)) { statuses.Add(item: status); }
        }
        return statuses;
    }
    /// <summary>Reads a page of ended runs, newest first, and on the first page every running run. Only the runs it lists
    /// have their streams read.</summary>
    /// <param name="before">A run id: list the runs older than it; <see langword="null"/> lists the newest.</param>
    /// <param name="cancellationToken">Ends the listing early.</param>
    /// <returns>The runs.</returns>
    public AgentProbeRuns Overview(string? before = null, CancellationToken cancellationToken = default) {
        var all = Store.Runs();
        List<AgentRunBrief>? running = ((before is null) ? [] : null);

        bool Ended(AgentRunRecord run) {
            cancellationToken.ThrowIfCancellationRequested();
            if (!m_turns.IsRunning(run: run)) { return true; }
            if (running is null) { return false; }
            // A run that ends while it is read is listed with the rest.
            if (m_statuses.Brief(run: run) is not { State: AgentRunState.Running } status) { return true; }
            running.Add(item: AgentRunBrief.Of(status: status));
            return false;
        }
        var page = AgentPage<AgentRunRecord>.Of(admits: Ended, all: all, before: before, count: RecentRuns, id: static run => run.Id);

        return new AgentProbeRuns(
            Before: page.Before,
            Older: page.Older,
            Recent: [.. page.Items.Select(selector: run => AgentRunBrief.Of(status: m_statuses.Brief(run: run)))],
            Running: running,
            Store: PuckPaths.Slashed(path: Store.Root)
        );
    }
    /// <summary>Reports what the store's runs did, by CLI, model and effort (<see cref="AgentStatistics"/>).</summary>
    /// <param name="cancellationToken">Cancels the git calls.</param>
    /// <returns>The report.</returns>
    public Task<AgentStatsReport> StatsAsync(CancellationToken cancellationToken = default) => m_statistics.ReportAsync(cancellationToken: cancellationToken);
    /// <summary>Removes runs whose latest turn ended at least <paramref name="age"/> ago. A relay qualifies only when
    /// every leg qualifies. If the store is busy, nothing is removed.</summary>
    /// <param name="age">How long ago a run must have ended.</param>
    /// <param name="dryRun">Whether to report what would be removed and remove nothing.</param>
    /// <param name="cancellationToken">Ends the pruning early; what was removed stays removed.</param>
    /// <returns>What was removed, what was kept running, and what could not be removed.</returns>
    public AgentPruneReport Prune(TimeSpan age, bool dryRun, CancellationToken cancellationToken = default) =>
        new AgentPruning(store: Store, turns: m_turns).Prune(age: age, cancellationToken: cancellationToken, dryRun: dryRun);

    // Check before taking the hold so a missing id never creates a store. Read the run itself under the hold.
    private Task<FileStream?> HoldRunAsync(string id, CancellationToken cancellationToken) =>
        ((AgentRunStore.IsValidId(id: id) && Directory.Exists(path: Store.RunDirectory(id: id)))
            ? Store.HoldAsync(cancellationToken: cancellationToken)
            : Task.FromResult<FileStream?>(result: null));
    // Resolve the caller against live CLI identities, never by branch or recycled PID.
    private string? Owner() {
        foreach (var candidate in Store.Runs().Reverse()) {
            if ((candidate.Machine != Environment.MachineName) || !m_turns.IsRunning(run: candidate)) { continue; }
            if ((Store.Process(id: candidate.Id, turn: Store.LastTurn(id: candidate.Id)) is { } process) &&
                Puck.Hosting.ProcessInspection.IsSelfOrAncestor(pid: process.ProcessId, ticks: process.StartTicks)) { return candidate.Id; }
        }
        return null;
    }
    // A run's name and its CLI, judged before anything is recorded.
    private string? Admit(AgentCli cli, string? id) {
        if ((id is not null) && !AgentRunStore.IsValidId(id: id)) { return AgentRefusals.InvalidId(id: id); }
        return (m_launcher.Installed(cli: cli) ? null : AgentRefusals.NotInstalled(cli: cli));
    }
    // A run, or the next leg of a relay, whose own part of the plan is written before its first turn launches: even a turn
    // that ends before its launcher returns must find it.
    private async Task<AgentAnswer> StartAsync(AgentStartRequest request, AgentHandoff? handoff, CancellationToken cancellationToken) {
        if (AgentCli.Named(name: request.Cli) is not { } cli) { return AgentAnswer.Refuse(why: AgentRefusals.UnknownCli(name: request.Cli)); }
        if (!Directory.Exists(path: request.Worktree)) { return AgentAnswer.Refuse(why: AgentRefusals.MissingWorktree(path: request.Worktree)); }
        if (string.IsNullOrWhiteSpace(value: request.Prompt)) { return AgentAnswer.Refuse(why: AgentRefusals.EmptyPrompt); }
        if (Admit(cli: cli, id: request.Id) is { } refused) { return AgentAnswer.Refuse(why: refused); }
        if ((request.Obligations is { Count: > 0 } ids) && (ids.Any(predicate: static id => !AgentRunStore.IsValidId(id: id)) ||
            (ids.Distinct(comparer: StringComparer.Ordinal).Count() != ids.Count))) {
            return AgentAnswer.Refuse(why: "obligations need distinct ids using the run id syntax.");
        }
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
            Owner: ((handoff is null) ? Owner() : Store.Run(id: handoff.Source)?.Owner),
            RelayOf: handoff?.Source,
            Worktree: worktree
        );

        using var hold = await Store.HoldAsync(cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

        for (var suffix = 2; !Store.TryCreate(run: run); suffix++) {
            if (request.Id is not null) { return AgentAnswer.Refuse(why: $"a run named {request.Id} already exists; name another or continue it with send."); }
            run = run with { Id = string.Create(provider: CultureInfo.InvariantCulture, handler: $"{id}-{suffix}") };
        }
        // A hand-off already holds the chain through the new leg's launch. A standalone run begins its own.
        using var chain = ((handoff is null)
            ? await m_relays.HoldAsync(cancellationToken: CancellationToken.None, run: run).ConfigureAwait(continueOnCapturedContext: false)
            : null);

        if (handoff is not null) { m_relays.QueueFollowingLeg(relay: handoff.Relay); } else {
            new AgentMission(Goal: request.Prompt, Constraints: request.Constraints, Obligations: ((request.Obligations is { Count: > 0 }) ? request.Obligations : ["goal"])).Save(store: Store, run: run);
        }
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
    private async Task<AgentAnswer> LaunchAsync(AgentRunRecord run, int turn, string prompt, string? session, int? timeoutMinutes, CancellationToken cancellationToken, int attempt = 1, AgentEndRecord? previous = null) {
        var message = (((turn == 1) && (run.RelayOf is null)) ? null : prompt);
        var input = AgentMission.Read(store: Store, run: run).Compose(message: message, run: run, seen: ((session is null) ? null : AgentMission.Seen(id: run.Id, store: Store, through: (turn - 1))));

        if (!Store.TryClaimTurn(id: run.Id, turn: new AgentTurnRecord(Attempt: attempt, CreatedUtc: m_clock.GetUtcNow(), Session: session, TimeoutMinutes: timeoutMinutes, Turn: turn)) ||
            !Store.TryWritePrompt(id: run.Id, prompt: input, turn: turn)) {
            return AgentAnswer.Refuse(why: $"turn {turn} of {run.Id} was launched by someone else at the same time.");
        }
        if (previous is not null) { Store.TryWriteEnd(id: run.Id, turn: (turn - 1), end: previous); }
        try {
            await m_launcher.LaunchAsync(run: run, turn: turn).ConfigureAwait(continueOnCapturedContext: false);
        } catch (Exception exception) when ((exception is Win32Exception or IOException or UnauthorizedAccessException)) {
            if (!Store.TryOwnLaunch(id: run.Id, turn: turn, supervisor: false)) {
                return await AnswerAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);
            }
            var why = $"the supervisor did not start: {exception.Message}";

            await TryEndAsync(cancellationToken: cancellationToken, detail: why, reason: AgentEndReason.NotStarted, run: run, turn: turn).ConfigureAwait(continueOnCapturedContext: false);
            await SettleHeldAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);
            return AgentAnswer.Refuse(why: why);
        }
        return await AnswerAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);
    }

    // The end, inbox and next claim share one decision with send/stop. Publish a retry's claim
    // before the previous end so a waiter never observes a transient successful finish.
    internal async Task<AgentAnswer?> CompleteAsync(string id, int turn, AgentEndRecord end) {
        var run = Store.Run(id: id)!;
        using var chain = await m_relays.HoldAsync(run: run, cancellationToken: CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);

        if ((turn != Store.LastTurn(id: id)) || (Store.End(id: id, turn: turn) is not null)) { return null; }
        var launch = Store.Turn(id: id, turn: turn)!;
        var reading = m_turns.Reading(number: turn, run: run);
        var retry = (end.Reason == AgentEndReason.ChecksFailed);
        var mail = new AgentMail(store: Store, id: id, turn: turn).Waiting().Select(selector: static entry => entry.Text).ToList();

        if (((reading.Session ?? launch.Session) is { } session) && ((retry && (launch.Attempt < 3)) ||
            ((mail.Count > 0) && (end.Reason == AgentEndReason.Exited) && (end.ExitCode == 0) && reading.Succeeded))) {
            if (retry) { mail.Add(item: $"Checks failed on attempt {launch.Attempt} of 3. Correct the failure and finish.\n{end.Detail}"); }
            return await LaunchAsync(run: run, turn: (turn + 1), prompt: string.Join(separator: "\n\n", values: mail), session: session,
                timeoutMinutes: launch.TimeoutMinutes, cancellationToken: CancellationToken.None, previous: end, attempt: (retry ? (launch.Attempt + 1) : 1)).ConfigureAwait(continueOnCapturedContext: false);
        }
        if (retry) { end = end with { Detail = $"Gave up on checks after {launch.Attempt} attempt(s){((launch.Attempt < 3) ? " (no session to resume)" : "")}. {end.Detail}" }; }
        Store.TryWriteEnd(end: end, id: id, turn: turn);
        return await SettleHeldAsync(run: run, cancellationToken: CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);
    }

    // What follows a turn's end, whoever recorded it, under the store's hold. A turn's changes are facts of the turn: kept
    // now, while its worktree and branch still answer, so that neither removing the worktree nor deleting its branch and
    // collecting its commits loses them.
    private async Task<AgentAnswer?> SettleHeldAsync(AgentRunRecord run, CancellationToken cancellationToken) {
        if ((Store.LastTurn(id: run.Id) is > 0 and var turn) && (Store.End(id: run.Id, turn: turn) is { EndCommit: { } ended })) {
            await m_changes.OfAsync(cancellationToken: cancellationToken, run: run, until: ended).ConfigureAwait(continueOnCapturedContext: false);
        }
        return await m_relays.FireAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false);
    }
    // Records how a turn ended, with the commit its worktree is on, unless its supervisor recorded it first.
    private async Task<bool> TryEndAsync(AgentRunRecord run, int turn, AgentEndReason reason, string detail, CancellationToken cancellationToken) {
        var head = await AgentGit.HeadAsync(cancellationToken: cancellationToken, worktree: run.Worktree).ConfigureAwait(continueOnCapturedContext: false);

        return Store.TryWriteEnd(end: new AgentEndRecord(Detail: detail, EndCommit: head, EndedUtc: m_clock.GetUtcNow(), ExitCode: null, Reason: reason), id: run.Id, turn: turn);
    }
    private async Task<AgentAnswer> AnswerAsync(AgentRunRecord run, CancellationToken cancellationToken) =>
        AgentAnswer.Of(status: await m_statuses.FullAsync(cancellationToken: cancellationToken, run: run).ConfigureAwait(continueOnCapturedContext: false));
}
