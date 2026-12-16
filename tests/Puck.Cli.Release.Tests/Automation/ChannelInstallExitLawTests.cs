using Puck.Testing;
using Xunit;

namespace Puck.Cli.Release.Tests.Automation;

/// <summary>CONTRACT UNDER TEST: <c>puck channel install</c> tells a release that does not verify (exit 1) from a tree it
/// cannot read (exit 2); before, <c>world host fetch</c> exited 1 for both.</summary>
public sealed class ChannelInstallExitLawTests {
    [Fact]
    public void AnUnreadableTreeIsARefusal() {
        using var directory = new TemporaryDirectory(prefix: "puck-channel-install-");
        var (exitCode, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["channel", "install", directory.PathOf(name: "missing"), "--to", directory.PathOf(name: "install")]));

        Assert.True(condition: (exitCode == CliExit.Refused), userMessage: error);
        Assert.StartsWith(expectedStartString: "puck channel install: ", actualString: error, comparisonType: StringComparison.Ordinal);
    }
    /// <summary>The tree <c>channel publish</c> writes is unsigned until <c>channel push</c> signs it, so installing it
    /// is a release that does not verify.</summary>
    [Fact]
    public void AnUnsignedReleaseDoesNotVerify() {
        using var directory = new TemporaryDirectory(prefix: "puck-channel-install-");

        _ = directory.WriteText(name: "host/puck.txt", text: "a host release's payload\n");

        var published = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["channel", "publish", "--app", "puck.world.host", "--channel", "server", "--rid", "linux-x64",
            "--input", directory.PathOf(name: "host"), "--output", directory.PathOf(name: "tree"), "--release-version", "0.1.0"]));

        Assert.True(condition: (published.ExitCode == CliExit.Success), userMessage: published.Error);

        var (exitCode, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["channel", "install", directory.PathOf(name: "tree"), "--to", directory.PathOf(name: "install")]));

        Assert.True(condition: (exitCode == CliExit.Failed), userMessage: error);
        Assert.Contains(expectedSubstring: "unsigned", actualString: error, comparisonType: StringComparison.Ordinal);
    }
}
