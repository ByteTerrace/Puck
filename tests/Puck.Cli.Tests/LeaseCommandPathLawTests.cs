using Puck.Testing;
using Xunit;

namespace Puck.Cli.Tests;

/// <summary>CONTRACT UNDER TEST: the program <c>puck lease</c> starts is the one its caller's PATH names first. Windows
/// and .NET both search elsewhere before PATH, which once ran <c>bash</c> from Git Bash as WSL's.</summary>
public sealed class LeaseCommandPathLawTests {
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<Puck.Abstractions.ChildProcessResult> Lease(string checkout, string first, params string[] command) =>
        await Puck.Abstractions.ChildProcess.RunAsync(
            arguments: [CliPaths.Tool, "lease", "build", "--holder", "path-law", "--", .. command],
            cancellationToken: Token,
            environment: new Dictionary<string, string?> { ["PATH"] = $"{first}{Path.PathSeparator}{Environment.GetEnvironmentVariable(variable: "PATH")}" },
            fileName: "dotnet",
            input: string.Empty,
            timeout: TestLiveness.Bound,
            workingDirectory: checkout
        );

    [Fact]
    public async Task AWrappedCommandIsTheProgramItsCallersPathNamesFirst() {
        using var tree = new GitScratchCheckout();
        using var directory = new TemporaryDirectory(prefix: "puck-lease-path-law-");
        string[] command;

        tree.Write("Puck.slnx", "<Solution />");
        _ = tree.Commit(message: "checkout");
        if (OperatingSystem.IsWindows()) {
            // A command interpreter under the name of a program System32 also holds. System32's refuses these arguments with 2.
            File.Copy(destFileName: directory.PathOf(name: "where.exe"), sourceFileName: Environment.GetEnvironmentVariable(variable: "ComSpec")!);
            command = ["where", "/d", "/c", "exit 7"];
        } else {
            void Script(string path, int exitCode) {
                File.WriteAllText(contents: $"#!/bin/sh\nexit {exitCode}\n", path: path);
                File.SetUnixFileMode(mode: (UnixFileMode.UserRead | UnixFileMode.UserExecute), path: path);
            }
            // .NET alone would start the working directory's.
            Script(exitCode: 3, path: Path.Combine(path1: tree.Root, path2: "path-law-tool"));
            Script(exitCode: 7, path: directory.PathOf(name: "path-law-tool"));
            command = ["path-law-tool"];
        }

        var run = await Lease(checkout: tree.Root, command: command, first: directory.RootPath);

        Assert.True(condition: (run.ExitCode == 7), userMessage: $"exit {run.ExitCode}: {run.Stdout}\n{run.Stderr}");
    }
    [Fact]
    public async Task ACommandThatCannotStartIsRefusedBeforeTheQueue() {
        using var tree = new GitScratchCheckout();
        using var directory = new TemporaryDirectory(prefix: "puck-lease-path-law-");

        tree.Write("Puck.slnx", "<Solution />");
        _ = tree.Commit(message: "checkout");
        var missing = await Lease(checkout: tree.Root, command: ["path-law-absent"], first: directory.RootPath);

        Assert.Equal(expected: CliExit.Refused, actual: missing.ExitCode);
        Assert.Contains(expectedSubstring: "no program on PATH has this name", actualString: missing.Stderr, comparisonType: StringComparison.Ordinal);
        Assert.False(condition: Directory.Exists(path: Path.Combine(path1: tree.Root, path2: ".claude/leases")));
        if (!OperatingSystem.IsWindows()) { return; }

        _ = directory.WriteText(name: "path-law-batch.cmd", text: "@exit /b 7\r\n");
        Assert.Equal(expected: 7, actual: (await Lease(checkout: tree.Root, command: ["path-law-batch", "two words"], first: directory.RootPath)).ExitCode);
        var reparsed = await Lease(checkout: tree.Root, command: ["path-law-batch", "a&b"], first: directory.RootPath);

        Assert.Equal(expected: CliExit.Refused, actual: reparsed.ExitCode);
        Assert.Contains(expectedSubstring: "cmd.exe would reinterpret", actualString: reparsed.Stderr, comparisonType: StringComparison.Ordinal);
    }
}
