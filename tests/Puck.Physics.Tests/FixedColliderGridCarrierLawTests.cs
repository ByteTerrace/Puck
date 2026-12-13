using Puck.Abstractions.Memory;
using Puck.Maths;

namespace Puck.Physics.Tests;

// The grid's cells at the ends of the Q48.16 carrier, where narrowing a cell coordinate or multiplying unbounded spans
// once lost pieces, answered an occupied region empty, or never ended: what a running World cannot reach.
public sealed class FixedColliderGridCarrierLawTests {
    private static FixedAabb Box(double x, double y, double z, double half) => FixedAabb.FromCenter(
        center: new FixedVector3(X: FixedQ4816.FromDouble(value: x), Y: FixedQ4816.FromDouble(value: y), Z: FixedQ4816.FromDouble(value: z)),
        extent: new FixedVector3(X: FixedQ4816.FromDouble(value: half), Y: FixedQ4816.FromDouble(value: half), Z: FixedQ4816.FromDouble(value: half)));

    [Fact]
    public void TheWholeWorldQueriesEveryCollider() {
        var boxes = Enumerable.Range(start: 0, count: 40).Select(selector: index => Box(x: index, y: 0, z: 0, half: 0.25)).ToArray();
        var grid = new FixedColliderGrid(boxes: boxes);
        using var held = new ScratchContext().List<int>();
        var candidates = grid.Candidates(boxes: boxes, region: FixedAabb.Everywhere, scratch: held, skin: FixedQ4816.Zero);

        Assert.False(condition: candidates.IsActive);
        Assert.False(condition: grid.TryWalk(boxes: boxes, region: FixedAabb.Everywhere, skin: FixedQ4816.Zero, walk: out _));
    }
    [Fact]
    public void APieceStraddlingAWideCellCoordinateIsKept() {
        // 2^33 units is the cell coordinate 2^31: past int, so a narrowed coordinate wrapped there.
        var far = Math.Pow(x: 2.0, y: 33.0);
        FixedAabb[] boxes = [Box(x: far, y: 0, z: 0, half: 1.0)];
        var grid = new FixedColliderGrid(boxes: boxes);
        using var held = new ScratchContext().List<int>();
        var candidates = grid.Candidates(boxes: boxes, region: Box(x: far, y: 0, z: 0, half: 0.5), scratch: held, skin: FixedQ4816.Zero);

        Assert.True(condition: candidates.IsActive);
        Assert.Equal(expected: [0], actual: candidates.Indices.ToArray());
        Assert.True(condition: grid.TryWalk(boxes: boxes, region: Box(x: far, y: 0, z: 0, half: 0.5), skin: FixedQ4816.Zero, walk: out var walk));
        var walked = new List<int>();

        foreach (var index in walk) {
            walked.Add(item: index);
        }
        Assert.Equal(expected: [0], actual: walked.Distinct());
    }
    [Fact]
    public void AnEverywhereRegionNarrowsAManyPiecedPartitionToTheField() {
        var pieces = Enumerable.Range(start: 0, count: 40).Select(selector: index =>
            new FixedFieldPiece(Exact: null, Reach: FixedFieldReach.Oriented(center: new FixedVector3(X: FixedQ4816.FromInteger(value: index), Y: FixedQ4816.Zero, Z: FixedQ4816.Zero),
                halfExtent: new FixedVector3(X: FixedQ4816.One, Y: FixedQ4816.One, Z: FixedQ4816.One), rotation: FixedQuaternion.Identity)));
        var partition = new FixedFieldPartition(carves: [], pieces: pieces);

        Assert.Equal(expected: FixedFieldRegion.Field, actual: partition.Narrow(collider: out _, region: FixedAabb.Everywhere));
    }
}
