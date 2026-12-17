using System.CommandLine;

namespace Puck.Cli.Agents.Tests;

/// <summary>The verbs this suite's laws invoke, composed the way the <c>puck</c> root composes them: agents.</summary>
internal static class SuiteRoot {
    public static RootCommand Create() => CliRoot.Compose(
        description: "The verbs Puck.Cli.Agents.Tests invokes.",
        verbs: [AgentsCommand.Create(clock: TimeProvider.System)]
    );
    public static Task<int> InvokeAsync(string[] args) => CliRoot.InvokeAsync(
        args: args,
        root: Create()
    );
}
