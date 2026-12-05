using System.CommandLine;

namespace Puck.Cli.Shaders;

/// <summary><c>puck shaders</c> — shader authoring verbs that sit outside the ordinary build-time shader
/// build.</summary>
public static class ShadersCommand {
    public static Command Create() {
        var command = new Command(
            description: "Shader authoring verbs.",
            name: "shaders"
        );

        command.Subcommands.Add(item: CacheCommand.Create());
        command.Subcommands.Add(item: CompareCommand.CreateCollect());
        command.Subcommands.Add(item: CompareCommand.Create());
        command.Subcommands.Add(item: CompileShaderCommand.Create());
        command.Subcommands.Add(item: GenerateCommand.Create());
        command.Subcommands.Add(item: InterfaceCommand.Create());
        command.Subcommands.Add(item: LoopWeightCommand.Create());
        command.Subcommands.Add(item: PackageCommand.Create());
        command.Subcommands.Add(item: PipelineCommand.Create());
        return command;
    }
}
