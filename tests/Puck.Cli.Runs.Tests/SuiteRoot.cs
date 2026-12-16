using System.CommandLine;

using Puck.Cli.Counters;
using Puck.Cli.Look;
using Puck.Cli.Sweep;
using Puck.Cli.Test;

namespace Puck.Cli.Runs.Tests;

/// <summary>The verbs this suite's laws invoke, composed the way the <c>puck</c> root composes them: counters, look, sweep and test.</summary>
internal static class SuiteRoot {
    public static RootCommand Create() => CliRoot.Compose(
        description: "The verbs Puck.Cli.Runs.Tests invokes.",
        verbs: [CountersCommand.Create(), LookCommand.Create(), SweepCommand.Create(), TestCommand.Create()]
    );
    public static int Invoke(string[] args) => CliRoot.Invoke(
        args: args,
        root: Create()
    );
    public static Task<int> InvokeAsync(string[] args) => CliRoot.InvokeAsync(
        args: args,
        root: Create()
    );
}
