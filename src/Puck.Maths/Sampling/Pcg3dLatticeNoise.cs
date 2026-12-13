using System.Numerics;
using System.Runtime.CompilerServices;

namespace Puck.Maths;

/// <summary>
/// Deterministic PCG3D hash-lattice value noise and scatter, Q48.16 throughout — the shared home behind a world
/// field-lattice fill and a placement-distribution region: a world's live <c>fields</c> section (its Noise/Scatter cell
/// fills) and a static placement's own Noise distribution region both route their corner hash and quintic-smoothed
/// value noise through this type (the field's Scatter fill also takes its jittered block points), so a patchy field
/// and a patchy stand of trees agree bit for bit on what a seed means. Every decision is integer/fixed-point; no float ever enters the admission or
/// position math (both feed colliders, which are simulation state).
/// </summary>
/// <remarks>
/// <see cref="Pcg3d"/> is the integer mix the renderer's <c>sdfPcg3d</c> uses (Jarzynski &amp; Olano). The generated
/// <c>sdf-hash.hlsli</c> and <c>sdf-noise.hlsli</c> read their constants from the public fields here, so the C# and
/// HLSL mixes share one source.
/// </remarks>
public static class Pcg3dLatticeNoise {
    // Each axis contributes at most (15/8) × 2, from the quintic fade and the span of the signed corners.
    // Their Euclidean norm is (15/4) × √3. This float rounds above the exact value.
    /// <summary>Gets an upper bound on the Euclidean gradient of one octave of signed value noise.</summary>
    public const float ValueNoise3GradientBound = 6.49519053f;

    /// <summary>Encloses an upper bound on the gradient magnitude of the unnormalized fBm sum.</summary>
    /// <param name="octaves">The number of octaves.</param>
    /// <param name="gain">The per-octave amplitude factor.</param>
    /// <param name="lacunarity">The per-octave frequency factor.</param>
    /// <returns>The enclosure of the sum of the octave gradient bounds.</returns>
    public static FixedInterval Fbm3GradientBound(int octaves, FixedInterval gain, FixedInterval lacunarity) =>
        OctaveWeightSum(octaves, FixedInterval.Abs(gain * lacunarity)) * FixedInterval.Enclosing(ValueNoise3GradientBound);

    /// <summary>Sums the weights of an octave series whose first term is one.</summary>
    /// <typeparam name="T">The arithmetic carrier of the weights.</typeparam>
    /// <param name="octaves">The number of terms.</param>
    /// <param name="gain">The ratio from one term to the next.</param>
    /// <returns>The sum of the octave weights.</returns>
    public static T OctaveWeightSum<T>(int octaves, T gain)
        where T : IAdditionOperators<T, T, T>, IMultiplyOperators<T, T, T>, IAdditiveIdentity<T, T>, IMultiplicativeIdentity<T, T> {
        var octaveWeight = T.MultiplicativeIdentity;
        var sum = T.AdditiveIdentity;
        for (var octave = 0; octave < octaves; octave++) {
            sum += octaveWeight;
            octaveWeight *= gain;
        }
        return sum;
    }

    /// <summary>Knuth's LCG multiplier, the mixing core of PCG3D (<c>SDF_PCG_MULTIPLIER</c>).</summary>
    public const uint PcgMultiplier = 1664525U;
    /// <summary>Knuth's LCG increment (<c>SDF_PCG_INCREMENT</c>).</summary>
    public const uint PcgIncrement = 1013904223U;
    /// <summary>The golden-ratio decorrelation multiplier the GPU derives a second hash stream from one seed with
    /// (<c>SDF_HASH_STREAM_A</c>).</summary>
    public const uint HashStreamA = 0x9E3779B9U;
    /// <summary>The Murmur3 finalizer constant the GPU derives a third hash stream with (<c>SDF_HASH_STREAM_B</c>).</summary>
    public const uint HashStreamB = 0x85EBCA6BU;
    /// <summary>The constant keying the GPU's cell-jitter tumble stream apart from its position and material streams
    /// (<c>SDF_HASH_TUMBLE</c>).</summary>
    public const uint HashTumble = 0x27D4EB2FU;
    /// <summary>The exclusive-or the GPU's 3D value noise applies to its seed for the Y lane; equal to
    /// <see cref="HashStreamA"/>.</summary>
    public const uint NoiseSeedStreamY = 0x9E3779B9U;
    /// <summary>The exclusive-or the GPU's 3D value noise applies to its seed for the Z lane. It is not
    /// <see cref="HashStreamB"/>: the two differ in their low byte, and the noise lattice every baked field was
    /// hashed under keeps this value.</summary>
    public const uint NoiseSeedStreamZ = 0x85EBCA77U;

    /// <summary>Deterministic Q48.16 3D lattice value noise in <c>[-1, 1]</c> matching GPU <c>sdfLatticeNoise3</c>.</summary>
    public static FixedQ4816 LatticeNoise3(FixedVector3 point, uint seed) => ValueNoise3(
        q: point,
        seedX: seed,
        seedY: seed ^ NoiseSeedStreamY,
        seedZ: seed ^ NoiseSeedStreamZ
    );
    /// <summary>Deterministic hash in <c>[0, 1)</c> from three unsigned cell/salt keys.</summary>
    public static FixedQ4816 Hash01(uint x, uint y, uint z) => FixedQ4816.FromRawBits(value: ((long)(Pcg3d(
        x: x,
        y: y,
        z: z
    ).X >> 16)));

    // A corner's [0, 1) value in Q48.16: the hash's top 16 bits ARE the fractional ticks — integer in, integer out.
    private static FixedQ4816 Corner01(uint cellX, uint cellZ, uint seed) => FixedQ4816.FromRawBits(value: ((long)(Pcg3d(
        x: cellX,
        y: cellZ,
        z: seed
    ).X >> 16)));

    // A fade's raw scale, one in raws: a lattice fraction t is a raw in [0, FadeOne).
    private const long FadeOne = (1L << FixedQ4816.FractionBitCount);
    // The most lattice cells along one axis, and in all, whose fades ValueNoise3Bounds blends one by one; past them it
    // takes the hull of every corner the box touches, and past HullCorners corners the whole band.
    private const long BlendedCells = 8L;
    private const long HullCorners = 64L;

    // Every ValueNoise3 answer: twice a blend of corners in [0, 1), less one.
    private static readonly FixedInterval NoiseBand = new(lower: -FixedQ4816.One, upper: FixedQ4816.One);

