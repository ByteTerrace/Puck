using Puck.Cli.Analysis;

using Xunit;

namespace Puck.Cli.Source.Tests;

/// <summary>
/// THE LAW: a question that cannot be answered as asked says what to ask instead. A path where a symbol belongs is refused
/// at once with the command that takes it; a name that matches nothing says so and names what is declared near it; and
/// <c>--quiet</c> and the exit codes say to a script what they always said: 0 found, 1 not found, 2 refused.
/// </summary>
public sealed class CodeQuestionLawTests {
    [Theory]
    [InlineData("references", "src/Puck.World")]
    [InlineData("references", "src\\Puck.World\\WorldClient.cs")]
    [InlineData("anatomy", "WorldClient.cs")]
    [InlineData("anatomy", "src/Puck.World/Puck.World.csproj")]
    public async Task APathGivenForASymbolIsRefusedWithTheCommandThatTakesIt(string verb, string path) {
        var (exit, output, error) = await ConsoleCapture.RunSplitAsync(run: () => SuiteRoot.InvokeAsync(args: [verb, path]));

        Assert.Equal(actual: exit, expected: 2);
        Assert.Empty(collection: output);
        Assert.StartsWith(actualString: error, expectedStartString: $"{verb}: {path.Replace(newChar: '/', oldChar: '\\')} is a path, and {verb} takes a symbol's name.");
        Assert.Contains(actualString: error, expectedSubstring: "'puck declarations ");
    }

    [Fact]
    public async Task ANameThatMatchesNothingNamesWhatIsDeclaredNearIt() {
        using var scratch = await CodeScratchSolution.CreateAsync();

        async Task<CodeAnswer> AskAsync(CodeQuery query) {
            var answer = await CodeQueries.AskAsync(cancellationToken: TestContext.Current.CancellationToken, inProcess: true, query: query);

            Assert.Equal(actual: answer.ExitCode, expected: 1);
            Assert.Empty(collection: answer.Output);
            Assert.Single(collection: answer.Messages);
            Assert.True(condition: answer.Coverage!.Whole);
            return answer;
        }

        Assert.Equal(actual: (await AskAsync(query: scratch.References(name: "Conter"))).Messages[0], expected: "nothing in the 4 projects searched is named Conter. The nearest declared: Counter (class Lib.Counter, src/Lib/Counter.cs:4).");
        Assert.Contains(actualString: (await AskAsync(query: scratch.References(name: "counter"))).Messages[0], expectedSubstring: "The nearest declared: Counter (");
        Assert.Contains(actualString: (await AskAsync(query: scratch.References(name: "Zzyzx"))).Messages[0], expectedSubstring: "no declared name is near it");
        Assert.Contains(actualString: (await AskAsync(query: scratch.References(name: "Counter.Next"))).Messages[0], expectedSubstring: "ask for Next, and narrow it with --containing Counter");
        Assert.Contains(actualString: (await AskAsync(query: scratch.References(kinds: new HashSet<string> { "enum" }, name: "Counter"))).Messages[0], expectedSubstring: "Counter is declared (class Lib.Counter, src/Lib/Counter.cs:4), but not as a kind asked for (enum).");
        Assert.Contains(actualString: (await AskAsync(query: scratch.Anatomy(every: false, "Conter"))).Messages[0], expectedSubstring: "The nearest declared: Counter (");
        // Neither a comment nor a string declares what it mentions.
        scratch.Write(name: "src/App/Mention.cs", text: "// Conters\npublic static class Mention { public const string Text = \"Contert\"; }\n");
        Assert.DoesNotContain(actualString: (await AskAsync(query: scratch.References(name: "Conter"))).Messages[0], expectedSubstring: "Contert");
    }

    [Fact]
    public void AnAnswerIsWrittenAsAVerbWritesIt() {
        var coverage = new CodeCoverage(Commit: null, Files: 0, Gaps: [], Loaded: 3, Notices: [], Projects: 3, State: "abc");

        (int Exit, string Output, string Error) Write(CodeAnswer answer, bool quiet) => ConsoleCapture.RunSplit(run: () => answer.Write(quiet: quiet, verb: "references"));

        var found = new CodeAnswer(Coverage: coverage, ExitCode: 0, Messages: [], Output: ["one", "two"]);
        var missing = new CodeAnswer(Coverage: coverage, ExitCode: 1, Messages: ["nothing is named X."], Output: []);

        Assert.Equal(actual: Write(answer: found, quiet: false), expected: (0, $"one{Environment.NewLine}two{Environment.NewLine}", $"references: 3 projects, source state abc.{Environment.NewLine}"));
        Assert.Equal(actual: Write(answer: missing, quiet: false), expected: (1, "", $"references: nothing is named X.{Environment.NewLine}references: 3 projects, source state abc.{Environment.NewLine}"));
        // A script reads the exit code alone; only a refusal, which is no verdict, still says why.
        Assert.Equal(actual: Write(answer: found, quiet: true), expected: (0, "", ""));
        Assert.Equal(actual: Write(answer: missing, quiet: true), expected: (1, "", ""));
        Assert.Equal(actual: Write(answer: CodeAnswer.Refuse(message: "why."), quiet: true), expected: (2, "", $"references: why.{Environment.NewLine}"));
        // What is missing is always said, and the answer never reads as whole.
        var partial = Write(answer: (found with { Coverage = (coverage with { Gaps = ["Lib: did not load"], Loaded = 2 }) }), quiet: false);

        Assert.Equal(actual: partial.Error, expected: $"references: missing: Lib: did not load{Environment.NewLine}references: only 2 of 3 projects, incomplete, source state abc.{Environment.NewLine}");
    }
}
