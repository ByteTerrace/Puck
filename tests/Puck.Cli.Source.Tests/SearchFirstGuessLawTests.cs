using Puck.Testing;
using Xunit;

namespace Puck.Cli.Source.Tests;

/// <summary>CONTRACT UNDER TEST: <c>puck search</c> honors <c>-e</c>, <c>-m</c>, <c>-w</c>, <c>-o</c>, <c>-v</c>, expands
/// path globs itself, falls back to the .NET regex engine with a notice when Resharp cannot compile a pattern, and
/// answers foreign options and misplaced symbol names with actionable guidance.</summary>
public sealed class SearchFirstGuessLawTests {
    private static TemporaryDirectory FixtureTree() {
        var scratch = new TemporaryDirectory(prefix: "puck-search-fg-");

        scratch.WriteText(name: "src/Alpha/One.txt", text: "alpha one\nbeta two\nalpha three\nalphaBeta\n");
        scratch.WriteText(name: "src/Alpha/Two.cs", text: "class AlphaTwo { void Run() { var x = 1; var y = 2; } }\n");
        scratch.WriteText(name: "src/Beta/Three.txt", text: "gamma\ndelta\n");
        scratch.WriteText(name: "src/Root.cs", text: "class RootClass {}\n");

        return scratch;
    }

    [Fact]
    public void RepeatableRegexpMaxCountWordOnlyMatchingAndInvertMatchFollowRipgrepSemantics() {
        using var scratch = FixtureTree();

        var (eExit, eOut, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "-e", "gamma", "-e", "alphaBeta", scratch.RootPath]));

        Assert.Equal(actual: eExit, expected: 0);
        Assert.Contains(actualString: eOut, expectedSubstring: "alphaBeta");
        Assert.Contains(actualString: eOut, expectedSubstring: "gamma");

        var (mExit, mOut, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "-m", "1", "alpha", Path.Combine(path1: scratch.RootPath, path2: "src/Alpha/One.txt")]));

        Assert.Equal(actual: mExit, expected: 0);
        Assert.Single(collection: mOut.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n'));

        var (wExit, wOut, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "-w", "alpha", Path.Combine(path1: scratch.RootPath, path2: "src/Alpha/One.txt")]));

        Assert.Equal(actual: wExit, expected: 0);
        Assert.Contains(actualString: wOut, expectedSubstring: "alpha one");
        Assert.DoesNotContain(actualString: wOut, expectedSubstring: "alphaBeta");

        var (oExit, oOut, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "-o", "alpha|beta", Path.Combine(path1: scratch.RootPath, path2: "src/Alpha/One.txt")]));

        Assert.Equal(actual: oExit, expected: 0);

        var oLines = oOut.ReplaceLineEndings(replacementText: "\n").Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n');

        Assert.Equal(expected: 4, actual: oLines.Length);
        Assert.All(collection: oLines, action: line => Assert.True(condition: (line.EndsWith(comparisonType: StringComparison.Ordinal, value: ":alpha") || line.EndsWith(comparisonType: StringComparison.Ordinal, value: ":beta"))));

        var (vExit, vOut, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "-v", "alpha", Path.Combine(path1: scratch.RootPath, path2: "src/Alpha/One.txt")]));

        Assert.Equal(actual: vExit, expected: 0);
        Assert.Contains(actualString: vOut, expectedSubstring: "beta two");
        Assert.DoesNotContain(actualString: vOut, expectedSubstring: "alpha one");
    }
    [Fact]
    public void PathGlobsExpandInProcessAndEmptyGlobsExitTwo() {
        using var scratch = FixtureTree();

        var dirGlob = Path.Combine(path1: scratch.RootPath, path2: "src/Alp*");

        var (dirExit, dirOut, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "AlphaTwo", dirGlob]));

        Assert.Equal(actual: dirExit, expected: 0);
        Assert.Contains(actualString: dirOut, expectedSubstring: "Two.cs");

        var recursiveGlob = Path.Combine(path1: scratch.RootPath, path2: "src/**/*.cs");

        var (recExit, recOut, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "--files", recursiveGlob]));

        Assert.Equal(actual: recExit, expected: 0);
        Assert.Contains(actualString: recOut, expectedSubstring: "Root.cs");
        Assert.Contains(actualString: recOut, expectedSubstring: "Two.cs");
        Assert.DoesNotContain(actualString: recOut, expectedSubstring: "One.txt");

        var missingGlob = Path.Combine(path1: scratch.RootPath, path2: "src/Nope*.cs");

        var (missExit, _, missErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "x", missingGlob]));

        Assert.Equal(actual: missExit, expected: 2);
        Assert.Contains(actualString: missErr, expectedSubstring: "no files or directories match glob");
    }
    [Fact]
    public void ResharpUnsupportedPatternsFallBackToDotNetEngineWithNotice() {
        using var scratch = FixtureTree();
        var file = Path.Combine(path1: scratch.RootPath, path2: "src/Alpha/One.txt");
        var dupFile = scratch.WriteText(name: "dup.txt", text: "echo echo\nhello world\n");

        var (borderExit, borderOut, borderErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "\\b.*\\b", file]));

        Assert.Equal(actual: borderExit, expected: 0);
        Assert.Contains(actualString: borderOut, expectedSubstring: "alpha one");
        Assert.Contains(actualString: borderErr, expectedSubstring: "running with .NET regex engine");

        var (lookExit, lookOut, lookErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "(\\w+) \\1", dupFile]));

        Assert.Equal(actual: lookExit, expected: 0);
        Assert.Contains(actualString: lookOut, expectedSubstring: "echo echo");
        Assert.Contains(actualString: lookErr, expectedSubstring: "running with .NET regex engine");

        var (badExit, _, badErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "Foo(", file]));

        Assert.Equal(actual: badExit, expected: 2);
        Assert.Contains(actualString: badErr, expectedSubstring: "-F / --fixed-strings");
    }
    [Fact]
    public void ForeignOptionsFilesMisuseAndDeclarationsPositionalSymbolReceiveGuidance() {
        using var scratch = FixtureTree();

        var (filesExit, _, filesErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "--files", "AlphaTwo"]));

        Assert.Equal(actual: filesExit, expected: 2);
        Assert.Contains(actualString: filesErr, expectedSubstring: "-l' / '--files-with-matches'");

        var (pathFlagExit, _, pathFlagErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "Foo", "--path", scratch.RootPath]));

        Assert.Equal(actual: pathFlagExit, expected: 2);
        Assert.Contains(actualString: pathFlagErr, expectedSubstring: "Pass paths positionally");

        var (declExit, _, declErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["declarations", "WorldPlacement"]));

        Assert.Equal(actual: declExit, expected: 2);
        Assert.Contains(actualString: declErr, expectedSubstring: "puck declarations --name WorldPlacement");

        var (exactExit, _, exactErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["declarations", scratch.RootPath, "--exact"]));

        Assert.Equal(actual: exactExit, expected: 2);
        Assert.Contains(actualString: exactErr, expectedSubstring: "drop '--exact'");

        var (refExit, _, refErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["references", "--symbol", "WorldPlacement"]));

        Assert.Equal(actual: refExit, expected: 2);
        Assert.Contains(actualString: refErr, expectedSubstring: "Pass the symbol name positionally");
    }
}
