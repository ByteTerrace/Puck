using System.Numerics;
using Puck.SignedDistance;
using Puck.Testing;
using Puck.World.Authoring;
using Xunit;

namespace Puck.World.Client.Tests;

/// <summary>
/// A relieved static template's source tiles are derived by a background job before any composition emits it
/// (<see cref="WorldRigidAssets.TryPrepareStatic"/>): the catalogue answers that its next emission is not prepared and
/// starts the preparation, then answers that it is once the job lands. A template is prepared once a process for each
/// way it is emitted, so another catalogue of the same rows answers at once.
/// </summary>
public sealed class TemplatePreparationLawTests {
    // A relieved slab wider than one source tile (WorldPlacementStamper.SourceTilesOf): its relief resolves at a quarter
    // metre, so a tile spans 32 metres, and the slab spans 160.
    private static WorldPrototype Ground(string name) => CreationFixtures.Prototype(
        document: (CreationFixtures.Document(name: name, palette: CreationFixtures.Grey, shapes: [CreationFixtures.Shape(scale: new Vector3(x: 80f, y: 1f, z: 80f), type: SdfSolidPrimitive.Box)])
            with { Noise = new CreationNoiseDocument(Amplitude: 0.5f, Frequency: 1f, Octaves: 1) }),
        id: name
    );
    private static (WorldDefinition World, WorldPlacement Row) World(WorldPrototype ground, ulong seed = 0UL) {
        var row = new WorldPlacement("ground", ground.Id, Vector3.Zero, 0f, 1f);
        var world = new WorldDefinition(CreationsRaw: [ground], PlacementsRaw: new WorldPlacementsSection(Rows: [row]));

        return ((seed == 0UL) ? world : (world with { Generation = new WorldGenerationDefaults(WorldSeed: seed) }), row);
    }

    [Fact]
    public void OnlyOverlappingSiblingBoxesOfferClosingFaces() {
        var (world, _) = World(Ground("tile-closures"));
        var builder = new SdfProgramBuilder();
        WorldPlacementStamper.EmitStatic(builder, world, world.Creations, world.Placements);
        var program = builder.Build();
        var tiles = program.Instances.Where(static instance => instance.HasClosingBox).ToArray();
        Assert.True(tiles.Length > 1);
        Assert.Contains(tiles, static tile => !tile.SiblingFaces.IsEmpty);
        foreach (var tile in tiles) {
            var (low, high) = tile.Box!.Value;
            foreach (var (first, last) in tile.SiblingFaces.Span) {
                var axis = first.X == last.X ? 0 : first.Y == last.Y ? 1 : 2;
                Assert.True(first[axis] == low[axis] || first[axis] == high[axis]);
                Assert.Equal(first[axis], last[axis]);
                Assert.Contains(tiles, other => other.Box is { } box &&
                    box.Low[axis] < first[axis] && box.High[axis] > last[axis] &&
                    Vector3.Min(box.High, last) == last && Vector3.Max(box.Low, first) == first);
            }
        }
    }

    [Fact]
    public void ARelievedTemplateIsPreparedByAJobBeforeItsEmissionAndOnceAProcess() {
        var (world, row) = World(ground: Ground(name: "prepared-ground"));
        var assets = new WorldRigidAssets();

        assets.ReconcileStatic(definition: world, placements: [row]);
        Assert.False(condition: assets.TryPrepareStatic(isolation: null, jobs: null, text: null));
        TestLiveness.Until(
            step: () => assets.TryPrepareStatic(isolation: null, jobs: null, text: null),
            reason: () => "the template's preparation never landed"
        );

        var other = new WorldRigidAssets();

        other.ReconcileStatic(definition: world, placements: [row]);
        Assert.True(condition: other.TryPrepareStatic(isolation: null, jobs: null, text: null));

        // The template emitted at another seed is another way of emitting it, prepared apart.
        var (reseeded, reseededRow) = World(ground: world.Creations[0], seed: 7UL);
        var seeded = new WorldRigidAssets();

        seeded.ReconcileStatic(definition: reseeded, placements: [reseededRow]);
        Assert.False(condition: seeded.TryPrepareStatic(isolation: null, jobs: null, text: null));
        TestLiveness.Until(
            step: () => seeded.TryPrepareStatic(isolation: null, jobs: null, text: null),
            reason: () => "the reseeded template's preparation never landed"
        );
    }
    [Fact]
    public void ATemplateWithoutReliefIsPreparedAlready() {
        var plain = CreationFixtures.Prototype(document: CreationFixtures.Document(name: "plain-slab", palette: CreationFixtures.Grey,
            shapes: [CreationFixtures.Shape(scale: new Vector3(x: 80f, y: 1f, z: 80f), type: SdfSolidPrimitive.Box)]), id: "plain-slab");
        var (world, row) = World(ground: plain);
        var assets = new WorldRigidAssets();

        assets.ReconcileStatic(definition: world, placements: [row]);
        Assert.True(condition: assets.TryPrepareStatic(isolation: null, jobs: null, text: null));
    }
}
