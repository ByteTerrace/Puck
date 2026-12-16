using Puck.Testing;
using Xunit;

namespace Puck.Cli.Worlds.Tests;

/// <summary>
/// The two scope queries over a <c>.puck</c> source share one exit contract: <c>puck eval</c> prints the value (0), an
/// expression that does not evaluate fails (1), and a source that does not parse has no scope to ask (2), as
/// <c>puck symbol</c> refuses it; <c>puck symbol</c> finds a declaration and its uses (0) or nothing (1).
/// </summary>
public sealed class EvalSymbolLawTests {
    private const string Source = "let base = 2\n\nlet doubled = base * 2\n";

    [Fact]
    public void EvalPrintsAValueFailsAnExpressionAndRefusesASourceWithNoScope() {
        using var scratch = new TemporaryDirectory(prefix: "puck-eval-");
        var source = scratch.WriteText(name: "scope.puck", text: Source);
        var broken = scratch.WriteText(name: "broken.puck", text: "let base = (\n");

        var (valueExit, value, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["eval", source, "doubled + 1"]));

        Assert.Equal(expected: 0, actual: valueExit);
        Assert.Equal(expected: "5", actual: value.Trim());
        Assert.Equal(expected: 1, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["eval", source, "missing + 1"])).ExitCode);
        Assert.Equal(expected: 2, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["eval", broken, "1"])).ExitCode);
        Assert.Equal(expected: 2, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["symbol", broken, "base"])).ExitCode);
    }
    [Fact]
    public void SymbolFindsADeclarationAndItsUses() {
        using var scratch = new TemporaryDirectory(prefix: "puck-symbol-");
        var source = scratch.WriteText(name: "scope.puck", text: Source);

        var (exit, output, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["symbol", source, "base", "--uses"]));
        var lines = output.Split(separator: '\n', options: (StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        Assert.Equal(expected: 0, actual: exit);
        Assert.Contains(collection: lines, filter: static line => (line.Contains(value: "scope.puck:1:", comparisonType: StringComparison.Ordinal) && line.Contains(value: " decl ", comparisonType: StringComparison.Ordinal) && line.EndsWith(value: " base", comparisonType: StringComparison.Ordinal)));
        Assert.Contains(collection: lines, filter: static line => (line.Contains(value: "scope.puck:3:", comparisonType: StringComparison.Ordinal) && line.Contains(value: " ref ", comparisonType: StringComparison.Ordinal) && line.EndsWith(value: " base", comparisonType: StringComparison.Ordinal)));
        Assert.Equal(expected: 1, actual: ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["symbol", source, "absent"])).ExitCode);
    }
}
