using Xunit;

namespace Puck.Cli.Tests;

/// <summary>Beside a verb that forwards every token to another tool (<c>puck bench kernels</c>, held by
/// <c>BenchKernelsCommandLawTests</c>), an ordinary verb of the composed tool still refuses an option-shaped token the
/// parser would hand an open value slot.</summary>
public sealed class MisspelledOptionLawTests {
    // An open value slot on an ordinary verb still refuses the option-shaped token the parser would hand it.
    [Fact]
    public void AnOptionShapedPathRequiresTheSeparator() {
        var root = PuckRootCommand.Create(clock: TimeProvider.System);
        var (exit, _, error) = ConsoleCapture.RunSplit(run: () =>
            ((CliRoot.Parse(args: ["format", "--chek"], root: root) is null) ? CliExit.Refused : CliExit.Success));

        Assert.Equal(expected: CliExit.Refused, actual: exit);
        Assert.Contains(actualString: error, expectedSubstring: "--chek");
        Assert.NotNull(@object: CliRoot.Parse(args: ["format", "--", "--chek"], root: root));
    }
}
