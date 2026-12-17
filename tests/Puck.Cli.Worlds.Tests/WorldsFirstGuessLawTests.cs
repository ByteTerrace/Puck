using Puck.Testing;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>CONTRACT UNDER TEST: <c>lint</c> accepts multiple paths and globs, <c>mesh audit</c> and <c>creation stats</c>
/// accept a positional world path alongside <c>--world</c>, <c>mesh audit --top 0</c> is valid, and <c>library</c> /
/// <c>shaders</c> point <c>--check</c> / <c>check</c> guesses to <c>puck generate</c>.</summary>
public sealed class WorldsFirstGuessLawTests {
    private const string BrokenPuck = "schema: \"puck.world.definition.v1\"\n\nhost {\n  when\n";
    private const string CleanWorld = "schema: \"puck.world.definition.v1\"\n\ndocumentId: \"fg-clean\"\n";

    [Fact]
    public void LintAcceptsMultiplePathsAndGlobsAndStillRefusesNonPuckFiles() {
        using var scratch = new TemporaryDirectory(prefix: "puck-lint-fg-");
        var a = scratch.WriteText(name: "a.puck", text: CleanWorld);
        var b = scratch.WriteText(name: "b.puck", text: CleanWorld);
        var bad = scratch.WriteText(name: "note.txt", text: "not puck\n");

        var (okExit, _, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["lint", a, b]));

        Assert.Equal(actual: okExit, expected: CliExit.Success);

        var (refuseExit, _, refuseErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["lint", a, bad]));

        Assert.Equal(actual: refuseExit, expected: CliExit.Refused);
        Assert.Contains(actualString: refuseErr, expectedSubstring: "is not a .puck source");

        scratch.WriteText(name: "broken.puck", text: BrokenPuck);

        var (globExit, _, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["lint", Path.Combine(path1: scratch.RootPath, path2: "*.puck")]));

        Assert.Equal(actual: globExit, expected: CliExit.Failed);
    }
    [Fact]
    public void MeshAuditAndCreationStatsAcceptPositionalWorldAndZeroTop() {
        using var scratch = new TemporaryDirectory(prefix: "puck-world-fg-");
        var world = scratch.WriteText(name: "empty.puck", text: CleanWorld);

        // An empty world with no mesh groups exercises argument parsing + --top 0 + document load without needing GPU or bakes.
        var (missingExit, _, missingErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["mesh", "audit"]));

        Assert.Equal(actual: missingExit, expected: CliExit.Refused);
        Assert.Contains(actualString: missingErr, expectedSubstring: "A world document is required");

        var (bothExit, _, bothErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["mesh", "audit", world, "--world", world]));

        Assert.Equal(actual: bothExit, expected: CliExit.Refused);
        Assert.Contains(actualString: bothErr, expectedSubstring: "not both");

        var auditParse = SuiteRoot.Create().Parse(args: ["mesh", "audit", world, "--top", "0"]);

        Assert.Empty(collection: CliRoot.UsageErrors(result: auditParse));

        var (statsExit, _, statsErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["creation", "stats", world]));

        // CleanWorld declares no creation prototypes, so stats reaches RunStats and refuses with that message rather than usage error.
        Assert.Equal(actual: statsExit, expected: CliExit.Refused);
        Assert.Contains(actualString: statsErr, expectedSubstring: "declares no prototype carrying a creation document");
    }
    [Fact]
    public void LibraryAndShadersGuideCheckGuessesToGenerate() {
        var (libExit, _, libErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["library", "--check"]));

        Assert.Equal(actual: libExit, expected: CliExit.Refused);
        Assert.Contains(actualString: libErr, expectedSubstring: "puck generate library --check");

        var (shExit, _, shErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["shaders", "check"]));

        Assert.Equal(actual: shExit, expected: CliExit.Refused);
        Assert.Contains(actualString: shErr, expectedSubstring: "puck generate shaders --check");
    }
}
