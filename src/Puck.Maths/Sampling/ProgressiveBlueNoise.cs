using System.Runtime.InteropServices;

namespace Puck.Maths;

/// <summary>One deterministic 2D progressive blue-noise sample.</summary>
/// <param name="X">World X coordinate in Q48.16 units.</param>
/// <param name="Z">World Z coordinate in Q48.16 units.</param>
/// <param name="Rank">Progressive density rank in <c>(0, 1)</c>; a point is kept at density <c>d</c> iff <c>Rank &lt; d</c>.</param>
/// <param name="CanonicalId">Window- and <c>CellSize</c>-invariant 64-bit identity derived from seed, tile, and tile-local index.</param>
/// <param name="Hash">Deterministic per-sample uniform value in <c>[0, 1)</c>.</param>
public readonly record struct ProgressiveBlueNoiseSample2D(
    FixedQ4816 X,
    FixedQ4816 Z,
    FixedQ4816 Rank,
    ulong CanonicalId,
    FixedQ4816 Hash
);
/// <summary>One deterministic 3D progressive blue-noise sample.</summary>
/// <param name="Position">World position in Q48.16 units.</param>
/// <param name="Rank">Progressive density rank in <c>(0, 1)</c>; a point is kept at density <c>d</c> iff <c>Rank &lt; d</c>.</param>
/// <param name="CanonicalId">Window- and <c>CellSize</c>-invariant 64-bit identity derived from seed, tile, and tile-local index.</param>
/// <param name="Hash">Deterministic per-sample uniform value in <c>[0, 1)</c>.</param>
public readonly record struct ProgressiveBlueNoiseSample3D(
    FixedVector3 Position,
    FixedQ4816 Rank,
    ulong CanonicalId,
    FixedQ4816 Hash
);
/// <summary>Deterministic pure integer / Q48.16 Edge/Face-Wang progressive blue-noise samplers in 2D and 3D.</summary>
/// <remarks>Tiles meet seamlessly without duplicate or pinched seam points across tile boundaries. Points within each
/// tile are sorted by ascending <see cref="ProgressiveBlueNoiseSample2D.Rank"/> so callers can thin smoothly by density
/// or distance and break out of each tile early.</remarks>
public static class ProgressiveBlueNoise {
    /// <summary>Points stored per 2D Wang tile.</summary>
    public const int PointsPerTile2D = 64;
    /// <summary>Number of average point spacings spanning one 2D Wang tile edge.</summary>
    public const int MacroScale2D = 8;
    /// <summary>Points stored per 3D Wang cube tile.</summary>
    public const int PointsPerTile3D = 64;
    /// <summary>Number of average point spacings spanning one 3D Wang cube edge.</summary>
    public const int MacroScale3D = 4;

    private const int TileSpanQ16 = 65536;
    private const int StripWidth2D = 8192; // 1 / 8 of tile
    private const int StripUpper2D = (TileSpanQ16 - StripWidth2D); // 57344
    private const int StripCount2D = 6; // per single strip: 6 * 4 = 24 strip points, 40 remaining points
    private const int StripWidth3D = 8192; // 1 / 8 of cube
    private const int StripUpper3D = (TileSpanQ16 - StripWidth3D); // 57344
    private const int FaceCount3D = 4; // per single face slab: 4 * 6 = 24 face points, 40 remaining points
    private const uint EdgeHorizontalStream = 0x9E3779B9U;
    private const uint EdgeVerticalStream = 0x517CC1B7U;
    private const uint FaceXStream = 0x243F6A88U;
    private const uint FaceYStream = 0x85A308D3U;
    private const uint FaceZStream = 0x13198A2EU;

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct TilePoint2D(int X, int Z, FixedQ4816 Rank, byte SourceIndex);
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct TilePoint3D(int X, int Y, int Z, FixedQ4816 Rank, byte SourceIndex);

    private static readonly TilePoint2D[][] Tiles2D = BuildTiles2D();
    private static readonly TilePoint3D[][] Tiles3D = BuildTiles3D();

