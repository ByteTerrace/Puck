using System.CommandLine;

using Puck.Cli.Affected;
using Puck.Cli.Baselines;
using Puck.Cli.Profile;

namespace Puck.Cli.Gate.Tests;

/// <summary>The verbs this suite's laws invoke, composed the way the <c>puck</c> root composes them: affected, the baseline products of generate, gate and profile.</summary>
internal static class SuiteRoot {
    public static RootCommand Create() => CliRoot.Compose(
        description: "The verbs Puck.Cli.Gate.Tests invokes.",
        verbs: [AffectedCommand.Create(), GenerateCommand.Create(products: [.. BaselineProducts.Products()]), GateCommand.Create(clock: TimeProvider.System), ProfileCommand.Create()]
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
