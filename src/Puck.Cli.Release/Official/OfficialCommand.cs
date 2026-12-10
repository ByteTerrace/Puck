using System.CommandLine;

namespace Puck.Cli.Official;

// The `puck official` verb: the local official-tree producer — engine | build | serve | verify. No upload, no signing, no
// GitHub workflow; those are a separate, later concern. See the sub-verbs for their own description text.
public static class OfficialCommand {
    public static Command Create() {
        var command = new Command(
            description: "Publish the browser engine, and build, serve, and verify a local puck.official.manifest.v1 tree.",
            name: "official"
        );

        command.Detail(detail: "No subcommand uploads, signs, or drives a GitHub workflow: this verb's whole job is the local tree and the engine it ships.");

        command.Subcommands.Add(item: OfficialEngineCommand.Create());
        command.Subcommands.Add(item: OfficialBuildCommand.Create());
        command.Subcommands.Add(item: OfficialVerifyCommand.Create());
        command.Subcommands.Add(item: OfficialServeCommand.Create());

        return command;
    }
}
