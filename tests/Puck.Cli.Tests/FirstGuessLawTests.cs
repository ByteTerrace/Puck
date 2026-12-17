using System.CommandLine;
using Xunit;

namespace Puck.Cli.Tests;

/// <summary>CONTRACT UNDER TEST: retired verbs refuse with real replacements, unknown verbs/options answer with
/// nearest or mapped guidance, and every registered help example parses cleanly.</summary>
public sealed class FirstGuessLawTests {
    private static Command? Resolve(Command root, IReadOnlyList<string> path) {
        var current = root;

        foreach (var segment in path) {
            current = current.Subcommands.FirstOrDefault(predicate: sub => string.Equals(a: sub.Name, b: segment, comparisonType: StringComparison.Ordinal));
            if (current is null) {
                return null;
            }
        }

        return current;
    }
    private static string[] SplitTokens(string commandLine) {
        var tokens = new List<string>();
        var current = new System.Text.StringBuilder();
        var inQuotes = false;
        var quoteChar = '\0';

        foreach (var ch in commandLine) {
            if (inQuotes) {
                if (ch == quoteChar) {
                    inQuotes = false;
                } else {
                    current.Append(value: ch);
                }
            } else if (ch is '"' or '\'') {
                inQuotes = true;
                quoteChar = ch;
            } else if (char.IsWhiteSpace(c: ch)) {
                if (current.Length > 0) {
                    tokens.Add(item: current.ToString());
                    current.Clear();
                }
            } else {
                current.Append(value: ch);
            }
        }

        if (current.Length > 0) {
            tokens.Add(item: current.ToString());
        }

        return [.. tokens];
    }

    // Law: every retired verb entry is unique, does not exist in the active command tree, and every named replacement
    // resolves to a real non-hidden command in PuckRootCommand.
    [Fact]
    public void EveryRetiredVerbPointsToARealCommandAndDoesNotCollideWithActiveCommands() {
        var root = PuckRootCommand.Create(clock: TimeProvider.System);
        var seen = new HashSet<string>(comparer: StringComparer.Ordinal);

        foreach (var entry in PuckRetiredVerbs.All) {
            var key = string.Join(separator: ' ', values: entry.Retired);

            Assert.True(condition: seen.Add(item: key), userMessage: $"Duplicate retired entry: '{key}'.");
            Assert.Null(@object: Resolve(path: entry.Retired, root: root));

            if (entry.Replacement is { } replacement) {
                var target = Resolve(path: replacement, root: root);

                Assert.NotNull(@object: target);
                Assert.False(condition: target.Hidden, userMessage: $"Replacement 'puck {string.Join(separator: ' ', values: replacement)}' is hidden.");
            }
        }
    }
    [InlineData(new[] { "docs", "links" }, "puck docs links was replaced by 'puck docs check'.")]
    [InlineData(new[] { "docs", "links", "--help" }, "puck docs links was replaced by 'puck docs check'.")]
    [InlineData(new[] { "schema", "--check" }, "puck schema was replaced by 'puck generate schema'.")]
    [InlineData(new[] { "host", "load" }, "puck host load was replaced by 'puck lease load'.")]
    [InlineData(new[] { "lanes" }, "puck lanes was replaced by 'puck worktrees status'.")]
    [InlineData(new[] { "benchmark" }, "puck benchmark was replaced by 'puck bench route'.")]
    [InlineData(new[] { "laws" }, "puck laws was removed.")]
    [Theory]
    public void RetiredVerbsRefuseWithTheirReplacementOrRemovalNotice(string[] args, string expected) {
        var root = PuckRootCommand.Create(clock: TimeProvider.System);

        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: args, root: root));

        Assert.Equal(actual: exit, expected: CliExit.Refused);
        Assert.Contains(actualString: error, expectedSubstring: expected);
    }
    [InlineData(new[] { "format", "--chek" }, "Unrecognized option '--chek'. Did you mean '--check'?")]
    [InlineData(new[] { "compile", "a.puck", "-o", "b.json" }, "Unrecognized option '-o'. Use '--output' instead.")]
    [InlineData(new[] { "compile", "a.puck", "--out", "b.json" }, "Unrecognized option '--out'. Use '--output' instead.")]
    [InlineData(new[] { "help" }, "Use 'puck --help' or 'puck <verb> --help'.")]
    [InlineData(new[] { "formt" }, "Did you mean 'puck format'?")]
    [InlineData(new[] { "lease", "lst" }, "Did you mean 'puck lease list'?")]
    [Theory]
    public void MisspelledOrForeignTokensReceiveActionableGuidance(string[] args, string expected) {
        var root = PuckRootCommand.Create(clock: TimeProvider.System);

        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: args, root: root));

        Assert.Equal(actual: exit, expected: CliExit.Refused);
        Assert.Contains(actualString: error, expectedSubstring: expected);
    }
    [Fact]
    public void EveryRegisteredHelpExampleParsesCleanly() {
        var root = PuckRootCommand.Create(clock: TimeProvider.System);

        void Walk(Command command) {
            if (CliHelp.ExamplesOf(command: command) is { } examples) {
                Assert.NotEmpty(collection: examples);

                foreach (var example in examples) {
                    Assert.StartsWith(actualString: example, comparisonType: StringComparison.Ordinal, expectedStartString: "puck ");

                    var tokens = SplitTokens(commandLine: example);
                    var parse = root.Parse(args: tokens[1..]);

                    Assert.Empty(collection: CliRoot.UsageErrors(result: parse));
                }
            }

            foreach (var sub in command.Subcommands) {
                Walk(command: sub);
            }
        }

        Walk(command: root);
    }
    [Fact]
    public void TheTopHelpVerbsLeadWithExamples() {
        var root = PuckRootCommand.Create(clock: TimeProvider.System);
        string[][] targets = [
            ["compile"],
            ["lease"],
            ["test"],
            ["format"],
            ["search"],
            ["mesh", "audit"],
            ["references"],
        ];

        foreach (var path in targets) {
            var command = Resolve(path: path, root: root);

            Assert.NotNull(@object: command);
            Assert.NotEmpty(collection: (CliHelp.ExamplesOf(command: command) ?? []));

            var (exit, output, _) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: [.. path, "--help"], root: root));

            Assert.Equal(actual: exit, expected: CliExit.Success);

            var examplesIndex = output.IndexOf(comparisonType: StringComparison.Ordinal, value: "Examples:");
            var usageIndex = output.IndexOf(comparisonType: StringComparison.Ordinal, value: "Usage:");

            Assert.True(condition: (examplesIndex >= 0), userMessage: $"'puck {string.Join(separator: ' ', values: path)} --help' lacks Examples:");
            Assert.True(condition: (usageIndex > examplesIndex), userMessage: $"'puck {string.Join(separator: ' ', values: path)} --help' does not lead with Examples: before Usage:");
        }
    }
}
