namespace Puck.Cli.Agents;

/// <summary>One turn of a run as its records and processes show it now.</summary>
/// <param name="Run">The run.</param>
/// <param name="Number">The turn's number; 0 while the run's first is being launched.</param>
/// <param name="Launch">The turn's claim, or <see langword="null"/> for turn 0.</param>
/// <param name="Supervisor">The turn's supervisor, once its launch recorded one.</param>
/// <param name="End">How the turn ended, or <see langword="null"/> while it has not.</param>
/// <param name="State">The turn's state.</param>
/// <param name="Reading">What its event stream says.</param>
/// <param name="BeatUtc">When the supervisor last reported in, if it did.</param>
/// <param name="LastEventUtc">When its supervisor saw the stream's latest line, or <see langword="null"/> before the first.</param>
/// <param name="Error">Why the turn did not succeed, as far as its records tell, or <see langword="null"/>.</param>
/// <param name="Refusal">What the provider said when it refused the turn for its account, for an exhausted turn.</param>
internal sealed record AgentTurnView(AgentRunRecord Run, int Number, AgentTurnRecord? Launch, AgentSupervisorRecord? Supervisor, AgentEndRecord? End,
    AgentRunState State, AgentTurnReading Reading, DateTimeOffset? BeatUtc, DateTimeOffset? LastEventUtc, string? Error, string? Refusal);
/// <summary>
/// Derives the state of a run's turns from the store and the processes it names, on one clock. A turn with no end record is
/// running while something shows it alive (a fresh heartbeat in its supervisor's summary, its supervisor or agent process,
/// or a launch still within its grace) and lost once nothing does. An ended turn is what its end record says: stopped,
/// timed out, never started (failed), or exited, which succeeded only when the CLI's own end-of-turn event reported
/// success, is exhausted when the provider refused the account, and failed otherwise.
/// </summary>
/// <param name="store">The run store.</param>
/// <param name="clock">The clock every age is measured on.</param>
internal sealed class AgentTurns(AgentRunStore store, TimeProvider clock) {
    /// <summary>Gets the clock.</summary>
    public TimeProvider Clock => clock;

    /// <summary>Whether a run's latest turn is running, without reading its stream.</summary>
    public bool IsRunning(AgentRunRecord run) {
        var number = store.LastTurn(id: run.Id);

        if (number == 0) { return IsLive(launch: null, number: 0, run: run); }
        // Read the turn claim first so an unsupported turn format always refuses before any liveness check.
        var launch = store.Turn(id: run.Id, turn: number);

        return ((store.End(id: run.Id, turn: number) is null) && IsLive(launch: launch, number: number, run: run));
    }
    // Stop publishes the end first. Until cleanup finishes, a new writer or a prune could race the old
    // agent. A beat can outlive the process by 90 seconds, so only direct evidence of life counts here.
    public bool HasWriter(string id, int number) {
        if (number > 0) { _ = store.Turn(id: id, turn: number); }
        return (store.HasSupervisorWriter(id: id, turn: number) ||
            ((store.Process(id: id, turn: number) is { } agent) && RecordedProcess.IsAlive(processId: agent.ProcessId, startTicks: agent.StartTicks)) ||
            ((store.Supervisor(id: id, turn: number) is { } supervisor) && RecordedProcess.IsAlive(processId: supervisor.ProcessId, startTicks: supervisor.StartTicks)));
    }
    // The caller has already checked for an end.
    public bool IsLive(AgentRunRecord run, int number) =>
        IsLive(launch: ((number > 0) ? store.Turn(id: run.Id, turn: number) : null), number: number, run: run);

    private bool IsLive(AgentRunRecord run, int number, AgentTurnRecord? launch) {
        if (number == 0) { return ((clock.GetUtcNow() - run.CreatedUtc) < AgentRuns.LaunchGrace); }
        return IsLive(
            getProcess: () => store.Process(id: run.Id, turn: number),
            getSupervisor: () => store.Supervisor(id: run.Id, turn: number),
            launch: launch,
            number: number,
            run: run,
            summary: store.Summary(id: run.Id, turn: number)
        );
    }

