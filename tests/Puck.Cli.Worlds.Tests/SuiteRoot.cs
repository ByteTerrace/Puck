using System.CommandLine;



namespace Puck.Cli.Worlds.Tests;

/// <summary>The verbs this suite's laws invoke, composed the way the <c>puck</c> root composes them: every world-authoring
/// verb, <c>shaders</c> with the subverbs this assembly gives it, and <c>assemble worlds</c> (whose other subcommands
/// publish projects, so they live with the release verbs).</summary>
internal static class SuiteRoot {
    public static RootCommand Create() => CliRoot.Compose(
        description: "The verbs Puck.Cli.Worlds.Tests invokes.",
        verbs: [.. WorldsRoot.Verbs(), Puck.Cli.Shaders.ShadersCommand.Create(composed: WorldsRoot.ShaderVerbs()), new Command(description: "Assemble a runnable folder from this checkout.", name: "assemble") { Puck.Cli.Assemble.WorldAssembly.Create() }]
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
