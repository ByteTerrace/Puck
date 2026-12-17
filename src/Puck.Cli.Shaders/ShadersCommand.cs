using System.CommandLine;

namespace Puck.Cli.Shaders;

/// <summary><c>puck shaders</c> — the shader tools outside the build: compile one stage, compile, package or inspect a
/// pipeline, print interfaces, measure loop weight, prune the compiler cache, and collect or compare SPIR-V across hosts.
/// Subverbs that compose a world document or open a device live with the world verbs and are composed in by the
/// root.</summary>
public static class ShadersCommand {
    /// <summary>Creates the verb.</summary>
    /// <param name="composed">The subverbs another assembly provides (<c>specialize</c>, <c>statistics</c>), listed with
    /// this assembly's own in ordinal name order.</param>
    /// <returns>The <c>shaders</c> command.</returns>
    public static Command Create(IEnumerable<Command> composed) {
        var command = new Command(
            description: "Shader tools outside the build: compile, inspect, specialize and compare shaders.",
            name: "shaders"
        );

        foreach (var subcommand in new[] {
            CacheCommand.Create(),
            CompareCommand.CreateCollect(),
            CompareCommand.Create(),
            CompileShaderCommand.Create(),
            InterfaceCommand.Create(),
            LoopWeightCommand.Create(),
            PipelineCommand.Create(),
        }.Concat(second: composed).OrderBy(keySelector: static subcommand => subcommand.Name, comparer: StringComparer.Ordinal)) {
            command.Subcommands.Add(item: subcommand);
        }

        _ = command.HintSubcommand(hint: "To check generated shader includes, run 'puck generate shaders --check'.", foreignSubcommands: "check");

        return command;
    }
}
