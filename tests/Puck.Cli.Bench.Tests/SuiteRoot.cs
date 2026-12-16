using System.CommandLine;

namespace Puck.Cli.Bench.Tests;

/// <summary>The verb this suite's laws invoke, composed the way the <c>puck</c> root composes it: bench.</summary>
internal static class SuiteRoot {
    public static RootCommand Create() => CliRoot.Compose(
        description: "The verbs Puck.Cli.Bench.Tests invokes.",
        verbs: [BenchRunner.Create()]
    );
    public static int Invoke(string[] args) => CliRoot.Invoke(
        args: args,
        root: Create()
    );
}
