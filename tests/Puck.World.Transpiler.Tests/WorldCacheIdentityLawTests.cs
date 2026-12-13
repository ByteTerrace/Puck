using Puck.Assets;
using Xunit;

namespace Puck.World.Transpiler.Tests;

// The compiler's identity and the layer cache's walk their code as a cold boot does: a member either reaches only
// through a boundary with a reason (WorldCacheIdentity.Members) or is reached by the code itself. One with neither is
// folded into the identity by accident, and a cold boot reports it ("[code identity] Unlisted hidden member").
public sealed class WorldCacheIdentityLawTests {
    private static readonly HashSet<string> Stops = new(collection: [typeof(CodeClosure).FullName!, typeof(CodeIdentity).FullName!, typeof(WorldCacheIdentity).FullName!], comparer: StringComparer.Ordinal);

    private static string[] Unlisted(IReadOnlyList<(string Assembly, string Type, string? Method)> roots) =>
        [.. CodeClosure.Of(directory: AppContext.BaseDirectory, neutralHidden: WorldCacheIdentity.Members, roots: roots, stopTypes: Stops).Hidden
            .Where(predicate: static entry => (entry.Value.Reason is null))
            .Select(selector: static entry => $"{entry.Key} <- {entry.Value.Chain}")];

    [Fact]
    public void TheCompilersIdentityFoldsNoUnlistedMember() {
        var unlisted = Unlisted(roots: [
            ("Puck.World.Transpiler", "Puck.World.Transpiler.WorldCompiler", null),
            ("Puck.World.Transpiler", "Puck.World.Transpiler.WorldCompileSession", null),
            ("Puck.World.Transpiler", "Puck.World.Transpiler.Composition.WorldSourceIndex", null),
        ]);

        Assert.True(condition: (unlisted.Length == 0), userMessage: $"Unlisted hidden members:\n{string.Join(separator: '\n', value: unlisted)}");
    }
    [Fact]
    public void TheLayerCachesIdentityFoldsNoUnlistedMember() {
        var unlisted = Unlisted(roots: [
            ("Puck.World.Schema", "Puck.World.WorldDefinitionFileSource", "ShapeImport"),
            ("Puck.World.Schema", "Puck.World.WorldDefinitionFileSource", "ShapeOwn"),
            ("Puck.World.Schema", "Puck.World.WorldDefinitionFileSource", "ParseJson"),
            ("Puck.World.Schema", "Puck.World.WorldDefinitionFileSource", "HoldLayer"),
            ("Puck.World.Schema", "Puck.World.WorldDefinitionFileSource", "ReadLayer"),
            ("Puck.World.Schema", "Puck.World.WorldDefinitionFileSource", "WriteLayer"),
            ("Puck.World.Schema", "Puck.World.WorldModuleExports", "Walk"),
        ]);

        Assert.True(condition: (unlisted.Length == 0), userMessage: $"Unlisted hidden members:\n{string.Join(separator: '\n', value: unlisted)}");
    }
}