    /// <summary>The run's latest turn as it is now.</summary>
    public AgentTurnView Latest(AgentRunRecord run) => View(number: store.LastTurn(id: run.Id), run: run);
    /// <summary>One turn of a run as it is now.</summary>
    public AgentTurnView View(AgentRunRecord run, int number) {
        var id = run.Id;

        if (number == 0) {
            var launching = ((clock.GetUtcNow() - run.CreatedUtc) < AgentRuns.LaunchGrace);

            return new AgentTurnView(
                BeatUtc: null,
                End: null,
                Error: (launching ? null : "the turn's launch never recorded a supervisor: whoever launched it was ended mid-launch."),
                LastEventUtc: null,
                Launch: null,
                Number: 0,
                Reading: AgentTurnReading.Empty,
                Refusal: null,
                Run: run,
                State: (launching ? AgentRunState.Running : AgentRunState.Lost),
                Supervisor: null
            );
        }

        var supervisorLoaded = false;
        AgentSupervisorRecord? supervisor = null;

        AgentSupervisorRecord? GetSupervisor() {
            if (!supervisorLoaded) {
                supervisor = store.Supervisor(id: id, turn: number);
                supervisorLoaded = true;
            }
            return supervisor;
        }

        var processLoaded = false;
        AgentProcessRecord? process = null;

        AgentProcessRecord? GetProcess() {
            if (!processLoaded) {
                process = store.Process(id: id, turn: number);
                processLoaded = true;
            }
            return process;
        }

        // Read the turn claim first so an unsupported turn format always refuses before judging liveness or quiet time.
        var launch = store.Turn(id: id, turn: number);
        // Read end before summary to pair with the supervisor publishing the final summary before writing end.
        var end = store.End(id: id, turn: number);
        var summary = store.Summary(id: id, turn: number);
        var running = ((end is null) && IsLive(
            getProcess: GetProcess,
            getSupervisor: GetSupervisor,
            launch: launch,
            number: number,
            run: run,
            summary: summary
        ));

        // A supervisor can finish between the end record's read and the liveness check.
        if ((end is null) && !running) {
            end = store.End(id: id, turn: number);
            if (end is not null) { summary = store.Summary(id: id, turn: number); }
        }
        var reading = Reading(number: number, run: run, summary: summary);
        var recordedSupervisor = GetSupervisor();
        var beat = store.BeatUtc(id: id, launch: launch, summary: summary, turn: number);
        var lastEvent = (summary?.LastEventUtc ?? (store.IsLegacyTurn(id: id, launch: launch, turn: number) ? store.LegacyLastEventUtc(id: id, turn: number) : null));
        string? tail = null;

        string? Tail() => (tail ??= (AgentEventStream.Tail(path: store.ErrorsOf(id: id, turn: number)) ?? string.Empty));
        var refusal = (((end is { Reason: AgentEndReason.Exited }) && !reading.Succeeded) ? (reading.Refusal ?? AgentCli.ExhaustionIn(text: Tail())) : null);
        var state = (end?.Reason, running) switch {
            (null, true) => AgentRunState.Running,
            (null, false) => AgentRunState.Lost,
            (AgentEndReason.Stopped, _) => AgentRunState.Stopped,
            (AgentEndReason.TimedOut, _) => AgentRunState.TimedOut,
            (AgentEndReason.ChecksFailed, _) => AgentRunState.ChecksFailed,
            (AgentEndReason.NotStarted, _) => AgentRunState.Failed,
            (AgentEndReason.Exited, _) when (reading.Succeeded && (end.ExitCode == 0)) => AgentRunState.Succeeded,
            (AgentEndReason.Exited, _) when (refusal is not null) => AgentRunState.Exhausted,
            (AgentEndReason.Exited, _) => AgentRunState.Failed,
            _ => throw new InvalidOperationException(message: $"{end?.Reason} is no end reason."),
        };
        var error = state switch {
            AgentRunState.ChecksFailed => end?.Detail,
            AgentRunState.Exhausted => $"the provider refused the turn for its account: {refusal}",
            AgentRunState.Lost when ((recordedSupervisor is null) && (GetProcess() is null)) =>
                "the turn's launch never recorded a supervisor: whoever launched it was ended mid-launch.",
            AgentRunState.Lost => "the turn's supervisor is gone and recorded no end: the machine restarted, or its process was ended from outside.",
            AgentRunState.Failed when (end is { Reason: AgentEndReason.Exited, Detail: { } why }) => $"{run.Cli.Name} exited {end.ExitCode}: {why}",
            AgentRunState.Failed when (reading.Succeeded && (end is { Reason: AgentEndReason.Exited })) => $"{run.Cli.Name} reported success but exited {end.ExitCode}.",
            AgentRunState.Failed when ((reading.Error is null) && (end is { Reason: AgentEndReason.Exited })) =>
                $"{run.Cli.Name} exited {end.ExitCode} without ending its turn{((Tail() is { Length: > 0 } said) ? $": {said}" : ".")}",
            AgentRunState.Failed when ((reading.Error is null) && (end is { Reason: AgentEndReason.NotStarted })) => end.Detail,
            _ => reading.Error,
        };

        return new AgentTurnView(
            BeatUtc: beat,
            End: end,
            Error: error,
            LastEventUtc: lastEvent,
            Launch: launch,
            Number: number,
            Reading: reading,
            Refusal: ((state == AgentRunState.Exhausted) ? refusal : null),
            Run: run,
            State: state,
            Supervisor: recordedSupervisor
        );
    }
    /// <summary>What a turn's event stream says: the supervisor's summary, extended by the lines that arrived after it.</summary>
    public AgentTurnReading Reading(AgentRunRecord run, int number) => Reading(number: number, run: run, summary: ((number > 0) ? store.Summary(id: run.Id, turn: number) : null));
    /// <summary>The tokens a run spent through <paramref name="latest"/>, its latest turn: every turn's usage folded in turn
    /// order, as <see cref="AgentStatistics"/> folds them.</summary>
    public AgentTokens Tokens(AgentTurnView latest) {
        var run = latest.Run;
        var tokens = new AgentTokens();

        for (var turn = 1; (turn < latest.Number); turn++) { tokens = run.Cli.CountTokens(previous: tokens, usage: Reading(number: turn, run: run).Usage); }
        return run.Cli.CountTokens(previous: tokens, usage: latest.Reading.Usage);
    }
    /// <summary>How long a running turn has said nothing: since its stream's latest line, or since its launch before the
    /// first; <see langword="null"/> once it ended. It is reported, never acted on.</summary>
    public double? QuietMinutes(AgentTurnView view) {
        if ((view.State != AgentRunState.Running) || ((view.LastEventUtc ?? view.Launch?.CreatedUtc) is not { } since)) { return null; }
        return Math.Round(digits: 1, value: Math.Max(val1: 0, val2: (clock.GetUtcNow() - since).TotalMinutes));
    }