    /// <summary>Emits 2D progressive blue-noise points inside the half-open box <c>[min, max)</c> at full density.</summary>
    public static void SampleRegion2D(
        FixedQ4816 minX,
        FixedQ4816 minZ,
        FixedQ4816 maxX,
        FixedQ4816 maxZ,
        FixedQ4816 spacing,
        uint seed,
        List<ProgressiveBlueNoiseSample2D> destination
    ) => SampleRegion2D(
        minX: minX,
        minZ: minZ,
        maxX: maxX,
        maxZ: maxZ,
        spacing: spacing,
        seed: seed,
        maxRank: FixedQ4816.One,
        destination: destination
    );
    /// <summary>Emits 2D progressive blue-noise points inside <c>[min, max)</c> whose rank is strictly below <paramref name="maxRank"/>.</summary>
    public static void SampleRegion2D(
        FixedQ4816 minX,
        FixedQ4816 minZ,
        FixedQ4816 maxX,
        FixedQ4816 maxZ,
        FixedQ4816 spacing,
        uint seed,
        FixedQ4816 maxRank,
        List<ProgressiveBlueNoiseSample2D> destination
    ) {
        ArgumentNullException.ThrowIfNull(argument: destination);
        foreach (var sample in Region2D(maxRank: maxRank, maxX: maxX, maxZ: maxZ, minX: minX, minZ: minZ, seed: seed, spacing: spacing)) {
            destination.Add(item: sample);
        }
    }
    /// <summary>Returns the 2D progressive blue-noise points inside <c>[min, max)</c> whose rank is strictly below
    /// <paramref name="maxRank"/>, generated as they are enumerated, tile by tile in ascending z then x, each tile's
    /// points in ascending rank: the points <see cref="SampleRegion2D(FixedQ4816, FixedQ4816, FixedQ4816, FixedQ4816, FixedQ4816, uint, FixedQ4816, List{ProgressiveBlueNoiseSample2D})"/>
    /// lists, in the same order, with nothing stored.</summary>
    /// <param name="minX">The box's least X, inclusive.</param>
    /// <param name="minZ">The box's least Z, inclusive.</param>
    /// <param name="maxX">The box's greatest X, exclusive.</param>
    /// <param name="maxZ">The box's greatest Z, exclusive.</param>
    /// <param name="spacing">The average point spacing; strictly positive.</param>
    /// <param name="seed">The pattern's seed.</param>
    /// <param name="maxRank">The rank every point lies strictly below; one or more is full density.</param>
    /// <returns>The points, enumerated without allocation.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="spacing"/> is not strictly positive.</exception>
    public static RegionSamples2D Region2D(FixedQ4816 minX, FixedQ4816 minZ, FixedQ4816 maxX, FixedQ4816 maxZ, FixedQ4816 spacing, uint seed, FixedQ4816 maxRank) {
        if (spacing <= FixedQ4816.Zero) {
            throw new ArgumentOutOfRangeException(paramName: nameof(spacing), message: "Sampling spacing must be strictly positive.");
        }
        return new RegionSamples2D(maxRank: maxRank, maxX: maxX, maxZ: maxZ, minX: minX, minZ: minZ, seed: seed, spacing: spacing);
    }
    /// <summary>Emits 3D progressive blue-noise points inside the half-open box <c>[min, max)</c> at full density.</summary>
    public static void SampleRegion3D(
        FixedVector3 min,
        FixedVector3 max,
        FixedQ4816 spacing,
        uint seed,
        List<ProgressiveBlueNoiseSample3D> destination
    ) => SampleRegion3D(
        min: min,
        max: max,
        spacing: spacing,
        seed: seed,
        maxRank: FixedQ4816.One,
        destination: destination
    );
    /// <summary>Emits 3D progressive blue-noise points inside <c>[min, max)</c> whose rank is strictly below <paramref name="maxRank"/>.</summary>
    public static void SampleRegion3D(
        FixedVector3 min,
        FixedVector3 max,
        FixedQ4816 spacing,
        uint seed,
        FixedQ4816 maxRank,
        List<ProgressiveBlueNoiseSample3D> destination
    ) {
        ArgumentNullException.ThrowIfNull(argument: destination);
        foreach (var sample in Region3D(max: max, maxRank: maxRank, min: min, seed: seed, spacing: spacing)) {
            destination.Add(item: sample);
        }
    }
    /// <summary>Returns the 3D progressive blue-noise points inside <c>[min, max)</c> whose rank is strictly below
    /// <paramref name="maxRank"/>, generated as they are enumerated, tile by tile in ascending z, then y, then x, each
    /// tile's points in ascending rank: the points
    /// <see cref="SampleRegion3D(FixedVector3, FixedVector3, FixedQ4816, uint, FixedQ4816, List{ProgressiveBlueNoiseSample3D})"/>
    /// lists, in the same order, with nothing stored.</summary>
    /// <param name="min">The box's least corner, inclusive.</param>
    /// <param name="max">The box's greatest corner, exclusive.</param>
    /// <param name="spacing">The average point spacing; strictly positive.</param>
    /// <param name="seed">The pattern's seed.</param>
    /// <param name="maxRank">The rank every point lies strictly below; one or more is full density.</param>
    /// <returns>The points, enumerated without allocation.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="spacing"/> is not strictly positive.</exception>
    public static RegionSamples3D Region3D(FixedVector3 min, FixedVector3 max, FixedQ4816 spacing, uint seed, FixedQ4816 maxRank) {
        if (spacing <= FixedQ4816.Zero) {
            throw new ArgumentOutOfRangeException(paramName: nameof(spacing), message: "Sampling spacing must be strictly positive.");
        }
        return new RegionSamples3D(max: max, maxRank: maxRank, min: min, seed: seed, spacing: spacing);
    }

    /// <summary>The 2D points of one region, generated tile by tile as they are enumerated
    /// (<see cref="Region2D"/>).</summary>
    public struct RegionSamples2D {
        private readonly Int128 m_tileSpan;
        private readonly long m_minX;
        private readonly long m_minZ;
        private readonly long m_maxX;
        private readonly long m_maxZ;
        private readonly long m_txMin;
        private readonly long m_txMax;
        private readonly long m_tzMax;
        private readonly FixedQ4816 m_rankCeiling;
        private readonly uint m_seed;
        private long m_tx;
        private long m_tz;
        private Int128 m_originX;
        private Int128 m_originZ;
        private TilePoint2D[]? m_tile;
        private int m_index;
        private bool m_done;

