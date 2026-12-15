using System.Numerics;
using Puck.SignedDistance;
using Xunit;

namespace Puck.SdfVm.Tests;

// What gives way in the mesh region when the names do not all fit (SdfMeshRegionArena.Plan): a floor named ahead before
// a draw's mesh, a product named ahead before a draw's mesh, and the least wanted draw before the most wanted. Each
// arena holds room for exactly one of the meshes, which are all one size.
public sealed class SdfMeshRegionArenaLawTests {
    // A mesh of one triangle; every one is the same size, so an arena holding one holds any of them.
    private static SdfMesh Triangle() => new(positions: new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, indices: new uint[] { 0, 1, 2 });
    private static SdfMeshRegionArena RoomForOne(SdfMesh mesh) => new(limitBytes: (((ulong)SdfMeshRegion.PlacedWordsOf(mesh: mesh)) * sizeof(uint)));

    [Fact]
    public void SparseAddressesStayPutUntilANamedMeshNeedsAContiguousRun() {
        var small = new[] { Triangle(), Triangle(), Triangle(), Triangle() };
        var words = SdfMeshRegion.PlacedWordsOf(small[0]);
        var stride = (words + 3) & ~3;
        using var arena = new SdfMeshRegionArena(retainedSlackWords: 0, limitBytes: (ulong)(4 * stride * sizeof(uint)));
        arena.TrackChunks(4096);
        foreach (var mesh in small) { arena.Name(mesh); }
        arena.Plan();
        var last = arena.Placements[small[3]];
        arena.Unname(small[0]);
        arena.Unname(small[2]);
        arena.Plan();
        Assert.Equal(last, arena.Placements[small[3]]);
        Assert.Empty(arena.Moved);
        Assert.Equal(4096L, arena.HeldWords);

        var larger = new SdfMesh(new Vector3[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY, Vector3.One },
            new uint[] { 0, 1, 2, 1, 2, 3 });
        Assert.InRange(SdfMeshRegion.PlacedWordsOf(larger), stride + 1, stride * 2);
        arena.Name(larger);
        arena.Plan();
        Assert.Contains(larger, arena.Refused);
        Assert.Contains(small[3], arena.Moved);
        arena.ReleaseMoveSources();
        arena.Plan();
        Assert.Contains(larger, arena.Placements.Keys);
    }

    [Fact]
    public void DrawAndAheadFloorClaimsProtectTheSameWordsOnce() {
        var mesh = Triangle();
        var words = (long)SdfMeshRegion.PlacedWordsOf(mesh);
        using var arena = RoomForOne(mesh);
        arena.Name(mesh);
        arena.NameAhead(mesh, product: true);
        Assert.Equal(0L, arena.FloorWords);
        arena.NameAhead(mesh, product: false);
        arena.Name(mesh, floor: true);
        arena.Name(mesh, floor: true);
        Assert.Equal(words, arena.FloorWords);
        arena.UnnameAhead(mesh, product: false);
        arena.Unname(mesh, floor: true);
        Assert.Equal(words, arena.FloorWords);
        arena.Unname(mesh, floor: true);
        Assert.Equal(0L, arena.FloorWords);
        Assert.Equal(words, arena.NamedWords);
    }

