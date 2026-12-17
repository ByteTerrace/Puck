using Puck.Abstractions;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Core.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="CliGit"/> never lets git inherit the caller's standard input, and bounds
/// every call, refusing one that outlives its bound with the git command it ran.</summary>
public sealed class CliGitLawTests {
    // The object id of the empty blob: what git hashes from an empty standard input.
    private const string EmptyBlob = "e69de29bb2d1d6434b8b29ae775ad8c2e48c5391";
    private const string OpenInput = "parent keeps standard input open";

    [Fact]
    public void TheDiffReportsOnlyAddedLinesAndRefusesUnrelatedHistory() {
        using var checkout = new GitScratchCheckout();

        checkout.Write(name: "code.cs", text: "start\nunchanged\nend\n");
        checkout.Write(name: "shorter.cs", text: "keep\nremove\n");
        checkout.Write(name: "single.cs", text: "unchanged\n");
        var basis = checkout.Commit(message: "before");
        // The diff's added line starts with +++ and a space, just like a file header.
        checkout.Write(name: "code.cs", text: "start\n++ count;\nunchanged\nmore\nlast\nend\n");
        checkout.Write(name: "shorter.cs", text: "keep\n");
        checkout.Write(name: "single.cs", text: "unchanged\nadded\n");

        Assert.True(condition: CliGitDiff.TryReadAdded(repository: checkout.Root, baseRevision: basis,
            head: null, pathspec: "*.cs", added: out var added, reason: out var reason), userMessage: reason);
        Assert.DoesNotContain(expected: "shorter.cs", collection: added.Keys);
        Assert.Equal(expected: [new CliGitDiff.LineRange(2, 2)], actual: added["single.cs"]);
        Assert.Equal(expected: [new CliGitDiff.LineRange(2, 2), new CliGitDiff.LineRange(4, 5)], actual: added["code.cs"]);

        // Even identical trees need a common ancestor. An empty diff would incorrectly clear the branch.
        var independent = checkout.Git("-c", "user.name=law", "-c", "user.email=law@example.invalid",
            "commit-tree", "HEAD^{tree}", "-m", "independent root").Trim();

        Assert.False(CliGitDiff.TryReadAdded(repository: checkout.Root, baseRevision: basis,
            head: independent, pathspec: "*.cs", added: out var unrelated, reason: out var refusal));
        Assert.Empty(unrelated);
        Assert.Contains(basis, refusal);
        Assert.Contains(independent, refusal);
    }

    // A repository's own configuration may name a command as its file-system monitor, and a verb may be reading one somebody
    // downloaded. The control runs git plainly, which does start it.
    [Fact]
    public async Task ARepositorysFileSystemMonitorIsNeverStarted() {
        using var checkout = new GitScratchCheckout();
        using var outside = new TemporaryDirectory(prefix: "puck-git-monitor-");
        var marker = outside.PathOf(name: "ran");
        var monitor = outside.WriteText(name: "monitor.sh", text: $"#!/bin/sh\necho ran > '{PuckPaths.Slashed(path: marker)}'\nexit 1\n");

        if (!OperatingSystem.IsWindows()) { File.SetUnixFileMode(mode: UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, path: monitor); }
        _ = checkout.Git("config", "core.fsmonitor", PuckPaths.Slashed(path: monitor));
        Assert.True(condition: CliGit.TryListFiles(paths: out _, reason: out var reason, repository: checkout.Root), userMessage: reason);
        Assert.Equal(actual: CliGit.Run(checkout.Root, "status", "--porcelain").ExitCode, expected: 0);
        Assert.False(condition: File.Exists(path: marker), userMessage: "the repository's own monitor ran");
        _ = await ChildProcess.RunAsync(arguments: ["-C", checkout.Root, "status", "--porcelain"], cancellationToken: TestContext.Current.CancellationToken, fileName: "git", input: string.Empty);
        Assert.True(condition: File.Exists(path: marker), userMessage: "the control never started the monitor, so the law proved nothing");
    }

