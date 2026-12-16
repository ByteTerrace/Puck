using System.CommandLine;

namespace Puck.Cli.Docs;

/// <summary><c>puck docs</c> — the documentation family: <c>build</c> stages the website reference, <c>check</c> lints
/// the hand-written corpus (links, anchors, cited paths, symbols, quotations, rot, skills and the AGENTS.md budget), and
/// <c>citations</c> checks the console-verb tokens skills and XML docs cite.</summary>
public static class DocsCommand {
    public static Command Create() => new(
        description: "Build the reference site and check the documentation corpus and its citations.",
        name: "docs"
    ) {
        DocsBuildCommand.Create(),
        DocsCheckCommand.Create(),
        DocsCitationsCommand.Create(),
    };
}
