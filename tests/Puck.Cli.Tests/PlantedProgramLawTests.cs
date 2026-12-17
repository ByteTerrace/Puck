using Puck.Abstractions;
using Puck.Testing;
using Xunit;

namespace Puck.Cli.Tests;

/// <summary>CONTRACT UNDER TEST: a verb run inside a downloaded folder starts the installed <c>git</c>, not a program of that
/// name the folder carries. Windows and .NET both look for a bare name in the current directory before <c>PATH</c>, so the
/// law runs the real <c>puck</c> process there (<see cref="ChildProcess"/>).</summary>
public sealed class PlantedProgramLawTests {
    [Fact]
    public async Task AFoldersOwnGitIsNeverStarted() {
        using var folder = new TemporaryDirectory(prefix: "puck-planted-program-");

        GitScratchCheckout.Initialize(repository: folder.RootPath);
        _ = folder.WriteText(name: "Puck.slnx", text: "<Solution />");
        _ = Directory.CreateDirectory(path: folder.PathOf(name: ".claude/skills"));
        _ = Directory.CreateDirectory(path: folder.PathOf(name: ".githooks"));
        // A program that cannot run on Windows, where starting it is itself the failure, and one that leaves a marker
        // elsewhere.
        var planted = folder.WriteText(name: (OperatingSystem.IsWindows() ? "git.exe" : "git"), text: "#!/bin/sh\ntouch \"$(dirname \"$0\")/marker\"\n");

        if (!OperatingSystem.IsWindows()) { File.SetUnixFileMode(mode: UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, path: planted); }
        var setup = await ChildProcess.RunAsync(
            arguments: [CliPaths.Tool, "setup", "--check"],
            cancellationToken: TestContext.Current.CancellationToken,
            // Some shells set this, agents' among them, and Windows then skips the current directory by itself. An ordinary
            // terminal does not.
            environment: new Dictionary<string, string?> { ["NoDefaultCurrentDirectoryInExePath"] = null },
            fileName: "dotnet",
            input: string.Empty,
            workingDirectory: folder.RootPath
        );

        // Only the installed git can say that this repository sets no core.hooksPath.
        Assert.Contains(actualString: setup.Stderr, expectedSubstring: "is not set, so the tracked hooks in .githooks do not run");
        Assert.Equal(actual: setup.ExitCode, expected: CliExit.Failed);
        Assert.False(condition: File.Exists(path: folder.PathOf(name: "marker")));
    }
}