        internal RegionSamples2D(FixedQ4816 minX, FixedQ4816 minZ, FixedQ4816 maxX, FixedQ4816 maxZ, FixedQ4816 spacing, uint seed, FixedQ4816 maxRank) {
            m_tileSpan = (((Int128)spacing.Value) * MacroScale2D);
            (m_minX, m_minZ, m_maxX, m_maxZ, m_seed) = (minX.Value, minZ.Value, maxX.Value, maxZ.Value, seed);
            m_rankCeiling = ((maxRank > FixedQ4816.One) ? FixedQ4816.One : maxRank);
            m_done = ((maxX <= minX) || (maxZ <= minZ) || (maxRank <= FixedQ4816.Zero));
            if (m_done) { return; }
            m_txMin = FloorDiv(numerator: minX.Value, denominator: m_tileSpan);
            m_txMax = FloorDiv(numerator: (((Int128)maxX.Value) - 1), denominator: m_tileSpan);
            m_tzMax = FloorDiv(numerator: (((Int128)maxZ.Value) - 1), denominator: m_tileSpan);
            m_tx = m_txMin;
            m_tz = FloorDiv(numerator: minZ.Value, denominator: m_tileSpan);
        }

        /// <summary>Gets the point the enumeration stands on.</summary>
        public ProgressiveBlueNoiseSample2D Current { readonly get; private set; }

        /// <summary>Returns this enumeration, so a region is read with <see langword="foreach"/>.</summary>
        /// <returns>The enumeration.</returns>
        public readonly RegionSamples2D GetEnumerator() => this;
        /// <summary>Advances to the next point in the region.</summary>
        /// <returns><see langword="true"/> when <see cref="Current"/> holds a point; <see langword="false"/> past the last.</returns>
        public bool MoveNext() {
            while (!m_done) {
                if (m_tile is { } tile) {
                    while (m_index < tile.Length) {
                        var pt = tile[m_index++];

                        // A tile's points are sorted by rank, so the first at or above the ceiling ends the tile.
                        if (pt.Rank >= m_rankCeiling) { break; }

                        var xRaw = (m_originX + ((pt.X * m_tileSpan) >> 16));
                        var zRaw = (m_originZ + ((pt.Z * m_tileSpan) >> 16));

                        if ((xRaw < m_minX) || (xRaw >= m_maxX) || (zRaw < m_minZ) || (zRaw >= m_maxZ)) { continue; }
                        Current = new ProgressiveBlueNoiseSample2D(
                            X: FixedQ4816.FromRawBits(value: ((long)xRaw)),
                            Z: FixedQ4816.FromRawBits(value: ((long)zRaw)),
                            Rank: pt.Rank,
                            CanonicalId: HashCanonical2D(seed: m_seed, tx: m_tx, tz: m_tz, pointIndex: pt.SourceIndex),
                            Hash: Pcg3dLatticeNoise.Hash01(
                                x: unchecked(((uint)m_tx) ^ m_seed),
                                y: unchecked(((uint)m_tz) ^ (m_seed * Pcg3dLatticeNoise.HashStreamA)),
                                z: unchecked(((uint)pt.SourceIndex) ^ (m_seed * Pcg3dLatticeNoise.HashStreamB))
                            )
                        );
                        return true;
                    }
                    m_tile = null;
                    if (m_tx < m_txMax) {
                        m_tx++;
                    } else if (m_tz < m_tzMax) {
                        (m_tx, m_tz) = (m_txMin, (m_tz + 1L));
                    } else {
                        m_done = true;
                        break;
                    }
                }
                // Shared seam coordinates for every boundary: (tx, tz) vertical seam at x=tx and horizontal at z=tz.
                var west = EdgeColor2D(a: m_tx, b: m_tz, seed: m_seed, stream: EdgeVerticalStream);
                var east = EdgeColor2D(a: (m_tx + 1L), b: m_tz, seed: m_seed, stream: EdgeVerticalStream);
                var south = EdgeColor2D(a: m_tx, b: m_tz, seed: m_seed, stream: EdgeHorizontalStream);
                var north = EdgeColor2D(a: m_tx, b: (m_tz + 1L), seed: m_seed, stream: EdgeHorizontalStream);

                m_tile = Tiles2D[(north << 3) | (east << 2) | (south << 1) | west];
                m_originX = (((Int128)m_tx) * m_tileSpan);
                m_originZ = (((Int128)m_tz) * m_tileSpan);
                m_index = 0;
            }
            return false;
        }
    }
    /// <summary>The 3D points of one region, generated tile by tile as they are enumerated
    /// (<see cref="Region3D"/>).</summary>
    public struct RegionSamples3D {
        private readonly Int128 m_tileSpan;
        private readonly FixedVector3 m_min;
        private readonly FixedVector3 m_max;
        private readonly long m_txMin;
        private readonly long m_txMax;
        private readonly long m_tyMin;
        private readonly long m_tyMax;
        private readonly long m_tzMax;
        private readonly FixedQ4816 m_rankCeiling;
        private readonly uint m_seed;
        private long m_tx;
        private long m_ty;
        private long m_tz;
        private Int128 m_originX;
        private Int128 m_originY;
        private Int128 m_originZ;
        private TilePoint3D[]? m_tile;
        private int m_index;
        private bool m_done;

