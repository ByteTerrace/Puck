using Puck.Testing;
using Xunit;

namespace Puck.Cli.Core.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="CommandPath"/> finds the program a shell would start for a name: the first
/// startable file along PATH, never one the operating system's own search reaches sooner.</summary>
public sealed class CommandPathLawTests {
    private static string Program(TemporaryDirectory directory, string name) {
        var path = directory.WriteText(name: name, text: "program");

        if (!OperatingSystem.IsWindows()) { File.SetUnixFileMode(mode: (UnixFileMode.UserRead | UnixFileMode.UserExecute), path: path); }
        return Path.GetFullPath(path: path);
    }

    [Fact]
    public void ABareNameIsTheFirstProgramAlongThePath() {
        using var directory = new TemporaryDirectory(prefix: "puck-command-path-law-");
        var suffix = (OperatingSystem.IsWindows() ? ".exe" : string.Empty);
        var system = Program(directory: directory, name: $"system/bash{suffix}");
        var chosen = Program(directory: directory, name: $"chosen/bash{suffix}");
        string Order(params string[] names) => string.Join(separator: Path.PathSeparator, values: names.Select(selector: name => directory.PathOf(name: name)));

        Assert.Equal(actual: CommandPath.Find(name: "bash", path: Order("absent", "chosen", "system")), expected: chosen);
        Assert.Equal(actual: CommandPath.Find(name: "bash", path: Order("system", "chosen")), expected: system);
        Assert.Null(@object: CommandPath.Find(name: "bash", path: Order("absent")));
        Assert.Null(@object: CommandPath.Find(name: "bash", path: null));
        // A path names its own file and never searches.
        Assert.Equal(actual: CommandPath.Find(name: directory.PathOf(name: "system/bash"), path: Order("chosen")), expected: system);
    }
    [Fact]
    public void WindowsTriesOnlyTheEndingsItCanStart() {
        if (!OperatingSystem.IsWindows()) { Assert.Skip(reason: "Only a Windows name omits its ending."); }

        using var directory = new TemporaryDirectory(prefix: "puck-command-path-law-");
        // npm's directory holds a shell script of the bare name beside the batch file every Windows shell runs.
        _ = Program(directory: directory, name: "node/npm");
        _ = Program(directory: directory, name: "node/npm.ps1");
        var batch = Program(directory: directory, name: "node/npm.cmd");
        var path = directory.PathOf(name: "node");

        Assert.Equal(actual: CommandPath.Find(name: "npm", path: path), expected: batch, ignoreCase: true);
        Assert.Equal(actual: CommandPath.Find(name: "npm.cmd", path: path), expected: batch, ignoreCase: true);
        Assert.True(condition: CommandPath.IsBatch(program: batch));
    }
    [Fact]
    public void AUnixNameSkipsAFileNobodyMayExecute() {
        if (OperatingSystem.IsWindows()) { Assert.Skip(reason: "Windows has no execute permission."); }

        using var directory = new TemporaryDirectory(prefix: "puck-command-path-law-");
        _ = directory.WriteText(name: "data/tool", text: "not a program");
        var tool = Program(directory: directory, name: "bin/tool");

        Assert.Equal(actual: CommandPath.Find(name: "tool", path: $"{directory.PathOf(name: "data")}:{directory.PathOf(name: "bin")}"), expected: tool);
    }
}