    /// <summary>Returns the quintic fade <c>6t⁵ − 15t⁴ + 10t³</c> at a lattice fraction, rounded once: the CPU twin of
    /// the renderer's blend, which <see cref="ValueNoise01"/> and <see cref="ValueNoise3(FixedVector3, uint, uint, uint)"/> weigh their corners by.</summary>
    /// <param name="t">The fraction, in <c>[0, 1]</c>.</param>
    /// <returns>The exact polynomial at <paramref name="t"/> rounded to nearest, ties to even: within half a raw of it,
    /// in <c>[0, 1]</c>, and non-decreasing in <paramref name="t"/>, since the exact fade rises over <c>[0, 1]</c> and
    /// rounding keeps order.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="t"/> lies outside <c>[0, 1]</c>.</exception>
    public static FixedQ4816 QuinticFade(FixedQ4816 t) {
        var r = t.Value;

        if (((ulong)r) > ((ulong)FadeOne)) {
            ThrowFadeOutOfRange(t: t);
        }

        // r³·(6r² − 15·2¹⁶·r + 10·2³²) at scale 2⁸⁰, exact: under 2⁴⁸ times under 11·2³².
        Int128 wide = r;
        var inner = ((((6L * r) - (15L * FadeOne)) * r) + ((10L * FadeOne) * FadeOne));

        return FixedQ4816.FromRawBits(value: FixedQ4816.RoundProduct(fractionBitCount: 64, product: (((wide * r) * r) * inner)));
    }

    private static void ThrowFadeOutOfRange(FixedQ4816 t) =>
        throw new ArgumentOutOfRangeException(paramName: nameof(t), message: $"A fade's fraction must lie in [0, 1]; got {t}.");

    /// <summary>Mixes a 3D integer coordinate into three well-avalanched 32-bit lanes.</summary>
    /// <param name="x">The X lane input.</param>
    /// <param name="y">The Y lane input.</param>
    /// <param name="z">The Z lane input.</param>
    /// <returns>The three mixed lanes.</returns>
    public static (uint X, uint Y, uint Z) Pcg3d(uint x, uint y, uint z) {
        unchecked {
            x = ((x * PcgMultiplier) + PcgIncrement);
            y = ((y * PcgMultiplier) + PcgIncrement);
            z = ((z * PcgMultiplier) + PcgIncrement);
            x += (y * z); y += (z * x); z += (x * y);
            x ^= (x >> 16); y ^= (y >> 16); z ^= (z >> 16);
            x += (y * z); y += (z * x); z += (x * y);

            return (x, y, z);
        }
    }
    /// <summary>Returns the one jittered point a scatter block holds: its origin plus the radius inset, plus a hash
    /// offset inside the inset band, so the point's disc never leaves the block.</summary>
    /// <param name="blockX">The block index along X.</param>
    /// <param name="blockZ">The block index along Z.</param>
    /// <param name="seed">The hash seed.</param>
    /// <param name="spacing">The block edge in cells.</param>
    /// <param name="radius">The radius inset from the block's edge, in cells.</param>
    /// <returns>The point's cell coordinates: <c>block·spacing + radius</c> on each axis, plus an offset in
    /// <c>[0, inset)</c>, where the inset is <c>max(0, spacing − 2·radius)</c> (no offset when it is zero), drawn
    /// exactly uniformly: the matching <see cref="Pcg3d"/> lane (X for X, Y for Z) goes through
    /// <see cref="BoundedRandomSampling.TryMap"/>, and an axis whose word falls in the rejected window draws again from
    /// the same lane of <c>Pcg3d(blockX, blockZ, seed + attempt·</c><see cref="HashStreamA"/><c>)</c>. Every attempt
    /// rejects with probability below one half, and the sequence is a pure function of the arguments.</returns>
    public static (int X, int Z) ScatterPoint(int blockX, int blockZ, uint seed, int spacing, int radius) {
        var inset = Math.Max(
            val1: 0,
            val2: (spacing - (2 * radius))
        );
        var x = unchecked(((blockX * spacing) + radius));
        var z = unchecked(((blockZ * spacing) + radius));

        if (inset > 0) {
            var hash = Pcg3d(
                x: unchecked((uint)blockX),
                y: unchecked((uint)blockZ),
                z: seed
            );

            x = unchecked((x + ((int)ScatterOffset(blockX: blockX, blockZ: blockZ, bound: ((uint)inset), laneZ: false, seed: seed, word: hash.X))));
            z = unchecked((z + ((int)ScatterOffset(blockX: blockX, blockZ: blockZ, bound: ((uint)inset), laneZ: true, seed: seed, word: hash.Y))));
        }

        return (x, z);
    }

    // An exactly uniform offset in [0, bound) from one lane of a stateless hash: the first attempt's word, then fresh
    // hashes of the same block under a decorrelated seed for as long as the word lands in the rejected window.
    private static uint ScatterOffset(int blockX, int blockZ, uint seed, uint bound, bool laneZ, uint word) {
        for (var attempt = 1U; ; ++attempt) {
            if (BoundedRandomSampling.TryMap(exclusiveHigh: bound, value: out var offset, word: word)) {
                return offset;
            }

            var next = Pcg3d(
                x: unchecked((uint)blockX),
                y: unchecked((uint)blockZ),
                z: unchecked((seed + (attempt * HashStreamA)))
            );

            word = (laneZ ? next.Y : next.X);
        }
    }

    /// <summary>Samples one octave of 3D value noise at a lattice point, Q48.16 throughout: the CPU twin of the
    /// renderer's <c>sdfValueNoise3</c>, which a relieved creation's bake and its contact both read.</summary>
    /// <param name="q">The point in lattice cells; the cell is its floor on each axis.</param>
    /// <param name="seedX">The seed each corner's X lane is keyed with.</param>
    /// <param name="seedY">The seed each corner's Y lane is keyed with.</param>
    /// <param name="seedZ">The seed each corner's Z lane is keyed with.</param>
    /// <returns>The quintic-smoothed trilinear blend of the eight corners' <see cref="Pcg3d"/> X lanes (each the top 16
    /// bits as a fraction in <c>[0, 1)</c>), remapped to <c>[-1, 1)</c>.</returns>
    public static FixedQ4816 ValueNoise3(FixedVector3 q, uint seedX, uint seedY, uint seedZ) {
        var cx = (q.X.Value >> FixedQ4816.FractionBitCount);
        var cy = (q.Y.Value >> FixedQ4816.FractionBitCount);
        var cz = (q.Z.Value >> FixedQ4816.FractionBitCount);
        var ux = QuinticFade(t: (q.X - FixedQ4816.FromInteger(value: cx)));
        var uy = QuinticFade(t: (q.Y - FixedQ4816.FromInteger(value: cy)));
        var uz = QuinticFade(t: (q.Z - FixedQ4816.FromInteger(value: cz)));
        ref readonly var cell = ref CellCorners(seedX: seedX, seedY: seedY, seedZ: seedZ, x: cx, y: cy, z: cz);
        var x00 = FixedQ4816.Lerp(amount: ux, from: cell.C000, to: cell.C100);
        var x10 = FixedQ4816.Lerp(amount: ux, from: cell.C010, to: cell.C110);
        var x01 = FixedQ4816.Lerp(amount: ux, from: cell.C001, to: cell.C101);
        var x11 = FixedQ4816.Lerp(amount: ux, from: cell.C011, to: cell.C111);
        var y0 = FixedQ4816.Lerp(amount: uy, from: x00, to: x10);
        var y1 = FixedQ4816.Lerp(amount: uy, from: x01, to: x11);

        return ((FixedQ4816.Lerp(amount: uz, from: y0, to: y1) * FixedQ4816.FromInteger(value: 2)) - FixedQ4816.One);
    }

