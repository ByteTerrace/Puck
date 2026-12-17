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
    public void RegexpQuotesAnOptionShapedPatternAndOnlyThatValue() {
        using var scratch = FixtureTree();
        var file = scratch.WriteText(name: "flags.txt", text: "--path\n--help\n-F\nother\n");

        var (exit, output, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "-F", "-e", "--path", "--regexp=--help", "-e", "-F", file]));

        Assert.True(condition: (exit == 0), userMessage: error);
        Assert.Contains(actualString: output, expectedSubstring: ":--path");
        Assert.Contains(actualString: output, expectedSubstring: ":--help");
        Assert.Contains(actualString: output, expectedSubstring: ":-F");
        Assert.DoesNotContain(actualString: output, expectedSubstring: "other");

        var (bad, _, refusal) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "-e", "--path", "--max-reslts", "2", file]));

        Assert.Equal(actual: bad, expected: 2);
        Assert.Contains(actualString: refusal, expectedSubstring: "Did you mean '--max-results'?");
        Assert.DoesNotContain(actualString: refusal, expectedSubstring: "Unrecognized option '--path'");
    }
    [Fact]
    public void ZeroLimitsEmptyFilesAndZeroWidthMatchesDoNotProducePhantomLines() {
        using var scratch = FixtureTree();
        var empty = scratch.WriteText(name: "empty.txt", text: "");
        var file = scratch.WriteText(name: "full.txt", text: "abc\nabc\n");

        foreach (var mode in new[] { "-v", "-vc", "-vl" }) {
            var (emptyExit, emptyOutput, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", mode, "abc", empty]));

            Assert.Equal(actual: emptyExit, expected: 1);
            Assert.Empty(collection: emptyOutput);
        }
        var (zeroExit, zeroOutput, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "-m", "0", "abc", file]));

        Assert.Equal(actual: zeroExit, expected: 1);
        Assert.Empty(collection: zeroOutput);

        var (anchorExit, anchorOutput, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "-o", "^", file]));

        Assert.Equal(actual: anchorExit, expected: 0);
        Assert.Empty(collection: anchorOutput);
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

        var wildcard = Path.Combine(path1: scratch.RootPath, path2: "src/*/*");

        var (filterExit, filtered, _) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "--files", "-g", "*.txt", "--not", "Beta", wildcard, dirGlob]));

        Assert.Equal(actual: filterExit, expected: 0);
        Assert.EndsWith(expectedEndString: "One.txt", actualString: Assert.Single(collection: filtered.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n')).TrimEnd());

        var missingGlob = Path.Combine(path1: scratch.RootPath, path2: "src/Nope*.cs");

        var (missExit, _, missErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "x", missingGlob]));

        Assert.Equal(actual: missExit, expected: 2);
        Assert.Contains(actualString: missErr, expectedSubstring: "no files or directories match glob");
        var (wrongMode, _, hint) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "--files", "class.*Root", scratch.RootPath]));

        Assert.Equal(actual: wrongMode, expected: 2);
        Assert.Contains(actualString: hint, expectedSubstring: "--files-with-matches");
    }
    [Fact]
    public void AlternativesRestartAfterTheSelectedMatchInBothEngines() {
        using var scratch = FixtureTree();
        var file = scratch.WriteText(name: "overlap.txt", text: "Xaaa\n");

        foreach (var pair in new[] { ("Xa", "aa"), ("(X)a", @"(a)\1") }) {
            var (exit, output, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "-o", "-e", pair.Item1, "-e", pair.Item2, file]));

            Assert.True(condition: (exit == 0), userMessage: error);
            Assert.Collection(output.Split(options: StringSplitOptions.RemoveEmptyEntries, separator: '\n'),
                line => Assert.EndsWith(expectedEndString: ":Xa", actualString: line.TrimEnd()),
                line => Assert.EndsWith(expectedEndString: ":aa", actualString: line.TrimEnd()));
        }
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

        var (unionExit, unionOut, unionErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", @"alpha(?= one)|(?<=beta )two", file]));

        Assert.Equal(actual: unionExit, expected: 0);
        Assert.Contains(actualString: unionOut, expectedSubstring: "alpha one");
        Assert.Contains(actualString: unionOut, expectedSubstring: "beta two");
        Assert.DoesNotContain(actualString: unionOut, expectedSubstring: "alpha three");
        Assert.Contains(actualString: unionErr, expectedSubstring: "running with .NET regex engine");

        var (lookExit, lookOut, lookErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "(\\w+) \\1", dupFile]));

        Assert.Equal(actual: lookExit, expected: 0);
        Assert.Contains(actualString: lookOut, expectedSubstring: "echo echo");
        Assert.Contains(actualString: lookErr, expectedSubstring: "running with .NET regex engine");

        var (badExit, _, badErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", "Foo(", file]));

        Assert.Equal(actual: badExit, expected: 2);
        Assert.Contains(actualString: badErr, expectedSubstring: "-F / --fixed-strings");
    }
    // grep's 'A\|B' keeps rg's meaning (a literal bar), and an empty answer names the alternation it likely meant.
    [Fact]
    public void AGrepEscapedBarKeepsItsLiteralMeaningAndAnEmptyAnswerNamesTheAlternation() {
        using var scratch = FixtureTree();
        var file = Path.Combine(path1: scratch.RootPath, path2: "src/Alpha/One.txt");
        var bars = scratch.WriteText(name: "bars.txt", text: "gamma|delta\n");

        var (missExit, missOut, missErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", @"gamma\|beta two", file]));

        Assert.Equal(actual: missExit, expected: 1);
        Assert.Empty(collection: missOut);
        Assert.Contains(actualString: missErr, expectedSubstring: "For alternation, write 'gamma|beta two'.");

        var (literalExit, literalOut, literalErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["search", @"gamma\|delta", bars]));

        Assert.Equal(actual: literalExit, expected: 0);
        Assert.Contains(actualString: literalOut, expectedSubstring: "gamma|delta");
        Assert.DoesNotContain(actualString: literalErr, expectedSubstring: "alternation");

        foreach (var args in new[] { new[] { "search", "-F", @"gamma\|beta", file }, ["search", "-q", @"gamma\|beta", file], ["search", @"[\|]x\\|zzz", file] }) {
            var (exit, _, error) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: args));

            Assert.Equal(actual: exit, expected: 1);
            Assert.DoesNotContain(actualString: error, expectedSubstring: "alternation");
        }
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

        var (refExit, _, refErr) = ConsoleCapture.RunSplit(run: () => SuiteRoot.Invoke(args: ["references", "--symbol", "WorldPlacement", "-M", "30"]));

        Assert.Equal(actual: refExit, expected: 2);
        Assert.Contains(actualString: refErr, expectedSubstring: "Pass the symbol name positionally");
        Assert.Contains(actualString: refErr, expectedSubstring: "no result cap");
        Assert.DoesNotContain(actualString: refErr, expectedSubstring: "Unrecognized command or argument");
    }
}