        internal RegionSamples3D(FixedVector3 min, FixedVector3 max, FixedQ4816 spacing, uint seed, FixedQ4816 maxRank) {
            m_tileSpan = (((Int128)spacing.Value) * MacroScale3D);
            (m_min, m_max, m_seed) = (min, max, seed);
            m_rankCeiling = ((maxRank > FixedQ4816.One) ? FixedQ4816.One : maxRank);
            m_done = ((max.X <= min.X) || (max.Y <= min.Y) || (max.Z <= min.Z) || (maxRank <= FixedQ4816.Zero));
            if (m_done) { return; }
            m_txMin = FloorDiv(numerator: min.X.Value, denominator: m_tileSpan);
            m_txMax = FloorDiv(numerator: (((Int128)max.X.Value) - 1), denominator: m_tileSpan);
            m_tyMin = FloorDiv(numerator: min.Y.Value, denominator: m_tileSpan);
            m_tyMax = FloorDiv(numerator: (((Int128)max.Y.Value) - 1), denominator: m_tileSpan);
            m_tzMax = FloorDiv(numerator: (((Int128)max.Z.Value) - 1), denominator: m_tileSpan);
            (m_tx, m_ty) = (m_txMin, m_tyMin);
            m_tz = FloorDiv(numerator: min.Z.Value, denominator: m_tileSpan);
        }

        /// <summary>Gets the point the enumeration stands on.</summary>
        public ProgressiveBlueNoiseSample3D Current { readonly get; private set; }

        /// <summary>Returns this enumeration, so a region is read with <see langword="foreach"/>.</summary>
        /// <returns>The enumeration.</returns>
        public readonly RegionSamples3D GetEnumerator() => this;
        /// <summary>Advances to the next point in the region.</summary>
        /// <returns><see langword="true"/> when <see cref="Current"/> holds a point; <see langword="false"/> past the last.</returns>
        public bool MoveNext() {
            while (!m_done) {
                if (m_tile is { } tile) {
                    while (m_index < tile.Length) {
                        var pt = tile[m_index++];

                        // A tile's points are sorted by rank, so the first at or above the ceiling ends the tile.
                        if (pt.Rank >= m_rankCeiling) { break; }

                        var xRaw = (m_originX + ((pt.X * m_tileSpan) >> 16));
                        var yRaw = (m_originY + ((pt.Y * m_tileSpan) >> 16));
                        var zRaw = (m_originZ + ((pt.Z * m_tileSpan) >> 16));

                        if ((xRaw < m_min.X.Value) || (xRaw >= m_max.X.Value) || (yRaw < m_min.Y.Value) || (yRaw >= m_max.Y.Value) ||
                            (zRaw < m_min.Z.Value) || (zRaw >= m_max.Z.Value)) {
                            continue;
                        }
                        Current = new ProgressiveBlueNoiseSample3D(
                            Position: new FixedVector3(
                                X: FixedQ4816.FromRawBits(value: ((long)xRaw)),
                                Y: FixedQ4816.FromRawBits(value: ((long)yRaw)),
                                Z: FixedQ4816.FromRawBits(value: ((long)zRaw))
                            ),
                            Rank: pt.Rank,
                            CanonicalId: HashCanonical3D(seed: m_seed, tx: m_tx, ty: m_ty, tz: m_tz, pointIndex: pt.SourceIndex),
                            Hash: Pcg3dLatticeNoise.Hash01(
                                x: unchecked(((uint)m_tx) ^ m_seed ^ (((uint)(m_tx >> 32)) * Pcg3dLatticeNoise.HashStreamB)),
                                y: unchecked(((uint)m_ty) ^ (m_seed * Pcg3dLatticeNoise.HashStreamA)),
                                z: unchecked(((uint)m_tz) ^ (((uint)pt.SourceIndex) * 0x9E3779B9U))
                            )
                        );
                        return true;
                    }
                    m_tile = null;
                    if (m_tx < m_txMax) {
                        m_tx++;
                    } else if (m_ty < m_tyMax) {
                        (m_tx, m_ty) = (m_txMin, (m_ty + 1L));
                    } else if (m_tz < m_tzMax) {
                        (m_tx, m_ty, m_tz) = (m_txMin, m_tyMin, (m_tz + 1L));
                    } else {
                        m_done = true;
                        break;
                    }
                }
                var xn = FaceColor3D(a: m_tx, b: m_ty, c: m_tz, seed: m_seed, stream: FaceXStream);
                var xp = FaceColor3D(a: (m_tx + 1L), b: m_ty, c: m_tz, seed: m_seed, stream: FaceXStream);
                var yn = FaceColor3D(a: m_tx, b: m_ty, c: m_tz, seed: m_seed, stream: FaceYStream);
                var yp = FaceColor3D(a: m_tx, b: (m_ty + 1L), c: m_tz, seed: m_seed, stream: FaceYStream);
                var zn = FaceColor3D(a: m_tx, b: m_ty, c: m_tz, seed: m_seed, stream: FaceZStream);
                var zp = FaceColor3D(a: m_tx, b: m_ty, c: (m_tz + 1L), seed: m_seed, stream: FaceZStream);

                m_tile = Tiles3D[(zp << 5) | (zn << 4) | (yp << 3) | (yn << 2) | (xp << 1) | xn];
                m_originX = (((Int128)m_tx) * m_tileSpan);
                m_originY = (((Int128)m_ty) * m_tileSpan);
                m_originZ = (((Int128)m_tz) * m_tileSpan);
                m_index = 0;
            }
            return false;
        }
    }

