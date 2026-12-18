namespace Puck.Cli.Agents;

/// <summary>Composes a run's status from its latest turn: a brief one from the store alone, a full one with what Git says
/// of its worktree, its relay and where its logs are.</summary>
/// <param name="store">The run store.</param>
/// <param name="turns">The turns' states.</param>
/// <param name="relays">The relays runs are legs of.</param>
internal sealed class AgentStatuses(AgentRunStore store, AgentTurns turns, AgentRelays relays) {
    // How much of the latest message a brief status carries.
    private const int BriefMessageLength = 400;

    /// <summary>A run's brief status: no Git, no relay, no log paths, and its message clipped.</summary>
    public AgentStatus Brief(AgentRunRecord run) {
        var status = Compose(view: turns.Latest(run: run));

        return status with { Message = AgentText.Truncate(length: BriefMessageLength, text: status.Message) };
    }
    /// <summary>A run's full status: the commits its worktree gained since it started and the files it holds uncommitted,
    /// the relay it is a leg of, and its latest turn's logs.</summary>
    public async Task<AgentStatus> FullAsync(AgentRunRecord run, CancellationToken cancellationToken) {
        var view = turns.Latest(run: run);
        var status = Compose(view: view);

        if (run.BaseCommit is { } from) {
            var commits = AgentGit.LogAsync(cancellationToken: cancellationToken, from: from, to: (view.End?.EndCommit ?? "HEAD"), worktree: run.Worktree);
            var uncommitted = AgentGit.UncommittedFilesAsync(cancellationToken: cancellationToken, worktree: run.Worktree);

            await Task.WhenAll(tasks: new Task[] { commits, uncommitted }).ConfigureAwait(continueOnCapturedContext: false);
            status = status with {
                Commits = await commits.ConfigureAwait(continueOnCapturedContext: false),
                UncommittedFiles = await uncommitted.ConfigureAwait(continueOnCapturedContext: false),
            };
        }
        var revision = await AgentGit.HeadAsync(worktree: run.Worktree, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        var turn = status.Turn;

        return status with {
            Obligations = AgentMission.Read(run: run, store: store).Ledger(reading: view.Reading, revision: revision,
                clean: ((status.UncommittedFiles == 0) && (revision == view.End?.EndCommit) && (view.State == AgentRunState.Succeeded))),
            Files = new AgentStatusFiles(
                Events: store.EventsOf(id: run.Id, turn: turn),
                Prompt: store.PromptOf(id: run.Id, turn: turn),
                Stderr: store.ErrorsOf(id: run.Id, turn: turn),
                Supervisor: store.SupervisorLogOf(id: run.Id, turn: turn)
            ),
            Relay = await relays.StatusAsync(cancellationToken: cancellationToken, view: view).ConfigureAwait(continueOnCapturedContext: false),
        };
    }

    private AgentStatus Compose(AgentTurnView view) {
        var run = view.Run;

        return new AgentStatus(
            Activity: view.Reading.Activity,
            Check: view.End?.Check,
            Owner: run.Owner,
            Cli: run.Cli,
            CreatedUtc: run.CreatedUtc,
            Detached: view.Supervisor?.Detached,
            Effort: run.Effort,
            EndedUtc: view.End?.EndedUtc,
            Error: view.Error,
            Events: view.Reading.Events,
            ExitCode: view.End?.ExitCode,
            Id: run.Id,
            Machine: run.Machine,
            Message: view.Reading.Message,
            Model: run.Model,
            PeakCommitGb: ((view.End?.PeakCommitGb is { } peak) ? Math.Round(digits: 2, value: peak) : null),
            QuietMinutes: turns.QuietMinutes(view: view),
            RelayOf: run.RelayOf,
            Session: (view.Reading.Session ?? view.Launch?.Session),
            StartedUtc: view.Launch?.CreatedUtc,
            State: view.State,
            Tokens: turns.Tokens(latest: view),
            Turn: view.Number,
            Usage: view.Reading.Usage,
            Worktree: run.Worktree
        );
    }
}
