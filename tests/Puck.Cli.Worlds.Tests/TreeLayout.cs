using Puck.Cli.Assemble;

namespace Puck.Cli.Worlds.Tests;

/// <summary>The tree layout an assembled World folder's <c>worlds/</c> is (<see cref="WorldAssembly.LayTree"/> and
/// <see cref="WorldAssembly.CheckTree"/>), run in this process with its output captured, as <c>puck assemble worlds</c>
/// runs it under the heavy lease: no source named selects every source of the tree
/// (<see cref="WorldAssembly.TreeSources"/>).</summary>
internal static class TreeLayout {
    public static (int ExitCode, string Output) Lay(string tree, string destination, IReadOnlyList<string>? sources = null, string? report = null, IReadOnlyList<string>? copy = null) =>
        ConsoleCapture.Run(run: () => WorldAssembly.LayTree(copy: copy, destination: destination, paths: Sources(copy: copy, sources: sources, tree: tree), report: report, tree: tree));
    public static (int ExitCode, string Output) Check(string tree, string destination, IReadOnlyList<string>? sources = null, IReadOnlyList<string>? copy = null) =>
        ConsoleCapture.Run(run: () => WorldAssembly.CheckTree(copy: copy, destination: destination, paths: Sources(copy: copy, sources: sources, tree: tree), tree: tree));

    private static IReadOnlyList<string> Sources(string tree, IReadOnlyList<string>? sources, IReadOnlyList<string>? copy) =>
        ((sources is { Count: > 0 }) ? sources : [.. WorldAssembly.TreeSources(copy: copy, root: tree)]);
}
