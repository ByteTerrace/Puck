using Puck.Maths;

namespace Puck.World.Authoring;

/// <summary>
/// Deterministic hash-lattice placement sampling — the document-neutral engine behind a placement distribution's
/// Noise region (see <c>Puck.World.WorldDistributionRegion.Noise</c>), resolving the
/// placement-local instance offsets a static placement multiplies into. Routes through
/// <see cref="Pcg3dLatticeNoise"/> — the same integer PCG3D mix, the same quintic-smoothed value noise, the same
/// Q48.16 arithmetic throughout as <c>Puck.Physics.Fields.FieldLattice</c>'s Noise field fill — so a
/// scattered stand of trees and a patchy field paint agree on what "the same seed" means. Every decision is
/// integer/fixed-point; no float ever enters the admission or position math (placements feed colliders, which are
/// simulation state).
/// </summary>
public static class CreationStampSampling {
    private static FixedQ4816 GridHalfExtent(FixedQ4816 cellSize, int count) => ((cellSize * FixedQ4816.FromInteger(value: count)) / FixedQ4816.FromInteger(value: 2));

    /// <summary>The worst-case, seed-independent cell count a Noise region could ever admit — width x depth, the
    /// threshold-approaches-zero limit where every cell passes. The ACTUAL admitted count is threshold/seed
    /// dependent and only known by resolving (<see cref="ResolveNoise"/>); this bound is what the document validator
    /// checks against the engine's static-instance ceiling without paying for the fBm evaluation on every apply.</summary>
    /// <param name="width">Cells along the placement's local +X.</param>
    /// <param name="depth">Cells along the placement's local +Z.</param>
    public static long NoiseInstanceCeiling(int width, int depth) => (((long)Math.Max(
        val1: width,
        val2: 0
    )) * Math.Max(
        val1: depth,
        val2: 0
    ));
    /// <summary>Resolves a Noise region's admitted-cell local offsets (Y = 0), centered on the placement origin —
    /// fixed-point hash-lattice fBm (<see cref="Pcg3dLatticeNoise.Fbm01"/>) over the cell index, threshold-admitted, the
    /// placement twin of <c>FieldLattice.ApplyNoiseFill</c>. One instance per admitted cell, at the cell's center.</summary>
    /// <param name="cellSize">The local grid's cubic cell edge, world units.</param>
    /// <param name="width">Cells along the placement's local +X.</param>
    /// <param name="depth">Cells along the placement's local +Z.</param>
    /// <param name="frequency">Noise-cell edge in lattice cells. At least 1.</param>
    /// <param name="threshold">The patch admission level in [0, 1).</param>
    /// <param name="octaves">Octave count, 1..4.</param>
    /// <param name="seed">The hash seed, folded with <paramref name="worldSeed"/>.</param>
    /// <param name="worldSeed">The world's reroll seed (<c>generation.worldSeed</c>).</param>
    public static FixedVector3[] ResolveNoise(FixedQ4816 cellSize, int width, int depth, int frequency, FixedQ4816 threshold, int octaves, uint seed, ulong worldSeed) {
        var effectiveWidth = Math.Max(
            val1: width,
            val2: 0
        );
        var effectiveDepth = Math.Max(
            val1: depth,
            val2: 0
        );
        var effectiveOctaves = Math.Max(
            val1: 1,
            val2: octaves
        );
        var hashSeed = (seed ^ PackedIntPair.FoldXor(value: worldSeed));
        var half = (cellSize / FixedQ4816.FromInteger(value: 2));
        var originX = (-GridHalfExtent(
            cellSize: cellSize,
            count: effectiveWidth
        ));
        var originZ = (-GridHalfExtent(
            cellSize: cellSize,
            count: effectiveDepth
        ));
        var offsets = new List<FixedVector3>(capacity: (effectiveWidth * effectiveDepth));

        for (var z = 0; (z < effectiveDepth); z++) {
            for (var x = 0; (x < effectiveWidth); x++) {
                var n = Pcg3dLatticeNoise.Fbm01(
                    cellX: x,
                    cellZ: z,
                    frequency: frequency,
                    octaves: effectiveOctaves,
                    seed: hashSeed
                );

                if (n < threshold) {
                    continue;
                }

                offsets.Add(item: new FixedVector3(
                    X: ((originX + (cellSize * FixedQ4816.FromInteger(value: x))) + half),
                    Y: FixedQ4816.Zero,
                    Z: ((originZ + (cellSize * FixedQ4816.FromInteger(value: z))) + half)
                ));
            }
        }

        return offsets.ToArray();
    }
}
