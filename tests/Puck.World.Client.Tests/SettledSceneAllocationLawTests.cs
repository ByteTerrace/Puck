using System.Numerics;
using Puck.SdfVm;
using Puck.SignedDistance;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Client.Tests;

public sealed class SettledSceneAllocationLawTests {
    [Fact]
    public void AStandingScenePreparesEachFrameWithoutAllocating() {
        var client = ClientFixtures.Client(Fixtures.BuildDocument());
        ClientFixtures.PrepareForms(client.Definition);
        var routes = new WorldSeatAuthorityRouter();
        var emitter = new WorldSceneEmitter(client, new WorldCreationInstances(),
            new WorldContinuum(client, routes, new NoNeighbours()), new WorldTextCatalog());
        for (var frame = 0; frame < 16; frame++) { emitter.PrepareFrame(); }
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < 64; frame++) { emitter.PrepareFrame(); }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void ADetachedPieceStillHiddenOnTheSameLaneNeedsNoNewPlayMask() {
        var piece = CreationFixtures.UnitSphereShape with { Id = 0, Name = "tip", Piece = new ShapePieceDocument(Lane: 0, At: 0f) };
        var creation = CreationDomainParentLawTests.Prototype(CreationFixtures.Document("piece", [piece]));
        var client = ClientFixtures.Client(CreationDomainParentLawTests.Definition(creation));
        var pool = CreationDomainParentLawTests.Pool(creation);
        var transforms = new DynamicTransform[pool.Seats.End];
        var moved = new SdfMovedTransforms();
        CreationDomainParentLawTests.Advance(client, pool, transforms, 1UL);
        void Pack() {
            pool.Tick(1f / 60f);
            moved.Begin(everything: false, tableRows: transforms.Length);
            pool.PackTransforms(transforms, client, moved, new Vector3(0, -1000, 0));
        }

        for (var frame = 0; frame < 16; frame++) { Pack(); }
        // Other worlds can evict every hot door lookup between two packs of this same definition.
        // Force that interleaving without relying on which parallel test reaches its own world first.
        var held = pool.FormBands;
        Assert.NotEmpty(held);
        for (var index = 0; index < 32; index++) {
            _ = WorldPortalStraddle.Doors(client.Definition with { DocumentId = $"other-{index}" });
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var frame = 0; frame < 64; frame++) { Pack(); }
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Same(held, pool.FormBands);
        Assert.NotEmpty(held);
    }
}
