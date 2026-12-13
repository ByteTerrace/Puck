using Puck.Abstractions.Documents;
using Puck.Assets.Documents;
using System.Text.Json.Serialization;
using Puck.Maths;

namespace Puck.World;

/// <summary>A closed spatial region vocabulary consumed by <see cref="WorldDistribution"/>.</summary>
[JsonDerivedType(typeof(WorldDistributionRegion.Disc), typeDiscriminator: "disc")]
[JsonDerivedType(typeof(WorldDistributionRegion.Points), typeDiscriminator: "points")]
[JsonDerivedType(typeof(WorldDistributionRegion.Lattice), typeDiscriminator: "lattice")]
[JsonDerivedType(typeof(WorldDistributionRegion.Noise), typeDiscriminator: "noise")]
[JsonDerivedType(typeof(WorldDistributionRegion.Hex), typeDiscriminator: "hex")]
[JsonPolymorphic(TypeDiscriminatorPropertyName = "$type")]
public abstract record WorldDistributionRegion {
    private WorldDistributionRegion() { }

    /// <summary>A planar disc centered on the consumer's origin.</summary>
    /// <param name="Radius">The disc radius.</param>
    /// <param name="SampleCount">The radial fill count, or null to use the consumer's requested count.</param>
    public sealed record Disc(float Radius, int? SampleCount = null) : WorldDistributionRegion;
    /// <summary>A cycle of authored spawn poses, each expanded by a planar square.</summary>
    /// <param name="Names">The spawn-point names.</param>
    /// <param name="HalfExtent">The square half-extent on X and Z.</param>
    public sealed record Points([property: DocumentName(WorldNameKind.SpawnPoint, WorldNameRole.Names)] IReadOnlyList<string> Names, float HalfExtent) : WorldDistributionRegion;
    /// <summary>A finite two-axis lattice local to a placement.</summary>
    /// <param name="StepA">The first per-copy step.</param>
    /// <param name="CountA">The copy count along <paramref name="StepA"/>.</param>
    /// <param name="StepB">The second per-copy step.</param>
    /// <param name="CountB">The copy count along <paramref name="StepB"/>.</param>
    public sealed record Lattice(DocumentVector3 StepA, int CountA, DocumentVector3 StepB, int CountB) : WorldDistributionRegion;
    /// <summary>Deterministic hash-lattice fBm patch admission over a placement-local grid, centered on the
    /// placement — one instance at the center of every admitted cell. The placement twin of
    /// <see cref="WorldLatticeFill.Noise"/>: same fixed-point fBm, same seed fold against
    /// <c>generation.worldSeed</c>, same threshold semantics; here admission stamps a creation copy instead of
    /// writing a field value.</summary>
    /// <param name="CellSize">The local grid's cubic cell edge, world units.</param>
    /// <param name="Width">Cells along the placement's local +X.</param>
    /// <param name="Depth">Cells along the placement's local +Z.</param>
    /// <param name="Frequency">Noise-cell edge in lattice cells (see <see cref="WorldLatticeFill.Noise.Frequency"/>). At least 1.</param>
    /// <param name="Threshold">The patch admission level in [0, 1); higher = sparser patches.</param>
    /// <param name="Octaves">Octave count, 1..4.</param>
    /// <param name="Seed">The hash seed, folded with the world seed.</param>
    public sealed record Noise(float CellSize, int Width, int Depth, int Frequency, float Threshold, int Octaves, uint Seed = 0u) : WorldDistributionRegion;
    /// <summary>A hexagonal disk of instances on the placement's local X/Z plane, one at the centre of every cell
    /// within <paramref name="Radius"/> rings of the placement's origin, in <see cref="HexagonalIndex"/> order: instance
    /// <c>i</c> stands where a <c>hex</c> topology of the same radius and cell size centres its cell <c>i</c>
    /// (<see cref="HexagonalCoordinate.PlanarCentre"/>), so a deal over a board keyed by cell ordinal stands each
    /// child on its own cell.</summary>
    /// <param name="CellSize">The distance between neighbouring centres, in metres.</param>
    /// <param name="Radius">The ring count around the centre cell.</param>
    public sealed record Hex(float CellSize, int Radius) : WorldDistributionRegion {
        /// <summary>Gets the number of instances the disk holds: <see cref="HexagonalIndex.DiskCount"/> of its radius.</summary>
        public int Count => checked((int)HexagonalIndex.DiskCount(radius: Radius));

