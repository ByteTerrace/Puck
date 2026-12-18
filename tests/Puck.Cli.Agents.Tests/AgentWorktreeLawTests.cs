using Xunit;

namespace Puck.Cli.Agents.Tests;

// `agents start --new-worktree` and the Operator create a run's worktree here: a new branch from the base, under the main
// checkout's .claude/worktrees, set up like any checkout. A refused name, an existing directory or a failed git call
// creates nothing.
public sealed class AgentWorktreeLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static string Checkout(GitScratchCheckout checkout) {
        checkout.Write(name: ".claude/skills/law/SKILL.md", text: "a skill");
        checkout.Write(name: ".githooks/pre-push", text: "#!/bin/sh\n");
        checkout.Write(name: "file", text: "base");
        return checkout.Commit(message: "base");
    }

    [Fact]
    public async Task A_new_worktree_is_a_set_up_branch_from_its_base_under_the_main_checkout() {
        using var checkout = new GitScratchCheckout();
        var base1 = Checkout(checkout: checkout);

        checkout.Write(name: "file", text: "later");
        _ = checkout.Commit(message: "later");
        var (path, refusal) = await AgentWorktree.CreateAsync(baseRef: base1, cancellationToken: Token, checkout: checkout.Root, name: "lane");
        var skills = Path.Combine(paths: [checkout.Root, ".claude", "worktrees", "lane", ".agents", "skills"]);

        try {
            Assert.Null(@object: refusal);
            Assert.Equal(Path.Combine(path1: checkout.Root, path2: ".claude", path3: "worktrees", path4: "lane"), path);
            Assert.Equal("lane", CliGit.Run(arguments: ["rev-parse", "--abbrev-ref", "HEAD"], repository: path!).Stdout.Trim());
            Assert.Equal(base1, CliGit.Run(arguments: ["rev-parse", "HEAD"], repository: path!).Stdout.Trim());
            Assert.Equal("base", File.ReadAllText(path: Path.Combine(path1: path!, path2: "file")));
            Assert.Equal(".githooks", CliGit.Run(arguments: ["config", "core.hooksPath"], repository: path!).Stdout.Trim());
            Assert.NotNull(@object: new DirectoryInfo(path: skills).LinkTarget);
        } finally {
            // The scratch checkout's teardown never deletes through a link, so the link setup made goes first.
            if (new DirectoryInfo(path: skills).LinkTarget is not null) { Directory.Delete(path: skills); }
        }
    }
    [Fact]
    public async Task A_refused_name_an_existing_directory_or_a_failed_git_call_creates_nothing() {
        using var checkout = new GitScratchCheckout();

        _ = Checkout(checkout: checkout);
        var worktrees = Path.Combine(path1: checkout.Root, path2: ".claude", path3: "worktrees");

        var (invalid, why) = await AgentWorktree.CreateAsync(baseRef: null, cancellationToken: Token, checkout: checkout.Root, name: "../escape");
        Assert.Null(@object: invalid);
        Assert.Contains(actualString: why, expectedSubstring: "Invalid worktree name");
        var (missing, failed) = await AgentWorktree.CreateAsync(baseRef: "no-such-ref", cancellationToken: Token, checkout: checkout.Root, name: "lane");
        Assert.Null(@object: missing);
        Assert.StartsWith(actualString: failed, expectedStartString: "git worktree add exited ");
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: worktrees, path2: "lane")));
        Assert.DoesNotContain("lane", checkout.Git("branch", "--list", "lane"));

        _ = Directory.CreateDirectory(path: Path.Combine(path1: worktrees, path2: "taken"));
        var (taken, exists) = await AgentWorktree.CreateAsync(baseRef: null, cancellationToken: Token, checkout: checkout.Root, name: "taken");
        Assert.Null(@object: taken);
        Assert.Contains(actualString: exists, expectedSubstring: "already exists");
        Assert.Empty(collection: Directory.EnumerateFileSystemEntries(path: Path.Combine(path1: worktrees, path2: "taken")));
        Assert.DoesNotContain("taken", checkout.Git("branch", "--list", "taken"));

        using var outside = new Puck.Testing.TemporaryDirectory(prefix: "puck-no-repo-");

        var (none, nowhere) = await AgentWorktree.CreateAsync(baseRef: null, cancellationToken: Token, checkout: outside.RootPath, name: "lane");
        Assert.Null(@object: none);
        Assert.Contains(actualString: nowhere, expectedSubstring: "is in no git repository");
    }
}
