using System.CommandLine;

namespace Puck.Cli.Official;

// The `puck official` verb: the local official-tree producer and its checker — build | verify. The browser engine it ships
// is assembled by `puck assemble browser`, the tree is served by `puck channel serve`, and uploading belongs to the
// deployment (`puck azure publish-static`). See the sub-verbs for their own description text.
public static class OfficialCommand {
    public static Command Create() {
        var command = new Command(
            description: "Build and verify the browser's world-content tree (puck.official.manifest.v1) for a channel.",
            name: "official"
        );

        command.Detail(detail: "No subcommand uploads, signs, or drives a GitHub workflow: this verb's whole job is the local tree. `puck channel serve --tree <dir>` serves one over local HTTP.");

        command.Subcommands.Add(item: OfficialBuildCommand.Create());
        command.Subcommands.Add(item: OfficialVerifyCommand.Create());

        return command;
    }
}