        /// <summary>Returns the instances' placement-local offsets, in cell order, in fixed point.</summary>
        /// <returns>The offsets, Y zero.</returns>
        /// <exception cref="ArgumentOutOfRangeException"><see cref="Radius"/> is negative.</exception>
        public FixedVector3[] FixedOffsets() {
            var cellSize = FixedQ4816.FromDouble(value: CellSize);
            var offsets = new FixedVector3[Count];

            for (var cell = 0; (cell < offsets.Length); cell++) {
                var (x, z) = new HexagonalIndex(value: cell).ToCoordinate().PlanarCentre(cellSize: cellSize);

                offsets[cell] = new FixedVector3(X: x, Y: FixedQ4816.Zero, Z: z);
            }

            return offsets;
        }
    }
}
/// <summary>A spatial region composed with the deterministic sequence that fills it.</summary>
/// <param name="Region">The region to fill.</param>
/// <param name="Fill">The per-index fill sequence.</param>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record WorldDistribution(WorldDistributionRegion Region, WorldSequence Fill) {
    /// <summary>Gets the inert distribution a world declaring no <c>population.distribution</c> and no spawn point
    /// resolves to (<see cref="WorldDefinition.PopulationDistribution"/>; one with a spawn point stands its stand-ins
    /// about it) — the smallest valid disc (the validator's positive-radius floor admits no zero disc here) with an inert
    /// fill sequence.</summary>
    public static WorldDistribution Default { get; } = new(
        Region: new WorldDistributionRegion.Disc(
            Radius: 0.01f,
            SampleCount: 1
        ),
        Fill: WorldSequence.AdditiveDefault
    );
}
/// <summary>The one-time fixed-point compilation of a population distribution.</summary>
/// <param name="Radius">The disc radius or point-square half-extent.</param>
/// <param name="SampleCount">The authored radial sample count, or zero to use the requested count.</param>
/// <param name="Points">Resolved spawn poses for a points region, or null for a disc.</param>
/// <param name="Fill">The authored deterministic fill sequence.</param>
public readonly record struct FixedWorldDistribution(FixedQ4816 Radius, int SampleCount, FixedSpawnPoint[]? Points, WorldSequence Fill) {
    /// <summary>Compiles a disc or points distribution against the definition's spawn poses.</summary>
    /// <param name="distribution">The authored distribution to compile.</param>
    /// <param name="spawnPoints">The definition's spawn points, resolved for a points region.</param>
    /// <returns>The fixed-point compiled distribution.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="distribution"/>'s region is neither a <see cref="WorldDistributionRegion.Disc"/> nor a <see cref="WorldDistributionRegion.Points"/> region.</exception>
    public static FixedWorldDistribution Compile(WorldDistribution distribution, IReadOnlyList<WorldSpawnPoint> spawnPoints) {
        return distribution.Region switch {
            WorldDistributionRegion.Disc disc => new FixedWorldDistribution(
            Radius: FixedQ4816.FromDouble(value: disc.Radius),
            SampleCount: (disc.SampleCount ?? 0),
            Points: null,
            Fill: distribution.Fill
        ),
            WorldDistributionRegion.Points points => new FixedWorldDistribution(
            Radius: FixedQ4816.FromDouble(value: points.HalfExtent),
            SampleCount: 0,
            Points: points.Names.Select(selector: name => {
                var point = WorldDefinitionRows.FindSpawnPoint(
                    id: name,
                    spawnPoints: spawnPoints
                )!.Value;

                return FixedSpawnPoint.Compile(point: in point);
            }).ToArray(),
            Fill: distribution.Fill
        ),
            _ => throw new InvalidOperationException(message: "A population distribution must use a disc or points region."),
        };
    }
}
