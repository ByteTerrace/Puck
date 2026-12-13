using Puck.Cli.Docs;
using Puck.Testing;

using Xunit;

namespace Puck.Cli.Source.Tests;

/// <summary>Laws for the fragment half of <c>puck docs links</c>: a link's <c>#fragment</c> must name a heading anchor
/// of the markdown file it points at, slugged as GitHub renders headings.</summary>
public sealed class DocsLinksCommandTests {
    [Fact]
    public void ListIndentedFencesHideLinksAndRequireAWhitespaceOnlyCloser() {
        var (exit, output) = Check(document: "- Example\n\n    ```text\n    [fake](missing.md)\n    ```still-code\n    [also fake](absent.md)\n    ````\n\n[real](target.md#good-heading)\n");
        Assert.True(condition: (exit == 0), userMessage: output);
    }

    private const string Target = """
        # Target

        ## Good heading

        ## Repeat

        ## Repeat

        ### `puck scan`—source sweep
        """;

    private static (int ExitCode, string Output) Check(string document) {
        using var directory = new TemporaryDirectory();

        directory.WriteText(name: "src/DocsLinksCommand.cs", text: "class DocsLinksCommand { void Run() {} }");

        directory.WriteText(
            name: "docs/target.md",
            text: Target
        );
        directory.WriteText(
            name: "docs/document.md",
            text: document
        );

        return ConsoleCapture.Run(run: () => DocsLinksCommand.Run(
            documents: ["docs/document.md"],
            repositoryRoot: directory.RootPath
        ));
    }

