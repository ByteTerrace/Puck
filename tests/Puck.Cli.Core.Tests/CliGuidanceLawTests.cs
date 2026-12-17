using System.CommandLine;
using Xunit;

namespace Puck.Cli.Core.Tests;

/// <summary>CONTRACT UNDER TEST: <see cref="CliGuidance"/> refuses retired verbs with their replacements, refuses
/// misspelled or foreign options and subcommands with actionable hints without shadowing active verbs or leaf
/// positionals, and <see cref="CliHelp.Examples"/> renders examples before <c>Usage:</c>.</summary>
public sealed class CliGuidanceLawTests {
    private static RootCommand BuildTree(IReadOnlyList<CliRetiredVerb>? retired = null) {
        var check = new Option<bool>(name: "--check") { Description = "Verify without writing." };
        var output = new Option<string?>(name: "--output") { Description = "Destination path." };
        var format = new Command(description: "Format files.", name: "format") { check, output };
        var pathArg = new Argument<string>(name: "path") { Arity = ArgumentArity.ZeroOrOne, Description = "Path." };

        format.Arguments.Add(item: pathArg);
        format.SetAction(action: static _ => 0);

        var list = new Command(description: "List leases.", name: "list");

        list.SetAction(action: static _ => 0);

        var lease = new Command(description: "Manage leases.", name: "lease") { list };

        var leaf = new Command(description: "Run leaf.", name: "leaf");
        var leafArg = new Argument<string>(name: "target") { Arity = ArgumentArity.ZeroOrOne, Description = "Target." };

        leaf.Arguments.Add(item: leafArg);
        leaf.SetAction(action: static _ => 0);

        _ = format.Examples("puck format --check src");

        return CliRoot.Compose(
            description: "Guidance law",
            retired: retired,
            verbs: [format, lease, leaf]
        );
    }

    [Fact]
    public void RetiredVerbMatchesBeforeParseAndNeverShadowsLeafPositionals() {
        var root = BuildTree(retired: [
            new(["docs", "links"], ["docs", "check"]),
            new(["leaf", "old"], ["format"]),
        ]);

        var (exit, _, err) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: ["docs", "links", "--help"], root: root));

        Assert.Equal(actual: exit, expected: CliExit.Refused);
        Assert.Contains(actualString: err, expectedSubstring: "puck docs links was replaced by 'puck docs check'.");
        Assert.Contains(actualString: err, expectedSubstring: "Run 'puck docs check --help' for usage.");

        // `leaf` is a leaf command taking a positional argument, so `leaf old` must run `leaf`, not match retired.
        var (leafExit, _, leafErr) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: ["leaf", "old"], root: root));

        Assert.Equal(actual: leafExit, expected: CliExit.Success);
        Assert.Equal(actual: leafErr, expected: string.Empty);
    }
    [Fact]
    public void MisspelledAndForeignOptionsAreAnsweredWithNearestOrMappedOption() {
        var root = BuildTree();

        var (chekExit, _, chekErr) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: ["format", "--chek"], root: root));

        Assert.Equal(actual: chekExit, expected: CliExit.Refused);
        Assert.Contains(actualString: chekErr, expectedSubstring: "Unrecognized option '--chek'. Did you mean '--check'?");

        var (outExit, _, outErr) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: ["format", "-o", "out.txt"], root: root));

        Assert.Equal(actual: outExit, expected: CliExit.Refused);
        Assert.Contains(actualString: outErr, expectedSubstring: "Unrecognized option '-o'. Use '--output' instead.");

        var (subExit, _, subErr) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: ["lease", "lst"], root: root));

        Assert.Equal(actual: subExit, expected: CliExit.Refused);
        Assert.Contains(actualString: subErr, expectedSubstring: "Unrecognized command 'lst'. Did you mean 'puck lease list'?");
        Assert.DoesNotContain(actualString: subErr, expectedSubstring: "Required command was not provided.");
    }
    [Fact]
    public void HelpRendersExamplesBeforeUsage() {
        var root = BuildTree();

        var (exit, output, _) = ConsoleCapture.RunSplit(run: () => CliRoot.Invoke(args: ["format", "--help"], root: root));

        Assert.Equal(actual: exit, expected: CliExit.Success);

        var examplesIndex = output.IndexOf(comparisonType: StringComparison.Ordinal, value: "Examples:");
        var usageIndex = output.IndexOf(comparisonType: StringComparison.Ordinal, value: "Usage:");

        Assert.True(condition: (examplesIndex >= 0));
        Assert.True(condition: (usageIndex > examplesIndex));
        Assert.Contains(actualString: output, expectedSubstring: "  puck format --check src");
    }
}