    // One lattice cell's eight corner values under one seed triple, the cell its least corner.
    private struct LatticeCell {
        public bool Filled;
        public uint SeedX, SeedY, SeedZ;
        public long X, Y, Z;
        public FixedQ4816 C000, C100, C010, C110, C001, C101, C011, C111;
    }

    // The cells this thread read last, direct-mapped by key: a field read and its nearby reads (a gradient's taps, a
    // ray's samples) fall in the same cell of every octave, so they hash its corners once. The corners are a pure
    // function of the key, so a cached cell answers exactly what hashing it again would.
    [ThreadStatic]
    private static LatticeCell[]? LatticeCells;

    private const int CellCacheBits = 6;

    private static ref readonly LatticeCell CellCorners(uint seedX, uint seedY, uint seedZ, long x, long y, long z) {
        var cells = (LatticeCells ??= new LatticeCell[(1 << CellCacheBits)]);
        var slot = unchecked((int)((((seedX * HashStreamA) ^ (((uint)x) * PcgMultiplier)) ^ ((((uint)y) * HashStreamB) ^ (((uint)z) * HashTumble))) >> (32 - CellCacheBits)));
        ref var cell = ref cells[slot];

        if (!cell.Filled || (cell.SeedX != seedX) || (cell.SeedY != seedY) || (cell.SeedZ != seedZ) || (cell.X != x) || (cell.Y != y) || (cell.Z != z)) {
            cell = new LatticeCell {
                Filled = true,
                SeedX = seedX,
                SeedY = seedY,
                SeedZ = seedZ,
                X = x,
                Y = y,
                Z = z,
                C000 = Corner(x: x, y: y, z: z),
                C100 = Corner(x: (x + 1L), y: y, z: z),
                C010 = Corner(x: x, y: (y + 1L), z: z),
                C110 = Corner(x: (x + 1L), y: (y + 1L), z: z),
                C001 = Corner(x: x, y: y, z: (z + 1L)),
                C101 = Corner(x: (x + 1L), y: y, z: (z + 1L)),
                C011 = Corner(x: x, y: (y + 1L), z: (z + 1L)),
                C111 = Corner(x: (x + 1L), y: (y + 1L), z: (z + 1L)),
            };
        }

        return ref cell;

        FixedQ4816 Corner(long x, long y, long z) => FixedQ4816.FromRawBits(value: ((long)(Pcg3d(
            x: unchecked((uint)x) ^ seedX,
            y: unchecked((uint)y) ^ seedY,
            z: unchecked((uint)z) ^ seedZ
        ).X >> 16)));
    }

    /// <summary>Sums octaves of <see cref="ValueNoise3(FixedVector3, uint, uint, uint)"/> as the renderer's <c>NoiseDisplace</c> does: octave
    /// <c>k</c> samples at <c>q·lacunarityᵏ</c> with seed <c>seed + k</c> (its Y and Z lanes keyed by that seed times
    /// <see cref="HashStreamA"/> and <see cref="HashStreamB"/>) and weighs <c>gainᵏ</c>.</summary>
    /// <param name="q">The first octave's point in lattice cells.</param>
    /// <param name="seed">The first octave's seed.</param>
    /// <param name="octaves">The octave count; none sums to zero.</param>
    /// <param name="gain">Each octave's weight over the one before.</param>
    /// <param name="lacunarity">Each octave's frequency over the one before.</param>
    /// <returns>The weighted sum, each term in <c>[-1, 1)</c> times its weight; the caller normalizes and scales it.</returns>
    public static FixedQ4816 Fbm3(FixedVector3 q, uint seed, int octaves, FixedQ4816 gain, FixedQ4816 lacunarity) =>
        Fbm3From(first: 0u, gain: gain, lacunarity: lacunarity, octaves: octaves, q: q, seed: seed, sum: FixedQ4816.Zero, weight: FixedQ4816.One);
    // Fbm3's octaves from `first` on, from the point, weight and sum its earlier octaves left: the one statement of an
    // octave, which the wide sum finishes a lane by when the lane leaves the machine-word steps.
    [MethodImpl(methodImplOptions: MethodImplOptions.AggressiveInlining)]
    private static FixedQ4816 Fbm3From(uint first, FixedVector3 q, uint seed, int octaves, FixedQ4816 gain, FixedQ4816 lacunarity, FixedQ4816 weight, FixedQ4816 sum) {
        for (var octave = first; (octave < octaves); octave++) {
            var octaveSeed = unchecked((seed + octave));

            sum += (weight * ValueNoise3(q: q, seedX: octaveSeed, seedY: unchecked((octaveSeed * HashStreamA)), seedZ: unchecked((octaveSeed * HashStreamB))));
            q *= lacunarity;
            weight *= gain;
        }

        return sum;
    }