    private static long FloorDiv(Int128 numerator, Int128 denominator) => ((long)numerator.FloorDivide(divisor: denominator));
    private static int EdgeColor2D(long a, long b, uint seed, uint stream) {
        var h = Pcg3dLatticeNoise.Pcg3d(
            x: unchecked(((uint)a) ^ (((uint)(a >> 32)) * Pcg3dLatticeNoise.HashStreamA)),
            y: unchecked(((uint)b) ^ (((uint)(b >> 32)) * Pcg3dLatticeNoise.HashStreamB)),
            z: seed ^ stream
        );

        return ((int)(h.X & 1U));
    }
    private static int FaceColor3D(long a, long b, long c, uint seed, uint stream) {
        var h = Pcg3dLatticeNoise.Pcg3d(
            x: unchecked(((uint)a) ^ (seed * stream)),
            y: unchecked(((uint)b) ^ (((uint)(c >> 32)) * Pcg3dLatticeNoise.HashStreamA)),
            z: unchecked(((uint)c) ^ stream)
        );

        return ((int)(h.X & 1U));
    }
    private static ulong HashCanonical2D(uint seed, long tx, long tz, byte pointIndex) {
        var hash = ProbeHash.Create();

        hash.Add(value: seed);
        hash.Add(value: tx);
        hash.Add(value: tz);
        hash.Add(value: pointIndex);

        return hash.Value;
    }
    private static ulong HashCanonical3D(uint seed, long tx, long ty, long tz, byte pointIndex) {
        var hash = ProbeHash.Create();

        hash.Add(value: seed);
        hash.Add(value: tx);
        hash.Add(value: ty);
        hash.Add(value: tz);
        hash.Add(value: pointIndex);

        return hash.Value;
    }
    private static int RandRange(ref uint seq, uint salt, int minInclusive, int maxExclusive) {
        var h = Pcg3dLatticeNoise.Pcg3d(x: seq++, y: salt, z: 0x6C8E9CF5U);
        var span = ((uint)(maxExclusive - minInclusive));

        return (minInclusive + ((int)(h.X % span)));
    }
    private static long ToroidalDistSq2D(int x0, int z0, int x1, int z1) {
        long dx = Math.Abs(value: (x0 - x1));
        long dz = Math.Abs(value: (z0 - z1));

        if (dx > (TileSpanQ16 / 2)) {
            dx = (TileSpanQ16 - dx);
        }

        if (dz > (TileSpanQ16 / 2)) {
            dz = (TileSpanQ16 - dz);
        }

        return ((dx * dx) + (dz * dz));
    }
    private static long ToroidalDistSq3D(int x0, int y0, int z0, int x1, int y1, int z1) {
        long dx = Math.Abs(value: (x0 - x1));
        long dy = Math.Abs(value: (y0 - y1));
        long dz = Math.Abs(value: (z0 - z1));

        if (dx > (TileSpanQ16 / 2)) {
            dx = (TileSpanQ16 - dx);
        }

        if (dy > (TileSpanQ16 / 2)) {
            dy = (TileSpanQ16 - dy);
        }

        if (dz > (TileSpanQ16 / 2)) {
            dz = (TileSpanQ16 - dz);
        }

        return (((dx * dx) + (dy * dy)) + (dz * dz));
    }
    private static TilePoint2D[][] BuildTiles2D() {
        // Vertical pairs v in {0, 1}: 6 West strip points [0, StripWidth2D) x [StripWidth2D, StripUpper2D)
        // and 6 East strip points [StripUpper2D, 65536) x [StripWidth2D, StripUpper2D), spaced across x=0==65536 seam.
        var westStrips = new (int X, int Z)[2][];
        var eastStrips = new (int X, int Z)[2][];
        var allEdgePts = new List<(int X, int Z)>();
        var rng = 1U;

        for (var c = 0; (c < 2); c++) {
            var west = new (int X, int Z)[StripCount2D];
            var east = new (int X, int Z)[StripCount2D];
            var pairList = new List<(int X, int Z)>();

            for (var k = 0; (k < (StripCount2D * 2)); k++) {
                var isWest = ((k & 1) == 0);
                var bestX = 0;
                var bestZ = 0;
                var bestDistSq = -1L;

                for (var cand = 0; (cand < 48); cand++) {
                    var cx = (isWest
                        ? RandRange(maxExclusive: StripWidth2D, minInclusive: 0, salt: 0x11U, seq: ref rng)
                        : RandRange(maxExclusive: TileSpanQ16, minInclusive: StripUpper2D, salt: 0x12U, seq: ref rng));
                    var cz = RandRange(maxExclusive: (StripUpper2D - 1024), minInclusive: (StripWidth2D + 1024), salt: 0x13U, seq: ref rng);
                    var minDistSq = long.MaxValue;

                    for (var j = 0; (j < pairList.Count); j++) {
                        var dSq = ToroidalDistSq2D(x0: cx, z0: cz, x1: pairList[j].X, z1: pairList[j].Z);

                        if (dSq < minDistSq) {
                            minDistSq = dSq;
                        }
                    }

                    if (minDistSq > bestDistSq) {
                        bestDistSq = minDistSq;
                        bestX = cx;
                        bestZ = cz;
                    }
                }

                pairList.Add(item: (bestX, bestZ));
                allEdgePts.Add(item: (bestX, bestZ));
                if (isWest) {
                    west[(k / 2)] = (bestX, bestZ);
                } else {
                    east[(k / 2)] = (bestX, bestZ);
                }
            }

            westStrips[c] = west;
            eastStrips[c] = east;
        }

        // Horizontal pairs h in {0, 1}: 6 South + 6 North points avoiding both vertical pairs around seams/corners.
        var southStrips = new (int X, int Z)[2][];
        var northStrips = new (int X, int Z)[2][];

        for (var c = 0; (c < 2); c++) {
            var south = new (int X, int Z)[StripCount2D];
            var north = new (int X, int Z)[StripCount2D];
            var pairList = new List<(int X, int Z)>();

            for (var k = 0; (k < (StripCount2D * 2)); k++) {
                var isSouth = ((k & 1) == 0);
                var bestX = 0;
                var bestZ = 0;
                var bestDistSq = -1L;

                for (var cand = 0; (cand < 48); cand++) {
                    var cx = RandRange(maxExclusive: (StripUpper2D - 1024), minInclusive: (StripWidth2D + 1024), salt: 0x21U, seq: ref rng);
                    var cz = (isSouth
                        ? RandRange(maxExclusive: StripWidth2D, minInclusive: 0, salt: 0x22U, seq: ref rng)
                        : RandRange(maxExclusive: TileSpanQ16, minInclusive: StripUpper2D, salt: 0x23U, seq: ref rng));
                    var minDistSq = long.MaxValue;

                    for (var j = 0; (j < pairList.Count); j++) {
                        var dSq = ToroidalDistSq2D(x0: cx, z0: cz, x1: pairList[j].X, z1: pairList[j].Z);

                        if (dSq < minDistSq) {
                            minDistSq = dSq;
                        }
                    }

                    // Penalize proximity to vertical edge strip points so any (W/E, S/N) corner combo stays spaced.
                    for (var j = 0; (j < allEdgePts.Count); j++) {
                        var dSq = ToroidalDistSq2D(x0: cx, z0: cz, x1: allEdgePts[j].X, z1: allEdgePts[j].Z);

                        if (dSq < minDistSq) {
                            minDistSq = dSq;
                        }
                    }

                    if (minDistSq > bestDistSq) {
                        bestDistSq = minDistSq;
                        bestX = cx;
                        bestZ = cz;
                    }
                }

                pairList.Add(item: (bestX, bestZ));
                if (isSouth) {
                    south[(k / 2)] = (bestX, bestZ);
                } else {
                    north[(k / 2)] = (bestX, bestZ);
                }
            }

            southStrips[c] = south;
            northStrips[c] = north;
        }

        // Build all 16 Edge-Wang tiles (north << 3 | east << 2 | south << 1 | west).
        var tiles = new TilePoint2D[16][];
        var rawPoints = new (int X, int Z)[PointsPerTile2D];
        var ranked = new TilePoint2D[PointsPerTile2D];
        var used = new bool[PointsPerTile2D];

        for (var tileIdx = 0; (tileIdx < 16); tileIdx++) {
            var westColor = tileIdx & 1;
            var southColor = (tileIdx >> 1) & 1;
            var eastColor = (tileIdx >> 2) & 1;
            var northColor = (tileIdx >> 3) & 1;

            var count = 0;

            for (var i = 0; (i < StripCount2D); i++) { rawPoints[count++] = westStrips[westColor][i]; }
            for (var i = 0; (i < StripCount2D); i++) { rawPoints[count++] = eastStrips[eastColor][i]; }
            for (var i = 0; (i < StripCount2D); i++) { rawPoints[count++] = southStrips[southColor][i]; }
            for (var i = 0; (i < StripCount2D); i++) { rawPoints[count++] = northStrips[northColor][i]; }

            while (count < PointsPerTile2D) {
                var bestX = 0;
                var bestZ = 0;
                var bestDistSq = -1L;

                for (var cand = 0; (cand < 40); cand++) {
                    // Reject points falling into any of the 4 edge strips so edge density invariants stay exact.
                    var cx = RandRange(maxExclusive: TileSpanQ16, minInclusive: 0, salt: 0x31U, seq: ref rng);
                    var cz = RandRange(maxExclusive: TileSpanQ16, minInclusive: 0, salt: 0x32U, seq: ref rng);

                    if (In2DStrip(x: cx, z: cz)) {
                        cx = RandRange(maxExclusive: StripUpper2D, minInclusive: StripWidth2D, salt: 0x33U, seq: ref rng);
                        cz = RandRange(maxExclusive: StripUpper2D, minInclusive: StripWidth2D, salt: 0x34U, seq: ref rng);
                    }

                    var minDistSq = long.MaxValue;

                    for (var j = 0; (j < count); j++) {
                        var dSq = ToroidalDistSq2D(x0: cx, z0: cz, x1: rawPoints[j].X, z1: rawPoints[j].Z);

                        if (dSq < minDistSq) {
                            minDistSq = dSq;
                        }
                    }

                    // Keep interior corner candidates clear of opposite strips across neighboring corner boundaries too.
                    for (var c = 0; (c < StripCount2D); c++) {
                        minDistSq = Math.Min(val1: minDistSq, val2: ToroidalDistSq2D(cx, cz, westStrips[westColor ^ 1][c].X, westStrips[westColor ^ 1][c].Z));
                        minDistSq = Math.Min(val1: minDistSq, val2: ToroidalDistSq2D(cx, cz, eastStrips[eastColor ^ 1][c].X, eastStrips[eastColor ^ 1][c].Z));
                        minDistSq = Math.Min(val1: minDistSq, val2: ToroidalDistSq2D(cx, cz, southStrips[southColor ^ 1][c].X, southStrips[southColor ^ 1][c].Z));
                        minDistSq = Math.Min(val1: minDistSq, val2: ToroidalDistSq2D(cx, cz, northStrips[northColor ^ 1][c].X, northStrips[northColor ^ 1][c].Z));
                    }

                    if (minDistSq > bestDistSq) {
                        bestDistSq = minDistSq;
                        bestX = cx;
                        bestZ = cz;
                    }
                }

                rawPoints[count++] = (bestX, bestZ);
            }

            // Progressive farthest-point ranking preserving cross-tile spacing (toroidal metric).
            Array.Clear(array: used);

            var picked = new int[PointsPerTile2D];
            // Seed with the first seam point matching tile parity so low-rank subsets don't correlate on identical indices.
            var first = ((((westColor + (eastColor * 2)) + (southColor * 4)) + (northColor * 8)) % PointsPerTile2D);

            picked[0] = first;
            used[first] = true;
            ranked[0] = new TilePoint2D(
                X: rawPoints[first].X,
                Z: rawPoints[first].Z,
                Rank: FixedQ4816.FromRawBits(value: (32768L / PointsPerTile2D)),
                SourceIndex: ((byte)first)
            );

            for (var rankIdx = 1; (rankIdx < PointsPerTile2D); rankIdx++) {
                var bestIdx = -1;
                var bestMinSq = -1L;

                for (var idx = 0; (idx < PointsPerTile2D); idx++) {
                    if (used[idx]) {
                        continue;
                    }

                    var minSq = long.MaxValue;
                    var p = rawPoints[idx];

                    for (var k = 0; (k < rankIdx); k++) {
                        var q = rawPoints[picked[k]];
                        var dSq = ToroidalDistSq2D(x0: p.X, x1: q.X, z0: p.Z, z1: q.Z);

                        if (dSq < minSq) {
                            minSq = dSq;
                        }
                    }

                    if (minSq > bestMinSq) {
                        bestMinSq = minSq;
                        bestIdx = idx;
                    }
                }

                picked[rankIdx] = bestIdx;
                used[bestIdx] = true;
                ranked[rankIdx] = new TilePoint2D(
                    X: rawPoints[bestIdx].X,
                    Z: rawPoints[bestIdx].Z,
                    Rank: FixedQ4816.FromRawBits(value: (((rankIdx * 65536L) + 32768L) / PointsPerTile2D)),
                    SourceIndex: ((byte)bestIdx)
                );
            }

            tiles[tileIdx] = ranked.ToArray();
        }

        return tiles;

        static bool In2DStrip(int x, int z) {
            var inX = ((x >= StripWidth2D) && (x < StripUpper2D));
            var inZ = ((z >= StripWidth2D) && (z < StripUpper2D));

            return (
                (inZ && ((x < StripWidth2D) || (x >= StripUpper2D))) ||
                (inX && ((z < StripWidth2D) || (z >= StripUpper2D)))
            );
        }
    }
    private static TilePoint3D[][] BuildTiles3D() {
        var xnFaces = new (int X, int Y, int Z)[2][];
        var xpFaces = new (int X, int Y, int Z)[2][];
        var ynFaces = new (int X, int Y, int Z)[2][];
        var ypFaces = new (int X, int Y, int Z)[2][];
        var znFaces = new (int X, int Y, int Z)[2][];
        var zpFaces = new (int X, int Y, int Z)[2][];
        var allFaces = new List<(int X, int Y, int Z)>();
        var rng = 0x5EED3D01U;

        GenerateFacePair(axis: 0, negFaces: xnFaces, posFaces: xpFaces);
        GenerateFacePair(axis: 1, negFaces: ynFaces, posFaces: ypFaces);
        GenerateFacePair(axis: 2, negFaces: znFaces, posFaces: zpFaces);

        var tiles = new TilePoint3D[64][];
        var rawPoints = new (int X, int Y, int Z)[PointsPerTile3D];
        var ranked = new TilePoint3D[PointsPerTile3D];
        var used = new bool[PointsPerTile3D];
        var picked = new int[PointsPerTile3D];

        for (var tileIdx = 0; (tileIdx < 64); tileIdx++) {
            var xnC = tileIdx & 1;
            var xpC = (tileIdx >> 1) & 1;
            var ynC = (tileIdx >> 2) & 1;
            var ypC = (tileIdx >> 3) & 1;
            var znC = (tileIdx >> 4) & 1;
            var zpC = (tileIdx >> 5) & 1;
            var count = 0;

            for (var i = 0; (i < FaceCount3D); i++) { rawPoints[count++] = xnFaces[xnC][i]; }
            for (var i = 0; (i < FaceCount3D); i++) { rawPoints[count++] = xpFaces[xpC][i]; }
            for (var i = 0; (i < FaceCount3D); i++) { rawPoints[count++] = ynFaces[ynC][i]; }
            for (var i = 0; (i < FaceCount3D); i++) { rawPoints[count++] = ypFaces[ypC][i]; }
            for (var i = 0; (i < FaceCount3D); i++) { rawPoints[count++] = znFaces[znC][i]; }
            for (var i = 0; (i < FaceCount3D); i++) { rawPoints[count++] = zpFaces[zpC][i]; }

            while (count < PointsPerTile3D) {
                var bestX = 0;
                var bestY = 0;
                var bestZ = 0;
                var bestDistSq = -1L;

                for (var cand = 0; (cand < 24); cand++) {
                    var cx = RandRange(maxExclusive: StripUpper3D, minInclusive: StripWidth3D, salt: 0x41U, seq: ref rng);
                    var cy = RandRange(maxExclusive: StripUpper3D, minInclusive: StripWidth3D, salt: 0x42U, seq: ref rng);
                    var cz = RandRange(maxExclusive: StripUpper3D, minInclusive: StripWidth3D, salt: 0x43U, seq: ref rng);
                    var minDistSq = long.MaxValue;

                    for (var j = 0; (j < count); j++) {
                        var dSq = ToroidalDistSq3D(x0: cx, y0: cy, z0: cz, x1: rawPoints[j].X, y1: rawPoints[j].Y, z1: rawPoints[j].Z);

                        if (dSq < minDistSq) {
                            minDistSq = dSq;
                        }
                    }

                    if (minDistSq > bestDistSq) {
                        bestDistSq = minDistSq;
                        bestX = cx;
                        bestY = cy;
                        bestZ = cz;
                    }
                }

                rawPoints[count++] = (bestX, bestY, bestZ);
            }

            Array.Clear(array: used);

            var first = (tileIdx % PointsPerTile3D);

            picked[0] = first;
            used[first] = true;
            ranked[0] = new TilePoint3D(
                X: rawPoints[first].X,
                Y: rawPoints[first].Y,
                Z: rawPoints[first].Z,
                Rank: FixedQ4816.FromRawBits(value: (32768L / PointsPerTile3D)),
                SourceIndex: ((byte)first)
            );

            for (var rankIdx = 1; (rankIdx < PointsPerTile3D); rankIdx++) {
                var bestIdx = -1;
                var bestMinSq = -1L;

                for (var idx = 0; (idx < PointsPerTile3D); idx++) {
                    if (used[idx]) {
                        continue;
                    }

                    var minSq = long.MaxValue;
                    var p = rawPoints[idx];

                    for (var k = 0; (k < rankIdx); k++) {
                        var q = rawPoints[picked[k]];
                        var dSq = ToroidalDistSq3D(x0: p.X, x1: q.X, y0: p.Y, y1: q.Y, z0: p.Z, z1: q.Z);

                        if (dSq < minSq) {
                            minSq = dSq;
                        }
                    }

                    if (minSq > bestMinSq) {
                        bestMinSq = minSq;
                        bestIdx = idx;
                    }
                }

                picked[rankIdx] = bestIdx;
                used[bestIdx] = true;
                ranked[rankIdx] = new TilePoint3D(
                    X: rawPoints[bestIdx].X,
                    Y: rawPoints[bestIdx].Y,
                    Z: rawPoints[bestIdx].Z,
                    Rank: FixedQ4816.FromRawBits(value: (((rankIdx * 65536L) + 32768L) / PointsPerTile3D)),
                    SourceIndex: ((byte)bestIdx)
                );
            }

            tiles[tileIdx] = ranked.ToArray();
        }

        return tiles;

        void GenerateFacePair(int axis, (int X, int Y, int Z)[][] negFaces, (int X, int Y, int Z)[][] posFaces) {
            for (var c = 0; (c < 2); c++) {
                var neg = new (int X, int Y, int Z)[FaceCount3D];
                var pos = new (int X, int Y, int Z)[FaceCount3D];
                var pairList = new List<(int X, int Y, int Z)>();

                for (var k = 0; (k < (FaceCount3D * 2)); k++) {
                    var isNeg = ((k & 1) == 0);
                    var bestX = 0;
                    var bestY = 0;
                    var bestZ = 0;
                    var bestDistSq = -1L;

                    for (var cand = 0; (cand < 32); cand++) {
                        var mainCoord = (isNeg
                            ? RandRange(maxExclusive: StripWidth3D, minInclusive: 0, salt: 0x51U, seq: ref rng)
                            : RandRange(maxExclusive: TileSpanQ16, minInclusive: StripUpper3D, salt: 0x52U, seq: ref rng));
                        var u = RandRange(maxExclusive: (StripUpper3D - 1024), minInclusive: (StripWidth3D + 1024), salt: 0x53U, seq: ref rng);
                        var v = RandRange(maxExclusive: (StripUpper3D - 1024), minInclusive: (StripWidth3D + 1024), salt: 0x54U, seq: ref rng);

                        var (cx, cy, cz) = axis switch {
                            0 => (mainCoord, u, v),
                            1 => (u, mainCoord, v),
                            _ => (u, v, mainCoord),
                        };
                        var minDistSq = long.MaxValue;

                        for (var j = 0; (j < pairList.Count); j++) {
                            minDistSq = Math.Min(val1: minDistSq, val2: ToroidalDistSq3D(cx, cy, cz, pairList[j].X, pairList[j].Y, pairList[j].Z));
                        }

                        for (var j = 0; (j < allFaces.Count); j++) {
                            minDistSq = Math.Min(val1: minDistSq, val2: ToroidalDistSq3D(cx, cy, cz, allFaces[j].X, allFaces[j].Y, allFaces[j].Z));
                        }

                        if (minDistSq > bestDistSq) {
                            bestDistSq = minDistSq;
                            bestX = cx;
                            bestY = cy;
                            bestZ = cz;
                        }
                    }

                    pairList.Add(item: (bestX, bestY, bestZ));
                    allFaces.Add(item: (bestX, bestY, bestZ));
                    if (isNeg) {
                        neg[(k / 2)] = (bestX, bestY, bestZ);
                    } else {
                        pos[(k / 2)] = (bestX, bestY, bestZ);
                    }
                }

                negFaces[c] = neg;
                posFaces[c] = pos;
            }
        }
    }
}