    // The child is a real caller of CliGit whose operating-system stdin stays open throughout the verdict. An
    // ordinary test runner can start with stdin already closed, which would let the inherited-input defect pass.
    [Fact]
    public async Task GitReadsAnEmptyClosedInputWhenTheCallSuppliesNone() {
        // Keep the checkout's git init and config calls outside the child's input and timeout checks.
        using var checkout = new GitScratchCheckout();
        using var child = ChildProcess.StartRedirected(fileName: "dotnet", arguments: [
            typeof(CliGitLawTests).Assembly.Location,
            .. CliTestRun.Containing(name: $"{typeof(CliGitLawTests).FullName}.{nameof(OpenInputChildAsync)}"),
            "--explicit", "only", .. CliTestRun.SomeTestExecutes(),
        ]);
        using var input = child.StandardInput;
        using var release = new CancellationTokenSource();
        using var output = ChildProcess.OpenOutputReader(reader: child.StandardOutput, release: release.Token);
        using var errors = ChildProcess.OpenOutputReader(reader: child.StandardError, release: release.Token);
        var pumps = new[] { output.ReadToEndAsync(cancellationToken: TestContext.Current.CancellationToken), errors.ReadToEndAsync(cancellationToken: TestContext.Current.CancellationToken) };
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: TestContext.Current.CancellationToken);
        var completed = false;

        lifetime.CancelAfter(delay: TimeSpan.FromSeconds(seconds: 30));
        try {
            await input.WriteLineAsync(buffer: OpenInput.AsMemory(), cancellationToken: lifetime.Token);
            await input.WriteLineAsync(buffer: checkout.Root.AsMemory(), cancellationToken: lifetime.Token);
            await input.FlushAsync(cancellationToken: lifetime.Token);
            await child.WaitForExitAsync(cancellationToken: lifetime.Token);
            completed = true;
        } catch (OperationCanceledException) when (!TestContext.Current.CancellationToken.IsCancellationRequested) {
            // The parent owns the hang guard independently of the git boundary under test.
        } finally {
            try { if (!child.HasExited) { child.Kill(entireProcessTree: true); } } catch (InvalidOperationException) when (child.HasExited) { }
            await child.WaitForExitAsync(cancellationToken: CancellationToken.None);
        }
        var streams = await ChildProcess.DrainAfterExitAsync(
            pumps: pumps, release: release, clock: TimeProvider.System, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(condition: completed, userMessage: $"The child did not finish while its stdin stayed open.\n{streams[0]}\n{streams[1]}");
        Assert.True(condition: (child.ExitCode == 0), userMessage: $"The open-input child failed.\n{streams[0]}\n{streams[1]}");
    }
    // Selected only by the parent law, as ProcessTerminationTests selects its own child test host.
    [Fact(Explicit = true)]
    public async Task OpenInputChildAsync() {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: TestContext.Current.CancellationToken);

        lifetime.CancelAfter(delay: TimeSpan.FromSeconds(seconds: 10));
        Assert.True(condition: Console.IsInputRedirected);
        Assert.Equal(expected: OpenInput, actual: await Console.In.ReadLineAsync(cancellationToken: lifetime.Token));
        var repository = await Console.In.ReadLineAsync(cancellationToken: lifetime.Token);
        Assert.NotNull(@object: repository);

        var run = await CliGit.RunAsync(arguments: ["hash-object", "--stdin"], repository: repository,
            cancellationToken: lifetime.Token, timeout: TimeSpan.FromSeconds(seconds: 5));

        Assert.Equal(expected: 0, actual: run.ExitCode);
        Assert.Equal(expected: EmptyBlob, actual: run.Stdout.Trim());
        Assert.Equal(expected: EmptyBlob, actual: (await CliGit.CaptureAsync(arguments: ["hash-object", "--stdin"],
            repository: repository, cancellationToken: lifetime.Token)).Trim());
        Assert.Equal(expected: "8ab686eafeb1f44702738c8b0f24f2567c36da6d", actual: (await CliGit.RunAsync(
            arguments: ["hash-object", "--stdin"], input: "Hello, World!\n", repository: repository, cancellationToken: lifetime.Token)).Stdout.Trim());
    }
    [Fact]
    public async Task AGitCallThatOutlivesItsBoundIsKilledAndRefusedWithItsCommand() {
        using var checkout = new GitScratchCheckout();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token: TestContext.Current.CancellationToken);

        lifetime.CancelAfter(delay: TimeSpan.FromSeconds(seconds: 10));
        // An alias runs through git's shell, so the sleep is git's own child: the bound kills the whole tree.
        var refused = await Assert.ThrowsAsync<TimeoutException>(testCode: () => CliGit.RunAsync(
            arguments: ["-c", "alias.wait=!sleep 30", "wait"],
            repository: checkout.Root,
            cancellationToken: lifetime.Token,
            timeout: TimeSpan.FromSeconds(seconds: 2)
        ));

        Assert.Contains(expectedSubstring: $"git -C {checkout.Root} -c core.fsmonitor=false -c alias.wait=!sleep 30 wait", actualString: refused.Message);
        Assert.Contains(expectedSubstring: "did not exit within 00:00:02", actualString: refused.Message);
    }
}
