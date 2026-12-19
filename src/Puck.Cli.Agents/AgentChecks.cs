using System.ComponentModel;
using Puck.Abstractions;

namespace Puck.Cli.Agents;

internal static class AgentChecks {
    private const string Unchanged = "Unchanged since the gate failed at ";
    // vNext has a build and laws of its own. A leg there runs the groups it touched and the lead runs the whole at a landing.
    private const string Next = "experimental/vNext";

    /// <summary>Checks a turn's hand-off: a clean tree, and the fast gate when the leg changed Puck outside vNext. A retry whose commit
    /// the gate already failed (<paramref name="previous"/>) keeps that verdict rather than running it again.</summary>
    internal static async Task<AgentEndRecord> FinishAsync(AgentRunStore store, AgentRunRecord run, AgentEndRecord end, AgentTurnReading reading, AgentEndRecord? previous,
        Action<string> activity, Func<long?> available, TimeProvider clock, CancellationToken cancellationToken) {
        var head = await AgentGit.HeadAsync(worktree: run.Worktree, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

        end = end with { EndCommit = head };
        if ((end.Reason != AgentEndReason.Exited) || (end.ExitCode != 0) || !reading.Succeeded || (run.BaseCommit is null)) { return end; }
        var dirty = await AgentGit.UncommittedFilesAsync(worktree: run.Worktree, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);

        if ((head is null) || (dirty is null)) { return Failed(detail: "Git could not verify the revision and worktree.", end: end); }
        if (dirty != 0) { return Failed(detail: $"Uncommitted paths at hand-off: {dirty}. Check git status and preserve unrelated work.", end: end); }
        var changed = (head != run.BaseCommit);

        var gated = (changed && File.Exists(path: Path.Combine(path1: run.Worktree, path2: "Puck.slnx")) &&
            (await AgentGit.ChangesOutsideAsync(cancellationToken: cancellationToken, folder: Next, from: run.BaseCommit, to: head, worktree: run.Worktree).ConfigureAwait(continueOnCapturedContext: false) is not false));

        if (gated) {
            if ((previous is { Reason: AgentEndReason.ChecksFailed, Check: { } failed, Detail: { } output }) && (failed == GateFailed(head: head))) {
                activity(obj: $"gate not run again: nothing changed since it failed at {head}");
                return Failed(check: failed, end: end, detail: $"{Unchanged}{head}; it was not run again.\n{(output.StartsWith(comparisonType: StringComparison.Ordinal, value: Unchanged) ? output[(output.IndexOf(value: '\n') + 1)..] : output)}");
            }
            while (available() is < (10L << 30)) {
                activity(obj: "queued for gate: waiting for 10 GiB free");
                await Task.Delay(cancellationToken: cancellationToken, delay: AgentSupervisor.Publish, timeProvider: clock).ConfigureAwait(continueOnCapturedContext: false);
            }
            activity(obj: $"puck gate --fast --merge-base {run.BaseCommit} --suite-jobs 1");
            try {
                using var job = ChildProcessJob.Measured();
                var result = await ChildProcess.RunAsync(
                    fileName: "puck", arguments: ["gate", "--fast", "--merge-base", run.BaseCommit, "--suite-jobs", "1"], workingDirectory: run.Worktree,
                    input: string.Empty, clock: clock, cancellationToken: cancellationToken, started: child => job?.Assign(process: child)
                ).ConfigureAwait(continueOnCapturedContext: false);

                if (result.ExitCode != 0) {
                    var tail = string.Join(separator: '\n', values: ((result.Stderr + "\n") + result.Stdout).Split(separator: '\n').TakeLast(count: 30));

                    return Failed(check: GateFailed(head: head), end: end, detail: $"puck gate --fast exited {result.ExitCode}\n{tail[Math.Max(val1: 0, val2: (tail.Length - 6000))..]}");
                }
                if ((head != await AgentGit.HeadAsync(worktree: run.Worktree, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false)) ||
                    (await AgentGit.UncommittedFilesAsync(worktree: run.Worktree, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false) != 0)) {
                    return Failed(detail: "The worktree changed during the gate.", end: end);
                }
                end = end with { Check = $"puck gate --fast passed at {head}" };
            } catch (Exception error) when ((error is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException)) {
                return Failed(end: end, detail: $"gate could not run: {error.Message}");
            }
        }
        return end with {
            Check = (end.Check ?? (changed ? "no gate: outside Puck, or vNext alone" : "unchanged")),
            Converged = AgentMission.Read(run: run, store: store).Converged(clean: true, reading: reading, revision: head),
        };
    }

    private static string GateFailed(string head) => $"puck gate --fast failed at {head}";
    private static AgentEndRecord Failed(AgentEndRecord end, string detail, string check = "failed") => end with { Reason = AgentEndReason.ChecksFailed, Detail = detail, Check = check };
}
