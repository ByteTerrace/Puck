using Puck.Cli.Look;
using Xunit;

namespace Puck.Cli.Runs.Tests;

/// <summary>
/// <c>puck look</c> passes only a whole look: a camera that yielded no still, or a reference reading outside its
/// tolerance or without a verdict, fails it even when other stills were written; a document it cannot read refuses
/// before any World is touched.
/// </summary>
public sealed class LookVerdictLawTests {
    [Fact]
    public void AMissingStillOrAReadingThatDidNotHoldFailsTheLook() {
        Assert.Equal(expected: 0, actual: ConsoleCapture.Run(run: static () => LookCommand.Verdict(judged: [], missed: [])).ExitCode);
        Assert.Equal(expected: 1, actual: ConsoleCapture.Run(run: static () => LookCommand.Verdict(judged: [], missed: ["overlook"])).ExitCode);
        Assert.Equal(expected: 1, actual: ConsoleCapture.Run(run: static () => LookCommand.Verdict(judged: ["overlook"], missed: [])).ExitCode);
    }
    [Fact]
    public void AnUnreadableDocumentIsARefusal() {
        var missing = Path.Combine(path1: Path.GetTempPath(), path2: $"puck-look-{Guid.NewGuid():N}.puck");
        var (exit, output) = ConsoleCapture.Run(run: () => SuiteRoot.Invoke(args: ["look", missing, "--attach", "0"]));

        Assert.True(condition: (exit == 2), userMessage: output);
        Assert.Contains(expectedSubstring: Path.GetFileName(path: missing), actualString: output);
    }
}
