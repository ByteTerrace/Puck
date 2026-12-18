using System.ComponentModel;
using Puck.Abstractions;
using Puck.Hosting;

namespace Puck.Cli.Agents;

internal static class AgentChecks {
    internal static async Task<AgentEndRecord> FinishAsync(AgentRunStore store, AgentRunRecord run, AgentEndRecord end, AgentTurnReading reading,
        Action<string> activity, TimeProvider clock, CancellationToken cancellationToken) {
        var head = await AgentGit.HeadAsync(worktree: run.Worktree, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        end = end with { EndCommit = head };
        if ((end.Reason != AgentEndReason.Exited) || (end.ExitCode != 0) || !reading.Succeeded || (run.BaseCommit is null)) { return end; }
        var dirty = await AgentGit.UncommittedFilesAsync(worktree: run.Worktree, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
        if ((head is null) || (dirty is null)) { return Failed(end: end, detail: "Git could not verify the revision and worktree."); }
        if (dirty != 0) { return Failed(end: end, detail: $"Uncommitted paths at hand-off: {dirty}. Check git status and preserve unrelated work."); }
        var changed = (head != run.BaseCommit);
        if (changed && File.Exists(path: Path.Combine(path1: run.Worktree, path2: "Puck.slnx"))) {
            while (HostMemory.AvailablePhysicalBytes() is < (10L << 30)) {
                activity(obj: "queued for gate: waiting for 10 GiB free");
                await Task.Delay(delay: AgentSupervisor.Publish, timeProvider: clock, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
            }
            activity(obj: $"puck gate --fast --merge-base {run.BaseCommit} --suite-jobs 1");
            try {
                using var job = ChildProcessJob.Measured();
                var result = await ChildProcess.RunAsync(
                    fileName: "puck", arguments: ["gate", "--fast", "--merge-base", run.BaseCommit, "--suite-jobs", "1"], workingDirectory: run.Worktree,
                    input: string.Empty, clock: clock, cancellationToken: cancellationToken, started: child => job?.Assign(process: child),
                    environment: new Dictionary<string, string?> { ["PUCK_AGENT_RUN"] = run.Id }
                ).ConfigureAwait(continueOnCapturedContext: false);
                if (result.ExitCode != 0) {
                    var tail = string.Join(separator: '\n', values: (result.Stderr + "\n" + result.Stdout).Split(separator: '\n').TakeLast(count: 30));
                    return Failed(end: end, detail: $"puck gate --fast exited {result.ExitCode}\n{tail[Math.Max(val1: 0, val2: (tail.Length - 6000))..]}");
                }
                if ((head != await AgentGit.HeadAsync(worktree: run.Worktree, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false)) ||
                    (await AgentGit.UncommittedFilesAsync(worktree: run.Worktree, cancellationToken: cancellationToken).ConfigureAwait(continueOnCapturedContext: false) != 0)) {
                    return Failed(end: end, detail: "The worktree changed during the gate.");
                }
                end = end with { Check = $"puck gate --fast passed at {head}" };
            } catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or UnauthorizedAccessException) {
                return Failed(end: end, detail: $"gate could not run: {error.Message}");
            }
        }
        return end with {
            Check = (end.Check ?? (changed ? "outside Puck" : "unchanged")),
            Converged = AgentMission.Read(store: store, run: run).Converged(reading: reading, revision: head, clean: true),
        };
    }

    private static AgentEndRecord Failed(AgentEndRecord end, string detail) => end with { Reason = AgentEndReason.ChecksFailed, Detail = detail, Check = "failed" };
}
