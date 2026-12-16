using System.CommandLine;

namespace Puck.Cli;

/// <summary>A verb an installed extension adds to <c>puck</c>, registered under the verb's name. The root composes the
/// installation only when a caller invokes the verb (<see cref="CliExtensions.TryCreateVerb"/>), so registering one
/// performs no I/O and building the command tree for any other verb never loads an extension.</summary>
public abstract class CliExtensionVerb {
    /// <summary>Creates the verb's command tree.</summary>
    /// <param name="clock">The CLI host's clock, which every deadline the verb sets runs on.</param>
    /// <returns>The verb, named as the extension registered it.</returns>
    public abstract Command Create(TimeProvider clock);
}
