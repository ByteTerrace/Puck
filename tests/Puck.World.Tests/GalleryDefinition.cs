using Puck.World.Transpiler;
using Xunit;

namespace Puck.World.Tests;

// Both laws need the admitted definition. Only the checkpoint needs a running server.
// Isolate the measurement of the process-wide session from unrelated compiler users.
[CollectionDefinition(DisableParallelization = true)]
public sealed class GalleryCollection : ICollectionFixture<GalleryDefinition>;
public sealed class GalleryDefinition {
    private readonly string m_path = RepositoryPaths.Resolve(relativePath: "worlds/gallery/gallery.puck");
    private readonly Machines.WorldMachineCatalog m_catalog = TestMachines.Catalog();

    public WorldDefinition Definition { get; }
    public (long Documents, int Evaluations) Retained { get; }

    public GalleryDefinition() {
        var shared = WorldCompileSession.Shared;
        var bytes = shared.HeldDocumentBytes;
        var evaluations = shared.Kept.Count;
        var session = new WorldCompileSession();
        // Scope composed images to this input pass too.
        session.ReleaseBetweenLoads();
        Assert.True(condition: WorldDefinitionLoader.TryLoadFileForAdmission(m_path, out var admission, out _, out var reason,
            documents: session, catalog: m_catalog, catalogFingerprint: m_catalog.CompositionFingerprint,
            neighbours: new WorldFileNeighbourResolver(() => Path.GetDirectoryName(path: m_path)!, catalog: m_catalog,
                catalogFingerprint: m_catalog.CompositionFingerprint)), userMessage: reason);
        Definition = admission!.Definition;
        Retained = ((shared.HeldDocumentBytes - bytes), (shared.Kept.Count - evaluations));
    }

    internal WorldFixture Boot() => Fixtures.FreshServer(Definition, machineCatalog: m_catalog, documentPath: m_path);
}
