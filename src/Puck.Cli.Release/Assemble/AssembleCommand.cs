using System.CommandLine;

namespace Puck.Cli.Assemble;

/// <summary><c>puck assemble</c>: the one way this checkout builds a runnable deliverable folder, each stage under one
/// leasing policy (<see cref="AssembleLease"/>): a World folder's worlds (<see cref="WorldAssembly"/>), a player build, a
/// host release, and the browser engine.</summary>
public static class AssembleCommand {
    /// <summary>Creates the <c>assemble</c> verb.</summary>
    /// <returns>The verb.</returns>
    public static Command Create() => new(
        description: "Assemble a runnable folder from this checkout: a World's worlds and derived products, a player build, a host release, or the browser engine.",
        name: "assemble"
    ) {
        WorldAssembly.Create(), AssemblePlayerCommand.Create(), AssembleHostCommand.Create(), AssembleBrowserCommand.Create(),
    };
}
