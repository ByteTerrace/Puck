using Puck.Abstractions;

namespace Puck.Cli.Agents;

/// <summary>Worktree creation shared by the agents verb and the local Operator.</summary>
public static class AgentWorktree {
    private static readonly TimeSpan AddTimeout = TimeSpan.FromMinutes(minutes: 5);

    /// <summary>Creates and sets up a worktree on a new branch under the main checkout's .claude/worktrees.</summary>
    public static async Task<(string? Path, string? Refusal)> CreateAsync(string checkout, string name, string? baseRef, CancellationToken cancellationToken, TimeProvider? clock = null) {
        if (!AgentRunStore.IsValidId(id: name)) { return (null, $"Invalid worktree name '{name}'. Use up to 80 letters, digits, '-', '_' and '.', starting with a letter or digit."); }
        if (!CliGit.TryResolveMainCheckout(mainCheckout: out var main, repository: checkout)) { return (null, $"{checkout} is in no git repository."); }
        var parent = Path.Combine(path1: main, path2: ".claude", path3: "worktrees");
        var path = Path.Combine(path1: parent, path2: name);

        if (Path.Exists(path: path)) { return (null, $"{path} already exists. Select it as the existing worktree to work there."); }
        // Git creates -b's branch before checking out any files. A killed add can leave it and a locked,
        // half-populated worktree. Give add neither public name so cleanup can only touch this attempt.
        // Start with a letter so Git uses the same basename for the worktree's administrative directory.
        var staging = Path.Combine(path1: parent, path2: $"puck-{Guid.NewGuid():N}");
        ChildProcessResult add;

        try {
            add = await ChildProcess.RunAsync(
                arguments: ["-C", checkout, "worktree", "add", "--detach", "--", staging, (baseRef ?? "HEAD")],
                cancellationToken: cancellationToken, clock: clock, fileName: "git", input: string.Empty, timeout: AddTimeout
            ).ConfigureAwait(continueOnCapturedContext: false);
        } catch (OperationCanceledException) {
            _ = await DiscardAsync(checkout: checkout, staging: staging).ConfigureAwait(continueOnCapturedContext: false);
            throw;
        }
        if (add.TimedOut || (add.ExitCode != 0)) {
            var cleanup = await DiscardAsync(checkout: checkout, staging: staging).ConfigureAwait(continueOnCapturedContext: false);
            var detail = add.Stderr.Trim();
            var reason = (add.TimedOut ? $"timed out after {AddTimeout.TotalMinutes:0} minutes" : $"exited {add.ExitCode}");

            return (null, $"git worktree add {reason}. No branch was created. {cleanup}{((detail.Length == 0) ? string.Empty : $" {detail}")}");
        }
        var branch = await CliGit.RunAsync(repository: staging, arguments: ["switch", "-c", name], cancellationToken: CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);

        if (branch.ExitCode != 0) {
            var cleanup = await DiscardAsync(checkout: checkout, staging: staging).ConfigureAwait(continueOnCapturedContext: false);
            return (null, $"git switch -c {name} exited {branch.ExitCode}. {cleanup} {branch.Stderr.Trim()}");
        }
        var move = await CliGit.RunAsync(repository: checkout, arguments: ["worktree", "move", "--", staging, path], cancellationToken: CancellationToken.None).ConfigureAwait(continueOnCapturedContext: false);

        if (move.ExitCode != 0) { return (null, $"git worktree move exited {move.ExitCode}. Branch {name} remains at {staging}. {move.Stderr.Trim()}"); }
        // Keep setup's progress off the caller's JSON or MCP stream.
        using var diagnostics = CliConsole.Bind(output: CliConsole.Error, error: CliConsole.Error);
        var setup = await SetupCommand.RunAsync(cancellationToken: cancellationToken, check: false, root: path, trust: Puck.Abstractions.WorldFolderTrust.Process).ConfigureAwait(continueOnCapturedContext: false);

        return ((setup == CliExit.Success) ? (path, null) : (null, $"puck setup in {path} exited {setup}."));
    }

    // Git needs --force twice while the worktree still has its initialization lock. Never prune
    // unrelated worktrees. An early failure can also precede registration entirely.
    private static async Task<string> DiscardAsync(string checkout, string staging) {
        try {
            var remove = await CliGit.RunAsync(repository: checkout, arguments: ["worktree", "remove", "--force", "--force", "--", staging]).ConfigureAwait(continueOnCapturedContext: false);
            var common = await CliGit.CommonDirectoryAsync(repository: checkout).ConfigureAwait(continueOnCapturedContext: false);

            if ((common is not null) && !Path.Exists(path: staging) && !Path.Exists(path: Path.Combine(path1: common, path2: "worktrees", path3: Path.GetFileName(path: staging)))) {
                return "No temporary worktree remains.";
            }
            return $"Check {staging} for an incomplete checkout. {remove.Stderr.Trim()}";
        } catch (Exception error) when (error is IOException or TimeoutException or InvalidOperationException or System.ComponentModel.Win32Exception) {
            return $"Could not verify cleanup of {staging}. {error.Message}";
        }
    }
}
