using Puck.Abstractions;

namespace Puck.Cli.Agents;

/// <summary>Worktree creation shared by the agents verb and the local Operator.</summary>
public static class AgentWorktree {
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
            timeout: TimeSpan.FromMinutes(minutes: 5)
        ).ConfigureAwait(continueOnCapturedContext: false);

        if (add.ExitCode != 0) { return (null, $"git worktree add exited {add.ExitCode}: {add.Stderr.Trim()}"); }
        // Keep setup's progress off the caller's JSON or MCP stream.
        using var diagnostics = CliConsole.Bind(output: CliConsole.Error, error: CliConsole.Error);
        var setup = await SetupCommand.RunAsync(cancellationToken: cancellationToken, check: false, root: path).ConfigureAwait(continueOnCapturedContext: false);

        return ((setup == CliExit.Success) ? (path, null) : (null, $"puck setup in {path} exited {setup}."));
    }
}
