using System.CommandLine;
using Puck.Cli.Analysis;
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
            Assert.True(condition: CliGuidance.TryMatchRetired(args: entry.Retired, root: root, message: out var refusal), userMessage: key);
            Assert.StartsWith(actualString: refusal, comparisonType: StringComparison.Ordinal, expectedStartString: $"puck {key} was ");

            if (entry.Replacement is { } replacement) {
                var target = Resolve(path: replacement, root: root);

                Assert.NotNull(@object: target);
                Assert.Contains(expectedSubstring: $"'puck {string.Join(separator: ' ', values: replacement)}'", actualString: refusal);
                Assert.False(condition: target.Hidden, userMessage: $"Replacement 'puck {string.Join(separator: ' ', values: replacement)}' is hidden.");
            }
        }
    }
    [InlineData(new[] { "docs", "links" }, "puck docs links was replaced by 'puck docs check'.")]
    [InlineData(new[] { "library", "reference", "--check" }, "puck generate library --check")]
    [InlineData(new[] { "docs", "links", "--help" }, "puck docs links was replaced by 'puck docs check'.")]
    [InlineData(new[] { "schema", "--check" }, "puck schema was replaced by 'puck generate schema'.")]
    [InlineData(new[] { "host", "load" }, "puck host load was replaced by 'puck lease load'.")]
    [InlineData(new[] { "world", "release", "status" }, "puck world release was replaced by 'puck deployment status'.")]
    [InlineData(new[] { "world", "probe" }, "puck world probe was replaced by 'puck silo probe'.")]
    [InlineData(new[] { "evals", "run" }, "puck evals was removed.")]
    [InlineData(new[] { "shaders", "function-memory" }, "puck shaders function-memory was removed.")]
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
    [InlineData(new[] { "compile", "a.puck", "--validate" }, "puck lint <path>...")]
    [InlineData(new[] { "compile", "--tree", "worlds" }, "puck assemble worlds --tree")]
    [InlineData(new[] { "help" }, "Use 'puck --help' or 'puck <verb> --help'.")]
    [InlineData(new[] { "help", "mesh", "audit" }, "Run 'puck mesh audit --help' for usage.")]
    [InlineData(new[] { "help", "docs", "links" }, "Run 'puck docs check --help' for usage.")]
    [InlineData(new[] { "formt" }, "Did you mean 'puck format'?")]
    [InlineData(new[] { "lease", "lst" }, "Did you mean 'puck lease list'?")]
    [Theory]
    public void MisspelledOrForeignTokensReceiveActionableGuidance(string[] args, string expected) {
        var root = PuckRootCommand.Create(clock: TimeProvider.System);

        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: args, root: root));

        Assert.Equal(actual: exit, expected: CliExit.Refused);
        Assert.Contains(actualString: error, expectedSubstring: expected);
    }
    // A suggestion is a typo's correction. A short option's other case means something else in the tool it came from
    // (rg -S smart case is not -s span mode; grep -L lists the files -l omits), and a short name two edits from a verb is
    // another word, not a misspelling of it.
    [InlineData(new[] { "search", "-S", "x" }, "option '-S'", "Did you mean")]
    [InlineData(new[] { "search", "-L", "x" }, "option '-L'", "Did you mean")]
    [InlineData(new[] { "search", "-b", "x" }, "option '-b'", "Did you mean")]
    [InlineData(new[] { "search", "--sort", "path", "x" }, "option '--sort'", "'--not'")]
    [InlineData(new[] { "find", "x" }, "command 'find'", "'puck lint'")]
    [InlineData(new[] { "steps" }, "command 'steps'", "'puck deps'")]
    [Theory]
    public void NeighboursThatMeanSomethingElseAreNeverSuggested(string[] args, string refused, string forbidden) {
        var root = PuckRootCommand.Create(clock: TimeProvider.System);

        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: args, root: root));

        Assert.Equal(actual: exit, expected: CliExit.Refused);
        Assert.Contains(actualString: error, expectedSubstring: $"Unrecognized {refused}.");
        Assert.DoesNotContain(actualString: error, expectedSubstring: forbidden);
    }
    [Fact]
    public void AFormerLibrarySubcommandCanStillBeQueriedAsATerm() {
        var root = PuckRootCommand.Create(clock: TimeProvider.System);

        foreach (var args in new[] { new[] { "library", "--", "reference" }, ["library", "reference", "portal"], ["library", "reference", "--limit", "1"] }) {
            Assert.NotNull(@object: CliRoot.Parse(args: args, root: root));
        }
    }
    [Fact]
    public void OnlyTheFirstBadCommandIsDiagnosedEvenIfAnOperandIsARealVerb() {
        var root = PuckRootCommand.Create(clock: TimeProvider.System);

        var (exit, _, error) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: ["serach", "format", "foo", "-M", "0"], root: root));

        Assert.Equal(actual: exit, expected: CliExit.Refused);
        Assert.Contains(actualString: error, expectedSubstring: "Did you mean 'puck search'?");
        Assert.DoesNotContain(actualString: error, expectedSubstring: "'foo'");
        Assert.DoesNotContain(actualString: error, expectedSubstring: "'-M'");
        Assert.DoesNotContain(actualString: error, expectedSubstring: "format --help");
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
                    var target = parse.CommandResult;

                    while ((target.Command != command) && (target.Parent is System.CommandLine.Parsing.CommandResult parent)) {
                        target = parent;
                    }
                    Assert.True(condition: (target.Command == command), userMessage: example);
                    foreach (var path in tokens.Where(predicate: static t => (t.StartsWith(comparisonType: StringComparison.Ordinal, value: "worlds/") ||
                        t.StartsWith(comparisonType: StringComparison.Ordinal, value: "src/") || t.StartsWith(comparisonType: StringComparison.Ordinal, value: "tests/")))) {
                        if (path.Contains(value: '*') || path.Contains(value: '?')) {
                            continue;
                        }
                        var full = RepositoryPaths.Resolve(relativePath: path);

                        Assert.True(condition: (File.Exists(path: full) || Directory.Exists(path: full)), userMessage: example);
                    }
                }
            }

            foreach (var sub in command.Subcommands) {
                Walk(command: sub);
            }
        }

        Walk(command: root);
    }
    [Fact]
    public async Task FirstQueryExamplesFindResultsInThisCheckout() {
        var root = PuckRootCommand.Create(clock: TimeProvider.System);

        foreach (var verb in new[] { "search", "declarations", "test" }) {
            var command = Resolve(path: [verb], root: root)!;
            var example = CliHelp.ExamplesOf(command: command)![0];
            var args = SplitTokens(commandLine: example)[1..];

            // A test plan exercises selection without building or booting a World.
            if (verb == "test") {
                Assert.Contains(collection: args, expected: "--plan");
            }
            for (var i = 0; (i < args.Length); i++) {
                if (args[i].StartsWith(comparisonType: StringComparison.Ordinal, value: "src/") || args[i].StartsWith(comparisonType: StringComparison.Ordinal, value: "worlds/")) {
                    args[i] = RepositoryPaths.Resolve(relativePath: args[i]);
                }
            }
            var (exit, _, error) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: args, root: root));

            Assert.True(condition: (exit == CliExit.Success), userMessage: $"{example} failed: {error}");
        }

        // Invoking an example from a library must never leave a service running out of the
        // build's own output directory. The published launcher is exercised in McpInteropTests.
        var target = new CodeTarget(Configuration: "Release", Path: RepositoryPaths.Resolve(relativePath: "Puck.slnx"));
        var client = new CodeServiceClient(target: target);

        Assert.Null(@object: await client.StatusAsync(stop: false, cancellationToken: TestContext.Current.CancellationToken));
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

            Assert.Equal(actual: examplesIndex, expected: 0);
            Assert.True(condition: (usageIndex > examplesIndex), userMessage: $"'puck {string.Join(separator: ' ', values: path)} --help' does not lead with Examples: before Usage:");
        }
    }
}