    /// <summary>Sums octaves of value noise at a hardware vector's lanes of points at once, as
    /// <see cref="Fbm3(FixedVector3, uint, int, FixedQ4816, FixedQ4816)"/> sums them at one: each lane of the answer is the
    /// raw that method answers at the lane's point, gain and lacunarity, to the bit.</summary>
    /// <remarks>Every step is the scalar step's own integer arithmetic on machine words. A lattice cell is its point's
    /// floor and a corner the same <see cref="Pcg3d"/> X lane, each word held modulo 2³²; a fade is the same exact quintic
    /// rounded once to nearest with ties to even, its exact product (up to 2⁸⁴) formed from 32-bit partial products; each
    /// blend is <see cref="FixedQ4816.Lerp"/>'s narrow lane and each product <see cref="FixedQ4816"/> multiplication's,
    /// whose operands' magnitudes keep the exact product inside a signed long and whose rounding is the wide lane's to the
    /// bit. A lane whose point, weight, gain or lacunarity reaches 2³¹ raws in magnitude would need the wide lane: it leaves
    /// the vector at that octave and finishes through the scalar octave from the state it holds there, so it answers the
    /// scalar's bits as well. The scalar's cell cache only saves hashing, so reading no cache changes no answer.</remarks>
    /// <param name="x">Each lane's first-octave X, in lattice cells, as a raw.</param>
    /// <param name="y">Each lane's first-octave Y, as a raw.</param>
    /// <param name="z">Each lane's first-octave Z, as a raw.</param>
    /// <param name="seed">The first octave's seed, every lane's.</param>
    /// <param name="octaves">The octave count, every lane's; none sums to zero.</param>
    /// <param name="gain">Each lane's weight of an octave over the one before, as a raw.</param>
    /// <param name="lacunarity">Each lane's frequency of an octave over the one before, as a raw.</param>
    /// <returns>Each lane's weighted sum, as a raw.</returns>
    public static Vector<long> Fbm3(Vector<long> x, Vector<long> y, Vector<long> z, uint seed, int octaves, Vector<long> gain, Vector<long> lacunarity) {
        var weight = new Vector<long>(value: FadeOne);
        var sum = Vector<long>.Zero;
        // The lanes that left the vector, and the sums the scalar octaves finished them with.
        var escaped = Vector<long>.Zero;
        Span<long> finished = stackalloc long[Vector<long>.Count];

        finished.Clear();

        for (var octave = 0u; (octave < octaves); octave++) {
            var narrow = (((NarrowLanes(value: x) & NarrowLanes(value: y)) & (NarrowLanes(value: z) & NarrowLanes(value: weight))) & (NarrowLanes(value: gain) & NarrowLanes(value: lacunarity)));
            var leaving = Vector.AndNot(left: ~narrow, right: escaped);

            if (!Vector.EqualsAll(left: leaving, right: Vector<long>.Zero)) {
                for (var lane = 0; (lane < Vector<long>.Count); lane++) {
                    if (leaving[lane] == 0L) { continue; }

                    finished[lane] = Fbm3From(
                        first: octave,
                        gain: FixedQ4816.FromRawBits(value: gain[lane]),
                        lacunarity: FixedQ4816.FromRawBits(value: lacunarity[lane]),
                        octaves: octaves,
                        q: new FixedVector3(X: FixedQ4816.FromRawBits(value: x[lane]), Y: FixedQ4816.FromRawBits(value: y[lane]), Z: FixedQ4816.FromRawBits(value: z[lane])),
                        seed: seed,
                        sum: FixedQ4816.FromRawBits(value: sum[lane]),
                        weight: FixedQ4816.FromRawBits(value: weight[lane])
                    ).Value;
                }

                escaped |= leaving;

                if (Vector.EqualsAll(left: escaped, right: Vector<long>.AllBitsSet)) { break; }
            }

            // An escaped lane walks on with the rest, its words wrapping where the scalar's would not; its finished sum
            // replaces whatever it reaches.
            var octaveSeed = unchecked((seed + octave));

            sum += MultiplyNarrow(left: weight, right: ValueNoise3Lanes(seedX: octaveSeed, seedY: unchecked((octaveSeed * HashStreamA)), seedZ: unchecked((octaveSeed * HashStreamB)), x: x, y: y, z: z));
            x = MultiplyNarrow(left: x, right: lacunarity);
            y = MultiplyNarrow(left: y, right: lacunarity);
            z = MultiplyNarrow(left: z, right: lacunarity);
            weight = MultiplyNarrow(left: weight, right: gain);
        }

        return Vector.ConditionalSelect(condition: escaped, left: new Vector<long>(values: finished), right: sum);
    }

    // The low 32 bits of a 64-bit lane, where the wide hash keeps each uint word.
    private const ulong WordMask = 0xFFFF_FFFFUL;
    // A raw magnitude below which two factors' exact product stays inside a signed long: the carriers' narrow lane.
    private const ulong NarrowRaw = (1UL << 31);

