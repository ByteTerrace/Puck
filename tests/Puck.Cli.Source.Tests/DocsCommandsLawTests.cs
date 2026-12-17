using System.CommandLine;

using Puck.Cli.Docs;
using Puck.Testing;

using Xunit;

namespace Puck.Cli.Source.Tests;

/// <summary>CONTRACT UNDER TEST: <c>puck docs check</c> holds every <c>puck …</c> command a page shows to the live
/// tree: a retired or unknown verb path fails, operands and placeholders end the walk, a retired command stays only
/// where its paragraph spans the replacement, and a partial composition judges nothing.</summary>
public sealed class DocsCommandsLawTests {
    private static RootCommand Tree(bool complete) {
        static Command Leaf(string name) {
            var command = new Command(description: name, name: name);

            command.SetAction(action: static _ => 0);
            return command;
        }

        var search = Leaf(name: "search");

        search.Arguments.Add(item: new Argument<string[]>(name: "pattern") { Arity = ArgumentArity.ZeroOrMore });

        return CliRoot.Compose(
            description: "Docs command law",
            retired: (complete ? [new(["docs", "links"], ["docs", "check"]), new(["laws"], null)] : null),
            verbs: [new Command(description: "docs", name: "docs") { Leaf(name: "check") }, new Command(description: "lease", name: "lease") { Leaf(name: "status") }, search]
        );
    }
    private static (int Exit, string Output) Check(string page, RootCommand? commands) {
        using var directory = new TemporaryDirectory();

        directory.WriteText(name: "src/DocsCheckCommand.cs", text: "class DocsCheckCommand { void Run() {} }");
        directory.WriteText(name: "docs/page.md", text: page);

        return ConsoleCapture.Run(run: () => DocsCheckCommand.Run(
            commands: commands,
            documents: ["docs/page.md"],
            namedSubset: true,
            repositoryRoot: directory.RootPath
        ));
    }

    [Fact]
    public void LiveCommandsOperandsAndExplainedRenamesPass() {
        var (exit, output) = Check(commands: Tree(complete: true), page: """
            Run `puck lease status`, `puck search -M 0 docs links`, `puck search laws` and `puck <verb> --help`.

            `puck docs links` was replaced by
            `puck docs check`.

            ```text
            $ puck docs check
            puck lease status
            ```
            """);

        Assert.True(condition: (exit == 0), userMessage: output);
    }
    [Fact]
    public void RetiredRemovedAndUnknownCommandsFail() {
        var (exit, output) = Check(commands: Tree(complete: true), page: """
            Run `puck docs links`, `puck laws` and `puck lease stauts`.

            ```text
            puck docs links
            puck lint worlds
            ```
            """);

        Assert.Equal(actual: exit, expected: CliExit.Failed);
        Assert.Contains(actualString: output, expectedSubstring: "docs/page.md:1: 'puck docs links' is retired; write 'puck docs check'");
        Assert.Contains(actualString: output, expectedSubstring: "docs/page.md:1: 'puck laws' was removed");
        Assert.Contains(actualString: output, expectedSubstring: "docs/page.md:1: 'puck lease stauts' names no command; run 'puck lease --help'");
        Assert.Contains(actualString: output, expectedSubstring: "docs/page.md:4: 'puck docs links' is retired");
        Assert.Contains(actualString: output, expectedSubstring: "docs/page.md:5: 'puck lint' names no command; run 'puck --help'");
    }
    [Fact]
    public void APartialCompositionIsNeverAskedToJudgeCommands() {
        const string Page = "Run `puck lease stauts`.\n";
        var (partialExit, partialOutput) = Check(commands: Tree(complete: false), page: Page);
        var (completeExit, completeOutput) = Check(commands: Tree(complete: true), page: Page);

        Assert.True(condition: (partialExit == 0), userMessage: partialOutput);
        Assert.Equal(expected: CliExit.Failed, actual: completeExit);
        Assert.Contains(expectedSubstring: "'puck lease stauts' names no command", actualString: completeOutput);
    }
}
