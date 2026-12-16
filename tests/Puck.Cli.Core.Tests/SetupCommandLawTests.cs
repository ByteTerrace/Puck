using Puck.Testing;
using Xunit;

namespace Puck.Cli.Core.Tests;

/// <summary>CONTRACT UNDER TEST: <c>puck setup</c> links <c>.agents/skills</c> to the checkout's <c>.claude/skills</c> and
/// points the repository's <c>core.hooksPath</c> at <c>.githooks</c>, leaves a correct setup alone, never replaces what it
/// did not make, and with <c>--check</c> only reports: 0 set up, 1 drift, 2 refused.</summary>
public sealed class SetupCommandLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A checkout whose path carries spaces and a quote, which reached a shell when the link was made through one.
    private static string Checkout(TemporaryDirectory directory) {
        var root = directory.PathOf(name: "check out 'quoted'");

        _ = Directory.CreateDirectory(path: root);
        GitScratchCheckout.Initialize(repository: root);
        return root;
    }
    private static string? HooksPath(string root) {
        var read = CliGit.Run(root, "config", "--local", "--get", "core.hooksPath");

        return ((read.ExitCode == 0) ? read.Stdout.Trim() : null);
    }

    [Fact]
    public async Task SetupMakesBothAndLeavesACorrectSetupAlone() {
        using var directory = new TemporaryDirectory(prefix: "puck-setup-law-");
        var root = Checkout(directory: directory);
        var link = Path.Combine(path1: root, path2: ".agents", path3: "skills");
        var skills = Path.Combine(path1: root, path2: ".claude", path3: "skills");

        // Nothing to link to and no hooks to point at: a check finds drift, a setup is refused, and neither writes.
        Assert.Equal(expected: CliExit.Failed, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: root));
        Assert.Equal(expected: CliExit.Refused, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root));
        Assert.False(condition: Directory.Exists(path: Path.GetDirectoryName(path: link)));
        Assert.Null(@object: HooksPath(root: root));

        _ = Directory.CreateDirectory(path: skills);
        _ = Directory.CreateDirectory(path: Path.Combine(path1: root, path2: SetupCommand.HooksPath));
        Assert.Equal(expected: CliExit.Failed, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: root));
        Assert.False(condition: Path.Exists(path: link));
        Assert.Null(@object: HooksPath(root: root));

        Assert.Equal(expected: CliExit.Success, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root));
        try {
            var target = new DirectoryInfo(path: link).LinkTarget;

            Assert.NotNull(@object: target);
            Assert.Equal(expected: SetupCommand.HooksPath, actual: HooksPath(root: root));
            File.WriteAllText(path: Path.Combine(path1: skills, path2: "marker"), contents: "kept");
            Assert.Equal(expected: "kept", actual: File.ReadAllText(path: Path.Combine(path1: link, path2: "marker")));
            Assert.Equal(expected: CliExit.Success, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: root));
            Assert.Equal(expected: CliExit.Success, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root));
            Assert.Equal(expected: target, actual: new DirectoryInfo(path: link).LinkTarget);

            // The same directory named absolutely is the same hooks directory.
            _ = CliGit.Run(root, "config", "--local", "core.hooksPath", Path.Combine(path1: root, path2: SetupCommand.HooksPath));
            Assert.Equal(expected: CliExit.Success, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: root));
        } finally {
            // The scratch directory's removal refuses links, as every removal should.
            DirectoryLinks.Remove(link: link);
        }
    }
    [Fact]
    public async Task SetupNeverReplacesWhatItDidNotMake() {
        using var directory = new TemporaryDirectory(prefix: "puck-setup-law-");
        var root = Checkout(directory: directory);
        var link = Path.Combine(path1: root, path2: ".agents", path3: "skills");

        _ = Directory.CreateDirectory(path: Path.Combine(path1: root, path2: ".claude", path3: "skills"));
        _ = Directory.CreateDirectory(path: Path.Combine(path1: root, path2: SetupCommand.HooksPath));

        // An ordinary directory, then an ordinary file, where the link belongs.
        _ = Directory.CreateDirectory(path: link);
        Assert.Equal(expected: CliExit.Failed, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: root));
        Assert.Equal(expected: CliExit.Refused, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root));
        Assert.Null(@object: new DirectoryInfo(path: link).LinkTarget);
        Directory.Delete(path: link);
        File.WriteAllText(contents: "ordinary file", path: link);
        Assert.Equal(expected: CliExit.Refused, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root));
        Assert.Equal(expected: "ordinary file", actual: File.ReadAllText(path: link));
        File.Delete(path: link);

        // Another hooks directory the repository already names.
        _ = CliGit.Run(root, "config", "--local", "core.hooksPath", "other-hooks");
        Assert.Equal(expected: CliExit.Failed, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: root));
        Assert.Equal(expected: CliExit.Refused, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root));
        Assert.Equal(expected: "other-hooks", actual: HooksPath(root: root));
        _ = CliGit.Run(root, "config", "--local", "--unset", "core.hooksPath");

        // A link moved into another checkout keeps its absolute target in the first, which is elsewhere for the second.
        Assert.Equal(expected: CliExit.Success, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root));
        var other = directory.PathOf(name: "other");

        _ = Directory.CreateDirectory(path: other);
        GitScratchCheckout.Initialize(repository: other);
        _ = Directory.CreateDirectory(path: Path.Combine(path1: other, path2: ".claude", path3: "skills"));
        _ = Directory.CreateDirectory(path: Path.Combine(path1: other, path2: SetupCommand.HooksPath));
        _ = Directory.CreateDirectory(path: Path.Combine(path1: other, path2: ".agents"));
        var moved = Path.Combine(path1: other, path2: ".agents", path3: "skills");
        var target = new DirectoryInfo(path: link).LinkTarget;

        Directory.Move(destDirName: moved, sourceDirName: link);
        try {
            Assert.Equal(expected: CliExit.Failed, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: other));
            Assert.Equal(expected: CliExit.Refused, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: other));
            Assert.Equal(expected: target, actual: new DirectoryInfo(path: moved).LinkTarget);
        } finally {
            DirectoryLinks.Remove(link: moved);
        }
    }
}
