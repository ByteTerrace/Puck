using Puck.Abstractions;

namespace Puck.Cli.Agents;

/// <summary>Worktree creation shared by the agents verb and the local Operator.</summary>
public static class AgentWorktree {
    private static readonly TimeSpan AddTimeout = TimeSpan.FromMinutes(minutes: 5);

    /// <summary>Creates and sets up a worktree on a new branch under the main checkout's .claude/worktrees.</summary>
    public static async Task<(string? Path, string? Refusal)> CreateAsync(string checkout, string name, string? baseRef, CancellationToken cancellationToken) {
        if (!AgentRunStore.IsValidId(id: name)) { return (null, $"Invalid worktree name '{name}'. Use up to 80 letters, digits, '-', '_' and '.', starting with a letter or digit."); }
        if (!CliGit.TryResolveMainCheckout(mainCheckout: out var main, repository: checkout)) { return (null, $"{checkout} is in no git repository."); }
        var path = Path.Combine(path1: main, path2: ".claude", path3: "worktrees", path4: name);

        if (Directory.Exists(path: path)) { return (null, $"{path} already exists. Select it as the existing worktree to work there."); }
        var add = await ChildProcess.RunAsync(
            arguments: ["-C", checkout, "worktree", "add", "-b", name, "--", path, (baseRef ?? "HEAD")],
            cancellationToken: cancellationToken,
            fileName: "git",
            timeout: AddTimeout
        ).ConfigureAwait(continueOnCapturedContext: false);

        if (add.TimedOut || (add.ExitCode != 0)) { return (null, Failure(add: add, timeout: AddTimeout)); }
        // Keep setup's progress off the caller's JSON or MCP stream.
        using var diagnostics = CliConsole.Bind(output: CliConsole.Error, error: CliConsole.Error);
        var setup = await SetupCommand.RunAsync(cancellationToken: cancellationToken, check: false, root: path).ConfigureAwait(continueOnCapturedContext: false);

        return ((setup == CliExit.Success) ? (path, null) : (null, $"puck setup in {path} exited {setup}."));
    }

    /// <summary>Formats a refusal for a failed or timed-out <c>git worktree add</c> run.</summary>
    public static string Failure(ChildProcessResult add, TimeSpan timeout) {
        var stderr = add.Stderr.Trim();
        var detail = ((stderr.Length == 0) ? "." : $": {stderr}");

        return (add.TimedOut
            ? $"git worktree add timed out after {timeout.TotalMinutes:0.#} minutes{detail}"
            : $"git worktree add exited {add.ExitCode}{detail}");
    }
}
