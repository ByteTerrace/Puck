using Puck.Abstractions;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Core.Tests;

/// <summary>CONTRACT UNDER TEST: <c>puck setup</c> links <c>.agents/skills</c> to the checkout's <c>.claude/skills</c> and
/// points the repository's <c>core.hooksPath</c> at <c>.githooks</c>, enrolls the repository, leaves a correct setup alone,
/// never replaces what it did not make, and with <c>--check</c> only reports: 0 set up, 1 drift, 2 refused.</summary>
public sealed class SetupCommandLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    // A checkout whose path carries spaces and a quote, which reached a shell when the link was made through one.
    private static string Checkout(TemporaryDirectory directory) {
        var root = directory.PathOf(name: "check out 'quoted'");

        _ = Directory.CreateDirectory(path: root);
        GitScratchCheckout.Initialize(repository: root);
        File.WriteAllText(contents: "<Solution />", path: Path.Combine(path1: root, path2: "Puck.slnx"));
        return root;
    }
    // The enrolments of a user of the law's own, read by an engine that came from none of its checkouts.
    private static WorldFolderTrust Trust(TemporaryDirectory directory) => new(
        engineDirectory: directory.PathOf(name: "engine"),
        enrolments: directory.PathOf(name: "checkouts"),
        ownWorlds: directory.PathOf(name: "documents")
    );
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
        Assert.Equal(expected: CliExit.Failed, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: root, trust: Trust(directory: directory)));
        Assert.Equal(expected: CliExit.Refused, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root, trust: Trust(directory: directory)));
        Assert.False(condition: Directory.Exists(path: Path.GetDirectoryName(path: link)));
        Assert.Null(@object: HooksPath(root: root));

        _ = Directory.CreateDirectory(path: skills);
        _ = Directory.CreateDirectory(path: Path.Combine(path1: root, path2: SetupCommand.HooksPath));
        Assert.Equal(expected: CliExit.Failed, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: root, trust: Trust(directory: directory)));
        Assert.False(condition: Path.Exists(path: link));
        Assert.Null(@object: HooksPath(root: root));
        Trust(directory: directory).Withdraw(checkout: root);

        Assert.Equal(expected: CliExit.Success, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root, trust: Trust(directory: directory)));
        try {
            var target = new DirectoryInfo(path: link).LinkTarget;

            Assert.NotNull(@object: target);
            Assert.Equal(expected: SetupCommand.HooksPath, actual: HooksPath(root: root));
            Assert.True(condition: Trust(directory: directory).IsEnrolled(checkout: root));
            File.WriteAllText(path: Path.Combine(path1: skills, path2: "marker"), contents: "kept");
            Assert.Equal(expected: "kept", actual: File.ReadAllText(path: Path.Combine(path1: link, path2: "marker")));
            Assert.Equal(expected: CliExit.Success, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: root, trust: Trust(directory: directory)));
            Assert.Equal(expected: CliExit.Success, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root, trust: Trust(directory: directory)));
            Assert.Equal(expected: target, actual: new DirectoryInfo(path: link).LinkTarget);

            // The same directory named absolutely is the same hooks directory.
            _ = CliGit.Run(root, "config", "--local", "core.hooksPath", Path.Combine(path1: root, path2: SetupCommand.HooksPath));
            Assert.Equal(expected: CliExit.Success, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: root, trust: Trust(directory: directory)));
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
        Assert.Equal(expected: CliExit.Failed, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: root, trust: Trust(directory: directory)));
        Assert.Equal(expected: CliExit.Refused, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root, trust: Trust(directory: directory)));
        Assert.Null(@object: new DirectoryInfo(path: link).LinkTarget);
        Directory.Delete(path: link);
        File.WriteAllText(contents: "ordinary file", path: link);
        Assert.Equal(expected: CliExit.Refused, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root, trust: Trust(directory: directory)));
        Assert.Equal(expected: "ordinary file", actual: File.ReadAllText(path: link));
        File.Delete(path: link);

        // Another hooks directory the repository already names.
        _ = CliGit.Run(root, "config", "--local", "core.hooksPath", "other-hooks");
        Assert.Equal(expected: CliExit.Failed, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: root, trust: Trust(directory: directory)));
        Assert.Equal(expected: CliExit.Refused, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root, trust: Trust(directory: directory)));
        Assert.Equal(expected: "other-hooks", actual: HooksPath(root: root));
        _ = CliGit.Run(root, "config", "--local", "--unset", "core.hooksPath");

        // A link moved into another checkout keeps its absolute target in the first, which is elsewhere for the second.
        Assert.Equal(expected: CliExit.Success, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: root, trust: Trust(directory: directory)));
        var other = directory.PathOf(name: "other");

        _ = Directory.CreateDirectory(path: other);
        GitScratchCheckout.Initialize(repository: other);
        File.WriteAllText(contents: "<Solution />", path: Path.Combine(path1: other, path2: "Puck.slnx"));
        _ = Directory.CreateDirectory(path: Path.Combine(path1: other, path2: ".claude", path3: "skills"));
        _ = Directory.CreateDirectory(path: Path.Combine(path1: other, path2: SetupCommand.HooksPath));
        _ = Directory.CreateDirectory(path: Path.Combine(path1: other, path2: ".agents"));
        var moved = Path.Combine(path1: other, path2: ".agents", path3: "skills");
        var target = new DirectoryInfo(path: link).LinkTarget;

        Directory.Move(destDirName: moved, sourceDirName: link);
        try {
            Assert.Equal(expected: CliExit.Failed, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: other, trust: Trust(directory: directory)));
            Assert.Equal(expected: CliExit.Refused, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: false, root: other, trust: Trust(directory: directory)));
            Assert.Equal(expected: target, actual: new DirectoryInfo(path: moved).LinkTarget);
        } finally {
            DirectoryLinks.Remove(link: moved);
        }
    }
    // Git refuses every commit when the interpreter its hook names is missing, and says only that the hook does not exist.
    [Fact]
    public async Task SetupSaysWhenTheCommitHookCannotRun() {
        using var directory = new TemporaryDirectory(prefix: "puck-setup-law-");
        var root = Checkout(directory: directory);
        var hook = Path.Combine(path1: root, path2: SetupCommand.HooksPath, path3: "commit-msg");

        _ = Directory.CreateDirectory(path: Path.Combine(path1: root, path2: ".claude", path3: "skills"));
        _ = Directory.CreateDirectory(path: Path.GetDirectoryName(path: hook)!);
        File.WriteAllText(contents: "#!/no/such/puck-law-interpreter\n", path: hook);
        if (!OperatingSystem.IsWindows()) { File.SetUnixFileMode(mode: (UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute), path: hook); }
        try {
            foreach (var check in new[] { false, true }) {
                var (exit, _, error) = await ConsoleCapture.RunSplitAsync(run: () => SetupCommand.RunAsync(cancellationToken: Token, check: check, root: root, trust: null));

                Assert.Equal(expected: (check ? CliExit.Failed : CliExit.Refused), actual: exit);
                Assert.Contains(actualString: error, expectedSubstring: ".githooks/commit-msg cannot run");
            }
            File.Copy(destFileName: hook, overwrite: true, sourceFileName: Path.Combine(path1: RepositoryPaths.RequireRoot(), path2: SetupCommand.HooksPath, path3: "commit-msg"));
            File.Copy(destFileName: Path.Combine(path1: Path.GetDirectoryName(path: hook)!, path2: "node"), sourceFileName: Path.Combine(path1: RepositoryPaths.RequireRoot(), path2: SetupCommand.HooksPath, path3: "node"));
            Assert.Equal(expected: CliExit.Success, actual: await SetupCommand.RunAsync(cancellationToken: Token, check: true, root: root, trust: null));
        } finally {
            DirectoryLinks.Remove(link: Path.Combine(path1: root, path2: ".agents", path3: "skills"));
        }
    }
}