    private AgentTurnReading Reading(AgentRunRecord run, int number, AgentTurnSummary? summary) => ((number > 0)
        ? AgentEventStream.Fold(cli: run.Cli, path: store.EventsOf(id: run.Id, turn: number), reading: (summary?.Reading ?? AgentTurnReading.Empty), through: (summary?.Through ?? 0)).Reading
        : AgentTurnReading.Empty);
    // The agent may survive its supervisor where there is no turn job. Either live process keeps the turn running.
    // Launch grace covers a run with no first turn or a turn with neither process recorded yet.
    private bool IsLive(
        AgentRunRecord run,
        int number,
        AgentTurnSummary? summary,
        AgentTurnRecord? launch,
        Func<AgentSupervisorRecord?> getSupervisor,
        Func<AgentProcessRecord?> getProcess
    ) {
        var now = clock.GetUtcNow();

        if ((store.BeatUtc(id: run.Id, launch: launch, summary: summary, turn: number) is { } beat) && ((now - beat) < AgentRuns.HeartbeatFresh)) { return true; }
        var supervisor = getSupervisor();

        if ((supervisor is not null) && RecordedProcess.IsAlive(processId: supervisor.ProcessId, startTicks: supervisor.StartTicks)) { return true; }
        var agent = getProcess();

        if ((agent is not null) && RecordedProcess.IsAlive(processId: agent.ProcessId, startTicks: agent.StartTicks)) { return true; }
        if ((supervisor is null) && (agent is null) && (launch is not null) && ((now - launch.CreatedUtc) < AgentRuns.LaunchGrace)) { return true; }
        return store.HasSupervisorWriter(id: run.Id, turn: number);
    }
}