    // All ones in each lane whose magnitude lies below NarrowRaw; the carrier's minimum, whose magnitude wraps, is not.
    private static Vector<long> NarrowLanes(Vector<long> value) {
        var sign = Vector.ShiftRightArithmetic(value: value, shiftCount: 63);

        return Vector.AsVectorInt64(value: Vector.LessThan(left: Vector.AsVectorUInt64(value: ((value ^ sign) - sign)), right: new Vector<ulong>(value: NarrowRaw)));
    }
    // An exact product inside a signed long rounded to the Q48.16 grid, to nearest with ties to even on its magnitude and
    // the sign put back: SignedFixedPointArithmetic's narrow rounding, a lane at a time.
    private static Vector<long> RoundNarrow(Vector<long> product) {
        var sign = Vector.ShiftRightArithmetic(value: product, shiftCount: 63);
        var magnitude = Vector.AsVectorUInt64(value: ((product ^ sign) - sign));
        var truncated = Vector.ShiftRightLogical(value: magnitude, shiftCount: FixedQ4816.FractionBitCount);
        var remainder = (magnitude & new Vector<ulong>(value: ((ulong)(FadeOne - 1L))));
        var half = new Vector<ulong>(value: ((ulong)(FadeOne >> 1)));
        // A raised lane is all ones, so subtracting it adds one.
        var raise = (Vector.GreaterThan(left: remainder, right: half) | (Vector.Equals(left: remainder, right: half) & Vector.Equals(left: (truncated & Vector<ulong>.One), right: Vector<ulong>.One)));
        var result = Vector.AsVectorInt64(value: (truncated - raise));

        return ((result ^ sign) - sign);
    }
    // FixedQ4816 multiplication's narrow lane: both magnitudes below NarrowRaw.
    private static Vector<long> MultiplyNarrow(Vector<long> left, Vector<long> right) => RoundNarrow(product: (left * right));
    // FixedQ4816.Lerp's narrow lane, from·2¹⁶ + to·amount − from·amount rounded once: every magnitude below 2³⁰.
    private static Vector<long> LerpNarrow(Vector<long> from, Vector<long> to, Vector<long> amount) =>
        RoundNarrow(product: ((Vector.ShiftLeft(value: from, shiftCount: FixedQ4816.FractionBitCount) + (to * amount)) - (from * amount)));
    // QuinticFade at fractions in [0, 1): r³·(6r² − 15·2¹⁶·r + 10·2³²), exact, over 2⁶⁴ rounded to nearest with ties to
    // even. r³ is under 2⁴⁸ and the inner factor in (2³², 10·2³²], so their product is the sum of four 32-bit partial
    // products, the highest under 2²⁰, and the quotient and the remainder split at 2⁶⁴ without a carry past a word.
    private static Vector<long> QuinticFadeLanes(Vector<long> t) {
        var inner = Vector.AsVectorUInt64(value: ((((t * new Vector<long>(value: 6L)) - new Vector<long>(value: (15L * FadeOne))) * t) + new Vector<long>(value: ((10L * FadeOne) * FadeOne))));
        var r = Vector.AsVectorUInt64(value: t);
        var cube = ((r * r) * r);
        var (cubeHigh, cubeLow) = (Vector.ShiftRightLogical(value: cube, shiftCount: 32), (cube & new Vector<ulong>(value: WordMask)));
        var (innerHigh, innerLow) = (Vector.ShiftRightLogical(value: inner, shiftCount: 32), (inner & new Vector<ulong>(value: WordMask)));
        var low = (cubeLow * innerLow);
        var middle = (((cubeHigh * innerLow) + (cubeLow * innerHigh)) + Vector.ShiftRightLogical(value: low, shiftCount: 32));
        var truncated = ((cubeHigh * innerHigh) + Vector.ShiftRightLogical(value: middle, shiftCount: 32));
        var remainder = (Vector.ShiftLeft(value: (middle & new Vector<ulong>(value: WordMask)), shiftCount: 32) | (low & new Vector<ulong>(value: WordMask)));
        var half = new Vector<ulong>(value: (1UL << 63));
        var raise = (Vector.GreaterThan(left: remainder, right: half) | (Vector.Equals(left: remainder, right: half) & Vector.Equals(left: (truncated & Vector<ulong>.One), right: Vector<ulong>.One)));

        return Vector.AsVectorInt64(value: (truncated - raise));
    }
    // Pcg3d's X lane at each lane's three words, every word below 2³² and each step taken modulo 2³².
    private static Vector<ulong> Pcg3dX(Vector<ulong> x, Vector<ulong> y, Vector<ulong> z) {
        var mask = new Vector<ulong>(value: WordMask);
        var multiplier = new Vector<ulong>(value: PcgMultiplier);
        var increment = new Vector<ulong>(value: PcgIncrement);

        x = (((x * multiplier) + increment) & mask);
        y = (((y * multiplier) + increment) & mask);
        z = (((z * multiplier) + increment) & mask);
        x = ((x + (y * z)) & mask);
        y = ((y + (z * x)) & mask);
        z = ((z + (x * y)) & mask);
        x ^= Vector.ShiftRightLogical(value: x, shiftCount: 16);
        y ^= Vector.ShiftRightLogical(value: y, shiftCount: 16);
        z ^= Vector.ShiftRightLogical(value: z, shiftCount: 16);

        // The last round's X takes its sum first, so no later word of that round reaches it.
        return ((x + (y * z)) & mask);
    }
    // One octave of ValueNoise3 at each lane's point: the lane's cell, its eight corners' hashed fractions, and the same
    // three Lerp levels, remapped to [-1, 1).
    private static Vector<long> ValueNoise3Lanes(Vector<long> x, Vector<long> y, Vector<long> z, uint seedX, uint seedY, uint seedZ) {
        var cx = Vector.ShiftRightArithmetic(value: x, shiftCount: FixedQ4816.FractionBitCount);
        var cy = Vector.ShiftRightArithmetic(value: y, shiftCount: FixedQ4816.FractionBitCount);
        var cz = Vector.ShiftRightArithmetic(value: z, shiftCount: FixedQ4816.FractionBitCount);
        var ux = QuinticFadeLanes(t: (x - Vector.ShiftLeft(value: cx, shiftCount: FixedQ4816.FractionBitCount)));
        var uy = QuinticFadeLanes(t: (y - Vector.ShiftLeft(value: cy, shiftCount: FixedQ4816.FractionBitCount)));
        var uz = QuinticFadeLanes(t: (z - Vector.ShiftLeft(value: cz, shiftCount: FixedQ4816.FractionBitCount)));
        // A cell coordinate's uint, as the scalar's unchecked conversion keeps it, keyed with its axis's seed.
        static Vector<ulong> Word(Vector<long> cell, uint seed) => ((Vector.AsVectorUInt64(value: cell) & new Vector<ulong>(value: WordMask)) ^ new Vector<ulong>(value: seed));
        var (x0, x1) = (Word(cell: cx, seed: seedX), Word(cell: (cx + Vector<long>.One), seed: seedX));
        var (y0, y1) = (Word(cell: cy, seed: seedY), Word(cell: (cy + Vector<long>.One), seed: seedY));
        var (z0, z1) = (Word(cell: cz, seed: seedZ), Word(cell: (cz + Vector<long>.One), seed: seedZ));
        static Vector<long> Corner(Vector<ulong> x, Vector<ulong> y, Vector<ulong> z) => Vector.AsVectorInt64(value: Vector.ShiftRightLogical(value: Pcg3dX(x: x, y: y, z: z), shiftCount: 16));
        var x00 = LerpNarrow(amount: ux, from: Corner(x: x0, y: y0, z: z0), to: Corner(x: x1, y: y0, z: z0));
        var x10 = LerpNarrow(amount: ux, from: Corner(x: x0, y: y1, z: z0), to: Corner(x: x1, y: y1, z: z0));
        var x01 = LerpNarrow(amount: ux, from: Corner(x: x0, y: y0, z: z1), to: Corner(x: x1, y: y0, z: z1));
        var x11 = LerpNarrow(amount: ux, from: Corner(x: x0, y: y1, z: z1), to: Corner(x: x1, y: y1, z: z1));
        var y0Blend = LerpNarrow(amount: uy, from: x00, to: x10);
        var y1Blend = LerpNarrow(amount: uy, from: x01, to: x11);

        return (MultiplyNarrow(left: LerpNarrow(amount: uz, from: y0Blend, to: y1Blend), right: new Vector<long>(value: (2L * FadeOne))) - new Vector<long>(value: FadeOne));
    }
    /// <summary>Samples one octave of 3D value noise at a point that carries its gradient: the value
    /// <see cref="ValueNoise3(FixedVector3, uint, uint, uint)"/> answers at the point's value, and its gradient by the chain
    /// rule through the trilinear blend and each axis's quintic fade, whose slope is <c>30t²(1 − t)²</c>.</summary>
    /// <param name="q">The point in lattice cells, with its gradient.</param>
    /// <param name="seedX">The seed each corner's X lane is keyed with.</param>
    /// <param name="seedY">The seed each corner's Y lane is keyed with.</param>
    /// <param name="seedZ">The seed each corner's Z lane is keyed with.</param>
    /// <returns>The noise with its gradient.</returns>
    public static FixedGradient ValueNoise3(FixedGradient3 q, uint seedX, uint seedY, uint seedZ) {
        var point = q.Value;
        var value = ValueNoise3(q: point, seedX: seedX, seedY: seedY, seedZ: seedZ);
        var cx = (point.X.Value >> FixedQ4816.FractionBitCount);
        var cy = (point.Y.Value >> FixedQ4816.FractionBitCount);
        var cz = (point.Z.Value >> FixedQ4816.FractionBitCount);
        var tx = (point.X - FixedQ4816.FromInteger(value: cx));
        var ty = (point.Y - FixedQ4816.FromInteger(value: cy));
        var tz = (point.Z - FixedQ4816.FromInteger(value: cz));

        var (ux, uy, uz) = (QuinticFade(t: tx), QuinticFade(t: ty), QuinticFade(t: tz));
        ref readonly var cell = ref CellCorners(seedX: seedX, seedY: seedY, seedZ: seedZ, x: cx, y: cy, z: cz);
        // The blend's partials along each fade: the other two fades blending the corner differences across that axis.
        var dx = FixedQ4816.Lerp(amount: uz,
            from: FixedQ4816.Lerp(amount: uy, from: (cell.C100 - cell.C000), to: (cell.C110 - cell.C010)),
            to: FixedQ4816.Lerp(amount: uy, from: (cell.C101 - cell.C001), to: (cell.C111 - cell.C011)));
        var dy = FixedQ4816.Lerp(amount: uz,
            from: FixedQ4816.Lerp(amount: ux, from: (cell.C010 - cell.C000), to: (cell.C110 - cell.C100)),
            to: FixedQ4816.Lerp(amount: ux, from: (cell.C011 - cell.C001), to: (cell.C111 - cell.C101)));
        var dz = FixedQ4816.Lerp(amount: uy,
            from: FixedQ4816.Lerp(amount: ux, from: (cell.C001 - cell.C000), to: (cell.C101 - cell.C100)),
            to: FixedQ4816.Lerp(amount: ux, from: (cell.C011 - cell.C010), to: (cell.C111 - cell.C110)));
        var two = FixedQ4816.FromInteger(value: 2);

        return new FixedGradient(
            Value: value,
            Gradient: (((q.X.Gradient * ((two * dx) * QuinticFadeSlope(t: tx))) + (q.Y.Gradient * ((two * dy) * QuinticFadeSlope(t: ty)))) + (q.Z.Gradient * ((two * dz) * QuinticFadeSlope(t: tz))))
        );
    }

