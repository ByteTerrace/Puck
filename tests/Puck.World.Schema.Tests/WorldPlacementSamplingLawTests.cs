using System.Numerics;
using Xunit;

using Puck.Assets.Documents;

namespace Puck.World.Schema.Tests;

/// <summary>
/// THE LAW: a placement's Noise distribution resolves the same instance offsets from the same document and
/// world seed, on every construction — bit-for-bit, Q48.16 throughout — and a rerolled seed moves the pattern. The
/// placement twin of <c>Puck.Physics.Tests.FieldLatticeLawTests</c>'s field-fill laws.
/// </summary>
public sealed class WorldPlacementSamplingLawTests {
    private static WorldPlacement Placement(WorldDistributionRegion region) => new(
        Id: "field",
        PrototypeId: "marker",
        Position: new DocumentVector3(value: Vector3.Zero),
        YawDegrees: 0f,
        Scale: 1f,
        Distribution: new WorldDistribution(
            Region: region,
            Fill: new WorldSequence(
                Name: WorldSequence.None,
                Offset: 0,
                Step: 0f
            )
        )
    );

    [Fact]
    public void ALatticeDistributionResolvesNoSampledOffsets() {
        var placement = Placement(region: new WorldDistributionRegion.Lattice(
            StepA: new DocumentVector3(
                x: 1f,
                y: 0f,
                z: 0f
            ),
            CountA: 3,
            StepB: new DocumentVector3(
                x: 0f,
                y: 0f,
                z: 1f
            ),
            CountB: 2
        ));

        Assert.Null(@object: WorldPlacementStamp.SampledFixedOffsetsFor(
            placement: placement,
            worldSeed: 1UL
        ));
    }
    [Fact]
    public void ANoiseDistributionIsBitIdenticalAcrossResolvesAndMovesWithTheWorldSeed() {
        var placement = Placement(region: new WorldDistributionRegion.Noise(
            CellSize: 1f,
            Depth: 16,
            Frequency: 4,
            Octaves: 3,
            Seed: 7u,
            Threshold: 0.4f,
            Width: 16
        ));

        var a = WorldPlacementStamp.SampledFixedOffsetsFor(
            placement: placement,
            worldSeed: 5UL
        )!;
        var b = WorldPlacementStamp.SampledFixedOffsetsFor(
            placement: placement,
            worldSeed: 5UL
        )!;
        var rerolled = WorldPlacementStamp.SampledFixedOffsetsFor(
            placement: placement,
            worldSeed: 6UL
        )!;

        Assert.Equal(
            actual: b.Count,
            expected: a.Count
        );

        for (var index = 0; (index < a.Count); index++) {
            Assert.Equal(
                actual: b[index],
                expected: a[index]
            );
        }

        // Patchy, not degenerate: some cells admitted, not the whole 16x16 grid.
        Assert.InRange(
            actual: a.Count,
            high: ((16 * 16) - 1),
            low: 1
        );
        Assert.NotEqual(
            actual: rerolled.Count,
            expected: a.Count
        );
    }
    [Fact]
    public void TheNoiseCeilingIsWorstCase() {
        var noise = Placement(region: new WorldDistributionRegion.Noise(
            CellSize: 1f,
            Width: 16,
            Depth: 16,
            Frequency: 4,
            Octaves: 3,
            Threshold: 0.4f
        ));

        Assert.Equal(
            actual: WorldPlacementStamp.MaterializedCopyCeiling(placement: noise),
            expected: (16L * 16L)
        );

        var admitted = WorldPlacementStamp.SampledFixedOffsetsFor(
            placement: noise,
            worldSeed: 9UL
        )!.Count;

        Assert.True(condition: (admitted <= WorldPlacementStamp.MaterializedCopyCeiling(placement: noise)));
    }
}