    [Fact]
    public void AGoodAnchorResolves() {
        var (exitCode, output) = Check(document: """
            See [the heading](target.md#good-heading) and [the sweep](target.md#puck-scansource-sweep).
            """);

        Assert.True(
            condition: (exitCode == 0),
            userMessage: output
        );
    }
    [Fact]
    public void ABrokenAnchorFailsTheRun() {
        var (exitCode, output) = Check(document: """
            See [the heading](target.md#missing-heading).
            """);

        Assert.Equal(
            actual: exitCode,
            expected: 1
        );
        Assert.Contains(
            actualString: output,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "FAIL [anchor]: docs/document.md:1: anchor 'target.md#missing-heading' does not resolve"
        );
    }
    [Fact]
    public void ADuplicateHeadingTakesANumberedSuffix() {
        var (resolvedExit, resolvedOutput) = Check(document: """
            See [the first](target.md#repeat) and [the second](target.md#repeat-1).
            """);

        Assert.True(
            condition: (resolvedExit == 0),
            userMessage: resolvedOutput
        );

        var (brokenExit, brokenOutput) = Check(document: """
            See [a third](target.md#repeat-2).
            """);

        Assert.Equal(
            actual: brokenExit,
            expected: 1
        );
        Assert.Contains(
            actualString: brokenOutput,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "anchor 'target.md#repeat-2' does not resolve"
        );
    }
    [Fact]
    public void ASameFileAnchorResolvesAgainstTheDocumentItself() {
        var (resolvedExit, resolvedOutput) = Check(document: """
            # Local section

            See [above](#local-section).
            """);

        Assert.True(
            condition: (resolvedExit == 0),
            userMessage: resolvedOutput
        );

        var (brokenExit, brokenOutput) = Check(document: """
            # Local section

            ```sh
            # not a heading
            ```

            See [the fence comment](#not-a-heading).
            """);

        Assert.Equal(
            actual: brokenExit,
            expected: 1
        );
        Assert.Contains(
            actualString: brokenOutput,
            comparisonType: StringComparison.Ordinal,
            expectedSubstring: "FAIL [anchor]: docs/document.md:7: anchor '#not-a-heading' does not resolve"
        );
    }
    [Fact]
    public void SkillLintingEnforcesFrontmatterDescriptionCapAndReferenceLinks() {
        using var directory = new TemporaryDirectory();

        directory.WriteText(name: "src/DocsLinksCommand.cs", text: "class DocsLinksCommand { void Run() {} }");
        directory.WriteText(
            name: ".claude/skills/sample-skill/SKILL.md",
            text: """
                ---
                name: sample-skill
                description: Use when testing skill validation. Not for production.
                ---

                # Sample skill

                See [notes](references/notes.md).
                """
        );
        directory.WriteText(name: ".claude/skills/sample-skill/references/notes.md", text: "# Notes\n");

        var (passExit, passOutput) = ConsoleCapture.Run(run: () => DocsLinksCommand.Run(
            documents: [".claude/skills/sample-skill/SKILL.md"],
            namedSubset: true,
            repositoryRoot: directory.RootPath
        ));

        Assert.True(condition: (passExit == 0), userMessage: passOutput);

        var oversizedDescription = new string(c: 'a', count: (DocsSkills.MaxDescriptionChars + 10));

        directory.WriteText(
            name: ".claude/skills/sample-skill/SKILL.md",
            text: $"""
                ---
                name: wrong-name
                description: {oversizedDescription}
                ---

                # Sample skill
                """
        );

        var (failExit, failOutput) = ConsoleCapture.Run(run: () => DocsLinksCommand.Run(
            documents: [".claude/skills/sample-skill/SKILL.md"],
            namedSubset: true,
            repositoryRoot: directory.RootPath
        ));

        Assert.Equal(expected: 1, actual: failExit);
        Assert.Contains(expectedSubstring: "does not match directory 'sample-skill'", actualString: failOutput, comparisonType: StringComparison.Ordinal);
        Assert.Contains(expectedSubstring: $"limit {DocsSkills.MaxDescriptionChars}", actualString: failOutput, comparisonType: StringComparison.Ordinal);
        Assert.Contains(expectedSubstring: "unlinked reference file 'references/notes.md'", actualString: failOutput, comparisonType: StringComparison.Ordinal);
    }
    [Fact]
    public void AgentsFileOverSizeBudgetFailsLinksCheck() {
        using var directory = new TemporaryDirectory();

        directory.WriteText(name: "src/DocsLinksCommand.cs", text: "class DocsLinksCommand { void Run() {} }");
        directory.WriteText(
            name: "AGENTS.md",
            text: string.Join(separator: '\n', values: Enumerable.Repeat(element: "Rule line.", count: (DocsSkills.MaxAgentsLines + 5)))
        );

        var (exitCode, output) = ConsoleCapture.Run(run: () => DocsLinksCommand.Run(
            documents: ["AGENTS.md"],
            namedSubset: true,
            repositoryRoot: directory.RootPath
        ));

        Assert.Equal(expected: 1, actual: exitCode);
        Assert.Contains(expectedSubstring: "FAIL [agents]: AGENTS.md:1:", actualString: output, comparisonType: StringComparison.Ordinal);
    }
    [Fact]
    public void FencedDatesAndShasAndDurableStatusTablesPassWhilePlanStatusAndCheckedBoxesFail() {
        var (durableExit, durableOutput) = Check(document: """
            # Durable doc

            | Command | Status | State |
            | --- | --- | --- |
            | ping | 200 | Ready |

            ```json
            { "commit": "deadbeef1234", "date": "2026-04-01" }
            ```

            Prose date 2026-04-01 is advisory only.
            """);

        Assert.True(condition: (durableExit == 0), userMessage: durableOutput);
        Assert.Contains(expectedSubstring: "note: docs/document.md:11: date '2026-04-01'", actualString: durableOutput, comparisonType: StringComparison.Ordinal);

        using var directory = new TemporaryDirectory();

        directory.WriteText(name: "src/DocsLinksCommand.cs", text: "class DocsLinksCommand { void Run() {} }");
        directory.WriteText(
            name: "docs/plans/active.md",
            text: """
                # Active plan

                The closed-loop solver uses fixed stepping once complete.

                | Item | Status |
                | --- | --- |
                | Step | Open |

                - [x] Finished item
                """
        );

        var (planExit, planOutput) = ConsoleCapture.Run(run: () => DocsLinksCommand.Run(
            documents: ["docs/plans/active.md"],
            namedSubset: true,
            repositoryRoot: directory.RootPath
        ));

        Assert.Equal(expected: 1, actual: planExit);
        Assert.Contains(expectedSubstring: "FAIL [status-column]: docs/plans/active.md:5:", actualString: planOutput, comparisonType: StringComparison.Ordinal);
        Assert.Contains(expectedSubstring: "FAIL [plan-done]: docs/plans/active.md:9:", actualString: planOutput, comparisonType: StringComparison.Ordinal);
        Assert.DoesNotContain(expectedSubstring: "docs/plans/active.md:3:", actualString: planOutput, comparisonType: StringComparison.Ordinal);
    }
    [Fact]
    public void HtmlImageSourcesAreValidatedAndExternalOrCodeSpanImagesAreIgnored() {
        using var directory = new TemporaryDirectory();

        directory.WriteText(name: "src/DocsLinksCommand.cs", text: "class DocsLinksCommand { void Run() {} }");
        directory.WriteText(name: "docs/images/hero.png", text: "png");
        directory.WriteText(
            name: "docs/page.md",
            text: """
                <p align="center">
                  <img src="images/hero.png#gh-dark-mode-only" width="100%"
                       alt="Hero">
                  <img src="https://example.com/remote.png" alt="Remote">
                </p>

                Inline code `<img src="images/not-a-citation.png">` is ignored.
                """
        );

        var (passExit, passOutput) = ConsoleCapture.Run(run: () => DocsLinksCommand.Run(
            documents: ["docs/page.md"],
            namedSubset: true,
            repositoryRoot: directory.RootPath
        ));

        Assert.True(condition: (passExit == 0), userMessage: passOutput);

        directory.WriteText(
            name: "docs/page.md",
            text: """
                <img src="images/deleted.jpg" width="100%"
                     alt="Missing">
                """
        );

        var (failExit, failOutput) = ConsoleCapture.Run(run: () => DocsLinksCommand.Run(
            documents: ["docs/page.md"],
            namedSubset: true,
            repositoryRoot: directory.RootPath
        ));

        Assert.Equal(expected: 1, actual: failExit);
        Assert.Contains(expectedSubstring: "FAIL [link]: docs/page.md:1: link 'images/deleted.jpg' does not resolve", actualString: failOutput, comparisonType: StringComparison.Ordinal);
    }
}
