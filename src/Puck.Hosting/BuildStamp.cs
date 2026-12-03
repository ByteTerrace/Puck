using System.Text.Json;
using System.Text.Json.Nodes;

namespace Puck.Hosting;

/// <summary>
/// The tree a build was made from: the commit and the fingerprint of the uncommitted build inputs the build stamped into an
/// executable's runtime configuration (<c>Puck.SourceRevision</c> and <c>Puck.SourceTree</c>, written by
/// Directory.Build.targets through build/SourceTreeStamp.cs). The one reader of that stamp, whether of the running process
/// (<see cref="Running"/>) or of another build on disk (<see cref="OfExecutable"/>).
/// </summary>
/// <param name="Revision">The commit, or <see langword="null"/> for a build outside a git tree or a host whose runtime
/// configuration carries none.</param>
/// <param name="Tree">The fingerprint of the uncommitted build inputs; empty for a clean tree.</param>
public sealed record BuildStamp(string? Revision, string Tree) {
    /// <summary>Gets the stamp of the running executable.</summary>
    public static BuildStamp Running { get; } = new(
        Revision: ((AppContext.GetData(name: SourceTreeStamp.RevisionKey) is string { Length: > 0 } revision) ? revision : null),
        Tree: ((AppContext.GetData(name: SourceTreeStamp.TreeKey) as string) ?? string.Empty)
    );

    /// <summary>Gets whether the build recorded a commit.</summary>
    public bool Known => (Revision is not null);
    /// <summary>Gets whether the build's inputs differed from its commit.</summary>
    public bool Dirty => (Tree.Length != 0);

    /// <summary>Reads the stamp of a build on disk from its entry assembly's runtime configuration.</summary>
    /// <param name="entryAssembly">The executable's entry assembly, such as a frozen <c>Puck.World.dll</c>.</param>
    /// <returns>The stamp; one with no commit when the configuration is missing, unreadable or unstamped.</returns>
    public static BuildStamp OfExecutable(string entryAssembly) {
        try {
            var configuration = Path.ChangeExtension(path: entryAssembly, extension: ".runtimeconfig.json");

            if (File.Exists(path: configuration) && (JsonNode.Parse(json: File.ReadAllText(path: configuration))?["runtimeOptions"]?["configProperties"] is JsonObject properties)) {
                return new BuildStamp(
                    Revision: ((properties[SourceTreeStamp.RevisionKey]?.GetValue<string>() is { Length: > 0 } revision) ? revision : null),
                    Tree: (properties[SourceTreeStamp.TreeKey]?.GetValue<string>() ?? string.Empty)
                );
            }
        } catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException or UnauthorizedAccessException) { }

        return new BuildStamp(Revision: null, Tree: string.Empty);
    }

    /// <summary>Compares this build with the tree the checkout holding <paramref name="directory"/> holds now.</summary>
    /// <param name="directory">A directory inside the checkout, such as the working directory.</param>
    /// <returns>The refusal's text (<c>binaries built at X, tree at Y</c>), or <see langword="null"/> when they match, the
    /// build recorded no commit, the directory is in no checkout, or git cannot answer.</returns>
    public string? MismatchWith(string directory) {
        if (!Known || (SourceTreeStamp.CheckoutAbove(start: directory) is not { } checkout)) { return null; }

        return (SourceTreeStamp.TryRead(checkout: checkout, head: out var head, reason: out _, tree: out var tree)
            ? SourceTreeStamp.Mismatch(builtRevision: Revision, builtTree: Tree, head: head, tree: tree)
            : null);
    }

    /// <summary>Returns the stamp's spelling: the commit's first twelve digits and <c>clean</c> or
    /// <c>dirty:&lt;fingerprint&gt;</c>, or <c>unknown</c>.</summary>
    /// <returns>The spelling.</returns>
    public override string ToString() => SourceTreeStamp.Describe(revision: Revision, tree: Tree);
}