    // The quintic fade's slope 30t²(1 − t)² at a lattice fraction.
    private static FixedQ4816 QuinticFadeSlope(FixedQ4816 t) {
        var rest = (FixedQ4816.One - t);

        return (FixedQ4816.FromInteger(value: 30) * ((t * t) * (rest * rest)));
    }

    /// <summary>Sums octaves of <see cref="ValueNoise3(FixedGradient3, uint, uint, uint)"/> at a point that carries its
    /// gradient, as <see cref="Fbm3(FixedVector3, uint, int, FixedQ4816, FixedQ4816)"/> sums them at a point.</summary>
    /// <param name="q">The first octave's point in lattice cells, with its gradient.</param>
    /// <param name="seed">The first octave's seed.</param>
    /// <param name="octaves">The octave count; none sums to zero.</param>
    /// <param name="gain">Each octave's weight over the one before.</param>
    /// <param name="lacunarity">Each octave's frequency over the one before.</param>
    /// <returns>The weighted sum with its gradient.</returns>
    public static FixedGradient Fbm3(FixedGradient3 q, uint seed, int octaves, FixedQ4816 gain, FixedQ4816 lacunarity) {
        var weight = FixedQ4816.One;
        FixedGradient sum = FixedQ4816.Zero;

        for (var octave = 0u; (octave < octaves); octave++) {
            var octaveSeed = unchecked((seed + octave));

            sum = FixedGradients.Add(a: sum, b: FixedGradients.Multiply(a: weight, b: ValueNoise3(q: q, seedX: octaveSeed, seedY: unchecked((octaveSeed * HashStreamA)), seedZ: unchecked((octaveSeed * HashStreamB)))));
            q = FixedGradients.Multiply(a: q, b: lacunarity);
            weight *= gain;
        }

        return sum;
    }
    /// <summary>Encloses every <see cref="ValueNoise3(FixedVector3, uint, uint, uint)"/> answer over a box of lattice points.</summary>
    /// <param name="x">The box's extent along X, in lattice cells.</param>
    /// <param name="y">The box's extent along Y, in lattice cells.</param>
    /// <param name="z">The box's extent along Z, in lattice cells.</param>
    /// <param name="seedX">The seed each corner's X lane is keyed with.</param>
    /// <param name="seedY">The seed each corner's Y lane is keyed with.</param>
    /// <param name="seedZ">The seed each corner's Z lane is keyed with.</param>
    /// <returns>An interval holding <see cref="ValueNoise3(FixedVector3, uint, uint, uint)"/> at every representable point of the box: certified, not
    /// estimated, and never wider than <c>[-1, 1]</c>, which an unbounded box answers.</returns>
    /// <remarks>
    /// <para>Inside one cell the noise is a trilinear blend of its corners over the fades <c>u</c>, and a trilinear
    /// function takes its extremes over a box of <c>u</c> at the box's vertices. The fade is non-decreasing
    /// (<see cref="QuinticFade"/>), so the fades of a box of fractions lie between those of its ends, and the blend's
    /// exact range over them is read at its eight vertices, exactly, in integers. The point blend rounds each of its
    /// three nested lerps once, so it lies within a raw and a half of the exact blend at the same fades; the range is
    /// widened by two raws a side for it, and held to the hull of the cell's corners, which every lerp of them stays
    /// inside.</para>
    /// <para>A box over more than eight cells takes the hull of every corner it touches instead, and one over more than
    /// sixty-four corners the whole band. Each rule only widens as the box grows, so a box inside another answers inside
    /// the other's interval.</para>
    /// </remarks>
    public static FixedInterval ValueNoise3Bounds(FixedInterval x, FixedInterval y, FixedInterval z, uint seedX, uint seedY, uint seedZ) {
        if (x.IsUnbounded || y.IsUnbounded || z.IsUnbounded) {
            return NoiseBand;
        }

        var (x0, x1) = ((x.Lower.Value >> FixedQ4816.FractionBitCount), (x.Upper.Value >> FixedQ4816.FractionBitCount));
        var (y0, y1) = ((y.Lower.Value >> FixedQ4816.FractionBitCount), (y.Upper.Value >> FixedQ4816.FractionBitCount));
        var (z0, z1) = ((z.Lower.Value >> FixedQ4816.FractionBitCount), (z.Upper.Value >> FixedQ4816.FractionBitCount));
        // The cells the box touches along each axis; a span past the hull's corner count along any axis answers the band
        // before the product of the spans can overflow.
        var (nx, ny, nz) = (((x1 - x0) + 1L), ((y1 - y0) + 1L), ((z1 - z0) + 1L));

        if ((nx >= HullCorners) || (ny >= HullCorners) || (nz >= HullCorners) || ((((nx + 1L) * (ny + 1L)) * (nz + 1L)) > HullCorners)) {
            return NoiseBand;
        }

        var least = long.MaxValue;
        var most = long.MinValue;

        if (((nx * ny) * nz) > BlendedCells) {
            for (var cz = z0; (cz <= z1); cz++) {
                for (var cy = y0; (cy <= y1); cy++) {
                    for (var cx = x0; (cx <= x1); cx++) {
                        ref readonly var cell = ref CellCorners(seedX: seedX, seedY: seedY, seedZ: seedZ, x: cx, y: cy, z: cz);

                        var (low, high) = CornerHull(cell: in cell);

                        least = Math.Min(val1: least, val2: low);
                        most = Math.Max(val1: most, val2: high);
                    }
                }
            }
        } else {
            for (var cz = z0; (cz <= z1); cz++) {
                var (uz0, uz1) = Fades(cell: cz, extent: z);

                for (var cy = y0; (cy <= y1); cy++) {
                    var (uy0, uy1) = Fades(cell: cy, extent: y);

                    for (var cx = x0; (cx <= x1); cx++) {
                        var (ux0, ux1) = Fades(cell: cx, extent: x);
                        ref readonly var cell = ref CellCorners(seedX: seedX, seedY: seedY, seedZ: seedZ, x: cx, y: cy, z: cz);

                        var (low, high) = BlendRange(cell: in cell, ux0: ux0, ux1: ux1, uy0: uy0, uy1: uy1, uz0: uz0, uz1: uz1);

                        least = Math.Min(val1: least, val2: low);
                        most = Math.Max(val1: most, val2: high);
                    }
                }
            }
        }

        // Twice the blend less one, exact on the grid.
        return new FixedInterval(lower: FixedQ4816.FromRawBits(value: ((2L * least) - FadeOne)), upper: FixedQ4816.FromRawBits(value: ((2L * most) - FadeOne)));
    }
    /// <summary>Encloses every <see cref="Fbm3(FixedVector3, uint, int, FixedQ4816, FixedQ4816)"/> answer over a box of first-octave lattice points: each octave's
    /// <see cref="ValueNoise3Bounds"/> over the box carried to that octave by the same rounded scaling
    /// (<see cref="FixedInterval.RoundedProduct"/>), weighed and summed in outward-rounded interval arithmetic.</summary>
    /// <param name="x">The box's extent along X, in first-octave lattice cells.</param>
    /// <param name="y">The box's extent along Y, in first-octave lattice cells.</param>
    /// <param name="z">The box's extent along Z, in first-octave lattice cells.</param>
    /// <param name="seed">The first octave's seed.</param>
    /// <param name="octaves">The octave count; none sums to zero.</param>
    /// <param name="gain">Each octave's weight over the one before.</param>
    /// <param name="lacunarity">Each octave's frequency over the one before.</param>
    /// <returns>An interval holding <see cref="Fbm3(FixedVector3, uint, int, FixedQ4816, FixedQ4816)"/> at every representable point of the box; unbounded only where a
    /// weighted sum leaves the carrier.</returns>
    public static FixedInterval Fbm3Bounds(FixedInterval x, FixedInterval y, FixedInterval z, uint seed, int octaves, FixedQ4816 gain, FixedQ4816 lacunarity) {
        var weight = FixedQ4816.One;
        var sum = FixedInterval.FromPoint(value: FixedQ4816.Zero);

        for (var octave = 0u; (octave < octaves); octave++) {
            var octaveSeed = unchecked((seed + octave));

            sum += (FixedInterval.FromPoint(value: weight) * ValueNoise3Bounds(seedX: octaveSeed, seedY: unchecked((octaveSeed * HashStreamA)),
                seedZ: unchecked((octaveSeed * HashStreamB)), x: x, y: y, z: z));
            (x, y, z) = (FixedInterval.RoundedProduct(factor: lacunarity, value: x), FixedInterval.RoundedProduct(factor: lacunarity, value: y),
                FixedInterval.RoundedProduct(factor: lacunarity, value: z));
            weight *= gain;
        }

        return sum;
    }
    /// <summary>Encloses every fBm over a box of first-octave lattice points whose gain and lacunarity each lie in an
    /// interval: <see cref="Fbm3(FixedVector3, uint, int, FixedQ4816, FixedQ4816)"/> at every gain and lacunarity a point
    /// of their intervals holds, and the exact-arithmetic sum another reader evaluates at any of them. Degenerate
    /// intervals are <see cref="Fbm3Bounds(FixedInterval, FixedInterval, FixedInterval, uint, int, FixedQ4816, FixedQ4816)"/>;
    /// otherwise each octave's weight and lattice box are the outward-rounded products, which hold every nearest-rounded
    /// product of their points.</summary>
    /// <param name="x">The box's extent along X, in first-octave lattice cells.</param>
    /// <param name="y">The box's extent along Y, in first-octave lattice cells.</param>
    /// <param name="z">The box's extent along Z, in first-octave lattice cells.</param>
    /// <param name="seed">The first octave's seed.</param>
    /// <param name="octaves">The octave count; none sums to zero.</param>
    /// <param name="gain">The interval holding each octave's weight over the one before.</param>
    /// <param name="lacunarity">The interval holding each octave's frequency over the one before.</param>
    /// <returns>The enclosure; unbounded where a product or weighted sum leaves the carrier.</returns>
    public static FixedInterval Fbm3Bounds(FixedInterval x, FixedInterval y, FixedInterval z, uint seed, int octaves, FixedInterval gain, FixedInterval lacunarity) {
        if (!gain.IsUnbounded && !lacunarity.IsUnbounded && (gain.Lower == gain.Upper) && (lacunarity.Lower == lacunarity.Upper)) {
            return Fbm3Bounds(gain: gain.Lower, lacunarity: lacunarity.Lower, octaves: octaves, seed: seed, x: x, y: y, z: z);
        }

        var weight = FixedInterval.FromPoint(value: FixedQ4816.One);
        var sum = FixedInterval.FromPoint(value: FixedQ4816.Zero);

        for (var octave = 0u; (octave < octaves); octave++) {
            var octaveSeed = unchecked((seed + octave));

            sum += (weight * ValueNoise3Bounds(seedX: octaveSeed, seedY: unchecked((octaveSeed * HashStreamA)),
                seedZ: unchecked((octaveSeed * HashStreamB)), x: x, y: y, z: z));
            (x, y, z) = ((x * lacunarity), (y * lacunarity), (z * lacunarity));
            weight *= gain;
        }

        return sum;
    }
    /// <summary>Samples fractal value noise over a cell index (XZ), Q48.16 throughout: the one construction a world
    /// field-lattice Noise fill and a placement Noise region both sum. Octave <c>k</c> is <see cref="ValueNoise01"/> over a
    /// noise-cell edge of <c>frequency</c> halved <c>k</c> times (floored at one cell), seeded <c>seed + k·</c><see
    /// cref="HashStreamA"/>, and weighs the amplitude one halved <c>k</c> times (a raw shift); the sum is divided by the
    /// weights' sum.</summary>
    /// <param name="cellX">The cell index along X.</param>
    /// <param name="cellZ">The cell index along Z.</param>
    /// <param name="frequency">The first octave's noise-cell edge in lattice cells; below one reads as one.</param>
    /// <param name="octaves">The octave count (at least 1).</param>
    /// <param name="seed">The first octave's hash seed; a caller folds the world seed into it
    /// (<see cref="PackedIntPair.FoldXor"/>).</param>
    /// <returns>The weighted mean of the octaves, in <c>[0, 1)</c>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="octaves"/> is below one.</exception>
    public static FixedQ4816 Fbm01(int cellX, int cellZ, int frequency, int octaves, uint seed) {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            other: 1,
            value: octaves
        );

