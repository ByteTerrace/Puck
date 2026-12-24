namespace Puck.Cli.Agents;

internal static class AgentChecks {
    /// <summary>Checks a turn's hand-off: a clean tree. No gate runs: the work is vNext, which has a compiler and checks of its own, and
    /// the lead and a quiet machine run them at a landing.</summary>
    internal static async Task<AgentEndRecord> FinishAsync(AgentRunStore store, AgentRunRecord run, AgentEndRecord end, AgentTurnReading reading, AgentEndRecord? previous,
        Action<string> activity, Func<long?> available, TimeProvider clock, CancellationToken cancellationToken) {
        var head = await AgentGit.HeadAsync(worktree: run.Worktree, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

        end = end with { EndCommit = head };
        if ((end.Reason != AgentEndReason.Exited) || (end.ExitCode != 0) || !reading.Succeeded || (run.BaseCommit is null)) { return end; }
        var dirty = await AgentGit.UncommittedFilesAsync(worktree: run.Worktree, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

        if ((head is null) || (dirty is null)) { return Failed(detail: "Git could not verify the revision and worktree.", end: end); }
        if (dirty != 0) { return Failed(detail: $"Uncommitted paths at hand-off: {dirty}. Check git status and preserve unrelated work.", end: end); }
        var changed = (head != run.BaseCommit);

        return end with {
            Check = (end.Check ?? (changed ? "no gate" : "unchanged")),
            Converged = AgentMission.Read(run: run, store: store).Converged(clean: true, reading: reading, revision: head),
        };
    }

    private static AgentEndRecord Failed(AgentEndRecord end, string detail, string check = "failed") => end with { Reason = AgentEndReason.ChecksFailed, Detail = detail, Check = check };
}