    [Fact]
    public void AFloorNamedAheadIsPlacedBeforeADrawsDetailThatFindsNoRoomBesideIt() {
        var floor = Triangle();
        var detail = Triangle();
        using var arena = RoomForOne(mesh: floor);

        arena.Name(mesh: detail);
        arena.NameAhead(mesh: floor, product: false);
        arena.Plan();

        Assert.True(condition: arena.Placements.ContainsKey(key: floor));
        Assert.Contains(expected: detail, collection: arena.Refused);
        Assert.Empty(collection: arena.AheadRefused);
    }
    [Fact]
    public void ADrawsMeshTakesTheWordsOfAProductNamedAheadBeforeItIsRefused() {
        var product = Triangle();
        var detail = Triangle();
        using var arena = RoomForOne(mesh: product);

        arena.NameAhead(mesh: product, product: true);
        arena.Plan();
        Assert.True(condition: arena.Placements.ContainsKey(key: product));

        arena.Name(mesh: detail);
        arena.Plan();

        Assert.True(condition: arena.Placements.ContainsKey(key: detail));
        Assert.False(condition: arena.Placements.ContainsKey(key: product));
        Assert.Contains(expected: product, collection: arena.AheadRefused);
        Assert.Contains(expected: product, collection: arena.Forgotten);
        Assert.Empty(collection: arena.Refused);
        Assert.Equal(expected: 1L, actual: arena.Displaced);
    }
    [Fact]
    public void AFloorNamedAheadIsNeverTakenForADrawsMesh() {
        var floor = Triangle();
        var detail = Triangle();
        using var arena = RoomForOne(mesh: floor);

        arena.NameAhead(mesh: floor, product: false);
        arena.Plan();
        arena.Name(mesh: detail);
        arena.Plan();

        Assert.True(condition: arena.Placements.ContainsKey(key: floor));
        Assert.Contains(expected: detail, collection: arena.Refused);
        Assert.Equal(expected: 0L, actual: arena.Displaced);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DrawsThatDoNotAllFitArePlacedMostWantedFirst(bool wantedFirst) {
        var wanted = Triangle();
        var unwanted = Triangle();
        using var arena = RoomForOne(mesh: wanted);

        // Either naming order: the plan ranks them, so which was named first decides nothing.
        if (wantedFirst) { arena.Name(mesh: wanted); arena.Name(mesh: unwanted); } else { arena.Name(mesh: unwanted); arena.Name(mesh: wanted); }
        arena.Plan(priorityOf: mesh => (ReferenceEquals(objA: mesh, objB: wanted) ? 4f : 1f));

        Assert.True(condition: arena.Placements.ContainsKey(key: wanted));
        Assert.Contains(expected: unwanted, collection: arena.Refused);
        Assert.Equal(expected: 1L, actual: arena.PriorityPlans);
    }
    [Fact]
    public void DrawsThatAllFitArePlacedWithoutBeingRanked() {
        var first = Triangle();
        var second = Triangle();
        using var arena = new SdfMeshRegionArena();
        var asked = 0;

        arena.Name(mesh: first);
        arena.Name(mesh: second);
        arena.Plan(priorityOf: _ => { asked++; return 1f; });

        Assert.True(condition: arena.Placements.ContainsKey(key: first));
        Assert.True(condition: arena.Placements.ContainsKey(key: second));
        Assert.Equal(expected: 0, actual: asked);
        Assert.Equal(expected: 0L, actual: arena.PriorityPlans);
    }

    // Two bodies wearing one look rest on their own slots at their own roots (SdfMeshPathBake.Forms.cs): each form's
    // geometry is keyed in its own slot's frame, so both key one geometry, and the library holds one mesh both take.
    [Fact]
    public void TwoBodiesRestingInOneLookShareOneBakeOfIt() {
        var builder = new SdfProgramBuilder();
        var material = builder.AddMaterial(material: new SdfMaterial(Vector3.One));

        for (var slot = 0; (slot < 2); slot++) {
            builder.BeginInstanceDynamic(slot: slot, boundOffset: Vector3.Zero, boundRadius: 2, separateBake: true, boundInSlotFrame: true);
            builder.ResetPoint().TransformDynamic(slot: slot).Box(halfExtents: new Vector3(x: 0.4f, y: 0.6f, z: 0.3f), material: material, round: 0.05f);
            builder.EndInstance();
        }

        var program = builder.Build();
        DynamicTransform[] roots = [
            new(Vector3.Zero, Quaternion.Identity),
            new(new Vector3(x: 7.5f, y: 0.25f, z: -3f), Quaternion.CreateFromAxisAngle(axis: Vector3.UnitY, angle: 1.1f)),
        ];
        var groups = SdfMeshBakeGroup.Plan(program, roots, 40, static (selector, dynamic) => new SdfMeshBakeGroup(dynamic: dynamic, selector: selector)).OrderBy(keySelector: static group => group.Slot).ToArray();

        Assert.Equal(expected: 2, actual: groups.Length);
        Assert.Equal(expected: groups[0].Sealed, actual: groups[1].Sealed);

        using var library = new SdfMeshLibrary();
        var stored = library.Store(groups[0].Sealed, Triangle(), groups[0].MaterialOrder);

        Assert.True(condition: library.TryTake(geometry: groups[1].Sealed, materials: groups[1].MaterialOrder, mesh: out var taken));
        Assert.Same(expected: stored, actual: taken);
        Assert.Equal(expected: 1, actual: library.Count);
    }
}