        var amplitude = FixedQ4816.One;
        var total = FixedQ4816.Zero;
        var weight = FixedQ4816.Zero;
        var cells = frequency;

        for (var octave = 0; (octave < octaves); octave++) {
            total += (amplitude * ValueNoise01(
                cellX: cellX,
                cellZ: cellZ,
                noiseCells: Math.Max(
                    val1: 1,
                    val2: cells
                ),
                seed: unchecked((seed + (((uint)octave) * HashStreamA)))
            ));
            weight += amplitude;
            amplitude = FixedQ4816.FromRawBits(value: (amplitude.Value >> 1));
            cells = Math.Max(
                val1: 1,
                val2: (cells >> 1)
            );
        }

        return (total / weight);
    }

    // The fades of the box's fractions within one cell along an axis: those of its two ends, clipped to the cell.
    private static (long Low, long High) Fades(long cell, FixedInterval extent) {
        var origin = (cell << FixedQ4816.FractionBitCount);
        var low = (Math.Max(val1: extent.Lower.Value, val2: origin) - origin);
        var high = (Math.Min(val1: extent.Upper.Value, val2: (origin + (FadeOne - 1L))) - origin);

        return (QuinticFade(t: FixedQ4816.FromRawBits(value: low)).Value, QuinticFade(t: FixedQ4816.FromRawBits(value: high)).Value);
    }
    private static (long Low, long High) CornerHull(in LatticeCell cell) {
        var low = Math.Min(val1: Math.Min(val1: Math.Min(val1: cell.C000.Value, val2: cell.C100.Value), val2: Math.Min(val1: cell.C010.Value, val2: cell.C110.Value)),
            val2: Math.Min(val1: Math.Min(val1: cell.C001.Value, val2: cell.C101.Value), val2: Math.Min(val1: cell.C011.Value, val2: cell.C111.Value)));
        var high = Math.Max(val1: Math.Max(val1: Math.Max(val1: cell.C000.Value, val2: cell.C100.Value), val2: Math.Max(val1: cell.C010.Value, val2: cell.C110.Value)),
            val2: Math.Max(val1: Math.Max(val1: cell.C001.Value, val2: cell.C101.Value), val2: Math.Max(val1: cell.C011.Value, val2: cell.C111.Value)));

        return (low, high);
    }
    // The raws one cell's rounded blend can take over a box of fades: the exact trilinear blend at the box's eight
    // vertices, each lerp a·(1 − u) + b·u formed exactly in unsigned integers (corners under 2¹⁶ and fades in [0, 2¹⁶]
    // keep the third level under 2⁶⁴), widened by two raws a side for the point blend's three roundings and held to the
    // corners' hull.
    private static (long Low, long High) BlendRange(in LatticeCell cell, long ux0, long ux1, long uy0, long uy1, long uz0, long uz1) {
        var least = ulong.MaxValue;
        var most = ulong.MinValue;

        for (var ix = 0; (ix < 2); ix++) {
            var ux = ((ulong)((ix == 0) ? ux0 : ux1));
            var x00 = Blend(from: ((ulong)cell.C000.Value), to: ((ulong)cell.C100.Value), u: ux);
            var x10 = Blend(from: ((ulong)cell.C010.Value), to: ((ulong)cell.C110.Value), u: ux);
            var x01 = Blend(from: ((ulong)cell.C001.Value), to: ((ulong)cell.C101.Value), u: ux);
            var x11 = Blend(from: ((ulong)cell.C011.Value), to: ((ulong)cell.C111.Value), u: ux);

            for (var iy = 0; (iy < 2); iy++) {
                var uy = ((ulong)((iy == 0) ? uy0 : uy1));
                var y0 = Blend(from: x00, to: x10, u: uy);
                var y1 = Blend(from: x01, to: x11, u: uy);

                for (var iz = 0; (iz < 2); iz++) {
                    var value = Blend(from: y0, to: y1, u: ((ulong)((iz == 0) ? uz0 : uz1)));

                    least = Math.Min(val1: least, val2: value);
                    most = Math.Max(val1: most, val2: value);
                }
            }
        }

        const int Scale = (3 * FixedQ4816.FractionBitCount);

        var (hullLow, hullHigh) = CornerHull(cell: in cell);
        var low = (((long)(least >> Scale)) - 2L);
        var high = ((((long)(most >> Scale)) + (((most & ((1UL << Scale) - 1UL)) != 0UL) ? 1L : 0L)) + 2L);

        return (Math.Max(val1: low, val2: hullLow), Math.Min(val1: high, val2: hullHigh));

        static ulong Blend(ulong from, ulong to, ulong u) =>
            ((from * (((ulong)FadeOne) - u)) + (to * u));
    }

    /// <summary>Samples one octave of 2D value noise over a cell index (XZ), Q48.16 throughout.</summary>
    /// <param name="cellX">The cell index along X.</param>
    /// <param name="cellZ">The cell index along Z.</param>
    /// <param name="noiseCells">The noise-cell edge in lattice cells (at least 1).</param>
    /// <param name="seed">The hash seed for this octave.</param>
    /// <returns>A quintic-smoothed value in <c>[0, 1)</c>: the four corner hashes blended by
    /// <see cref="FixedQ4816.Lerp"/>, which rounds each blend once.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="noiseCells"/> is below one.</exception>
    public static FixedQ4816 ValueNoise01(int cellX, int cellZ, int noiseCells, uint seed) {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            other: 1,
            value: noiseCells
        );

        // Floored division, so a negative cell index still yields a fractional offset in [0, 1) — truncating
        // division would hand the quintic a negative fade and extrapolate outside the corner band.
        var nx = cellX.FloorDivide(divisor: noiseCells);
        var nz = cellZ.FloorDivide(divisor: noiseCells);
        var edge = FixedQ4816.FromInteger(value: noiseCells);
        var fx = (FixedQ4816.FromInteger(value: cellX.FloorModulo(modulus: noiseCells)) / edge);
        var fz = (FixedQ4816.FromInteger(value: cellZ.FloorModulo(modulus: noiseCells)) / edge);
        var ux = QuinticFade(t: fx);
        var uz = QuinticFade(t: fz);
        var c00 = Corner01(
            cellX: ((uint)nx),
            cellZ: ((uint)nz),
            seed: seed
        );
        var c10 = Corner01(
            cellX: ((uint)(nx + 1)),
            cellZ: ((uint)nz),
            seed: seed
        );
        var c01 = Corner01(
            cellX: ((uint)nx),
            cellZ: ((uint)(nz + 1)),
            seed: seed
        );
        var c11 = Corner01(
            cellX: ((uint)(nx + 1)),
            cellZ: ((uint)(nz + 1)),
            seed: seed
        );

        return FixedQ4816.Lerp(
            amount: uz,
            from: FixedQ4816.Lerp(
                amount: ux,
                from: c00,
                to: c10
            ),
            to: FixedQ4816.Lerp(
                amount: ux,
                from: c01,
                to: c11
            )
        );
    }
}
