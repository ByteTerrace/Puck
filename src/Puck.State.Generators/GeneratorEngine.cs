using Puck.Maths;

namespace Puck.State;

/// <summary>
/// The one deterministic sampling core behind every <see cref="Draw"/> site — shared by the live <c>Generate</c>
/// mutation (the document project's evaluator) and its boot/first-fill resolver, which runs before an evaluator exists at all and
/// therefore cannot reach into that project. Living here — the lowest layer both reach — is what keeps there from
/// ever being a second implementation of "how a draw draws" to disagree with the first.
/// </summary>
/// <remarks>
/// <para><b>The seed ladder, four rungs.</b> <see cref="ComputeSeedState"/> folds, in order:
/// <list type="number">
/// <item><description>the engine constant — never authored, never varies by document; it exists only so this
/// system's streams cannot collide by accident with any other seeded system that folds the same document
/// values;</description></item>
/// <item><description>the document's own <c>generation.worldSeed</c> — the author's single "reroll the whole world"
/// lever, moving every site at once;</description></item>
/// <item><description>the running instance's identity — the boot instance's constant name, or a spawned
/// <c>world.instance.start</c> instance's own name. Not document data: it is what lets three instances of one
/// document draw differently while each stays exactly reproducible from (document, instance name, draw
/// history);</description></item>
/// <item><description>the site descriptor — what separates two sites. An identity,
/// never a position: a positional ordinal is read off the live document's site set, which moves whenever the boot
/// resolver clears a settled facet, a <c>world.row.remove state</c> retires a draw row, or an <c>UpsertStateRow</c> adds
/// one — silently re-pointing a live site's stream while its cursor kept counting.</description></item>
/// </list>
/// Every rung is length-delimited before its bytes, so no two different rung sequences can fold to the same
/// pre-image: without the delimiter an instance named <c>ab</c> at site <c>c</c> and one named <c>a</c> at site
/// <c>bc</c> present the same byte stream to the hash.</para>
/// <para><b>The stream id is derived from the site alone</b> and masked small
/// (<see cref="SiteStreamIdMask"/>) — <c>Pcg32XshRr</c> collapses increments whose ids sit <c>2^62</c> apart, which a
/// masked id can never reach. A stream-id collision between two sites is harmless because their seeds still differ by
/// the descriptor rung above.</para>
/// <para><b>Seeking, not replaying.</b> Cursors and authored skips count raw generator advances,
/// including rejected bounded words. Resuming seeks directly to that raw position; it never replays prior results.
/// An emission reports its actual advances, so rejection changes neither seeking nor deterministic replay.</para>
/// <para><b>An extended source</b> (<see cref="StateGenerator.Extended"/>) draws through a <c>Pcg32Extended</c>
/// instead of the bare base generator — the same sampling code, generic over <see cref="IDrawGenerator"/>, never a
/// second copy of it. The table is document data (authored directly, or compiled from a script at rebuild time; see
/// <see cref="TryBuildExtendedTable"/>), so nothing about the seek/cursor contract above changes. <c>Compiled</c>'s
/// cache holds the built extended generator beside the cursor it was built for, so a site drawn every tick draws IN
/// PLACE with no rebuild and no allocation; a cursor mismatch rebuilds once.</para>
/// </remarks>
public static partial class GeneratorEngine {
    /// <summary>The engine-wide constant folded into every site's seed — the ladder's first rung.</summary>
    private const ulong EngineConstant = 0x5075636B44726177UL; // "PuckDraw", ASCII, as a fixed 64-bit constant.
    /// <summary>The largest <c>Pcg32XshRr</c> stream id a site descriptor maps onto — see this type's remarks.</summary>
    private const ulong SiteStreamIdMask = 0xFFFFUL;

    private static readonly Puck.Abstractions.CodeDerivedTable<StateGenerator, CompiledSource> CompiledValue = new();
    private static readonly uint[] PlaneDirectionNumbers = BuildPlaneDirectionNumbers();

    private static uint[] BuildPlaneDirectionNumbers() {
        var directions = new uint[DigitalNetSampler.PlaneDirectionNumberCount];

        DigitalNetSampler.BuildPlaneDirectionNumbers(destination: directions);

        return directions;
    }

    /// <summary>One emission's result — exactly one of <see cref="Text"/>/<see cref="Numeric"/> is set, matching the
    /// firing <see cref="StateGenerator.Source"/>.</summary>
    /// <param name="Text">The space-joined Markov emission, or <see langword="null"/> for a numeric source.</param>
    /// <param name="Numeric">The raw numeric draw, or <see langword="null"/> for a Markov source.</param>
    /// <param name="Advances">How many raw words this emission consumed, including rejected words: the cursor delta.</param>
    /// <param name="Masks">The site's updated drawn masks, or <see langword="null"/> when nothing drawn (a source under
    /// <see cref="GeneratorMode.WithReplacement"/>, and every source that cannot exhaust). A Markov source carries one
    /// mask per context, by declaration ordinal; a weighted numeric source carries exactly one.</param>
    public readonly record struct FireResult(string? Text, long? Numeric, long Advances, IReadOnlyList<ClosedBitset256>? Masks);

    // What a source's declaration determines once: each context's entry set expanded into units, a weighted source's
    // entry set expanded into units, and the context key → ordinal map. Built once per StateGenerator instance and
    // held weakly beside it, so a site drawn every tick pays the table build once rather than per emission. A unit is
    // one draw of one entry: entry i contributes Multiplicity units, each carrying the entry's weight and ordinal,
    // and a drawn mask holds one bit per unit. The full table samples a unit ordinal, so a table over the same
    // weights in the same order picks the same unit whatever the entries carry. A drawn-down pool (an exhausting
    // mode mid-pass) is the site's membership, not the source's, and is rebuilt allocation-free in stack storage for
    // each emission.
    private sealed class CompiledSource {
        public CompiledSource(StateGenerator generator) {
            var contexts = (generator.Contexts ?? []);

            Ordinals = new Dictionary<CellName, int>(capacity: contexts.Count);
            Contexts = new EntrySet?[contexts.Count];

            for (var index = 0; (index < contexts.Count); index++) {
                Ordinals.TryAdd(
                    key: contexts[index].Key,
                    value: index
                );

                var alternatives = (contexts[index].Alternatives ?? []);
                var weights = new ulong[alternatives.Count];
                var counts = new int[alternatives.Count];

                for (var alternative = 0; (alternative < weights.Length); alternative++) {
                    weights[alternative] = alternatives[alternative].Weight;
                    counts[alternative] = (alternatives[alternative].Multiplicity ?? 1);
                }

                Contexts[index] = EntrySet.TryBuild(
                    counts: counts,
                    weights: weights
                );
            }

            var outcomes = (generator.Weighted ?? []);
            var outcomeWeights = new ulong[outcomes.Count];
            var outcomeCounts = new int[outcomes.Count];

            for (var index = 0; (index < outcomeWeights.Length); index++) {
                outcomeWeights[index] = outcomes[index].Weight;
                outcomeCounts[index] = (outcomes[index].Multiplicity ?? 1);
            }

            Weighted = EntrySet.TryBuild(
                counts: outcomeCounts,
                weights: outcomeWeights
            );

            if (TryResolveOrbit(
                generator: generator,
                nodes: out var orbitNodes,
                reason: out _
            )) {
                var orbitWeights = new ulong[orbitNodes.Length];
                var orbitCounts = new int[orbitNodes.Length];

                Array.Fill(
                    array: orbitWeights,
                    value: 1UL
                );
                Array.Fill(
                    array: orbitCounts,
                    value: 1
                );
                OrbitNodes = orbitNodes;
                Orbit = EntrySet.TryBuild(
                    counts: orbitCounts,
                    weights: orbitWeights
                );
            } else {
                OrbitNodes = [];
                Orbit = null;
            }
        }

        public EntrySet?[] Contexts { get; }
        public ref Pcg32Extended ExtendedGenerator => ref m_extendedGenerator;
        public EntrySet? Orbit { get; }
        public int[] OrbitNodes { get; }
        public Dictionary<CellName, int> Ordinals { get; }
        public EntrySet? Weighted { get; }

        // The extended-generator per-tick cache: the last built Pcg32Extended, beside the (seed ladder, skip, cursor)
        // it was built for. A use whose seed/stream/skip/cursor all match draws from the same instance in place — no
        // rebuild, no allocation; anything else (a reload, an undo, a checkpoint restore, or a different site sharing
        // this declared source) rebuilds once. m_extendedValid alone gates matching, since a default Pcg32Extended
        // (an unallocated table) is never itself a valid cache entry.
        private Pcg32Extended m_extendedGenerator;
        private DrawSeed m_extendedSeed;
        private long m_extendedSkip;
        private bool m_extendedValid;

        // The cache proves its own position: the generator's base state must equal the state a fresh generator
        // seeks to for the site's recorded cursor. A pass that consumed fewer or more draws than the cursor moved (a
        // refused walk, a pass that drew nothing) simply stops matching and rebuilds, so no separate cursor
        // bookkeeping can drift from the generator it describes.
        public bool MatchesExtended(DrawSeed seed, long skip, ulong expectedBaseState) =>
            (m_extendedValid &&
            (m_extendedSeed == seed) &&
            (m_extendedSkip == skip) &&
            (m_extendedGenerator.State == expectedBaseState));
        public void SetExtended(DrawSeed seed, long skip, Pcg32Extended generator) {
            m_extendedGenerator = generator;
            m_extendedValid = true;
            m_extendedSeed = seed;
            m_extendedSkip = skip;
        }
    }
    private sealed class EntrySet {
        private EntrySet(int[] unitEntries, ulong[] unitWeights, UInt128[] cumulativeWeights, UInt128 totalWeight, AliasTable<int>? full, long unitCount) {
            UnitEntries = unitEntries;
            UnitWeights = unitWeights;
            CumulativeWeights = cumulativeWeights;
            TotalWeight = totalWeight;
            Full = full;
            UnitCount = unitCount;
        }

        // The alias table over every unit, or null when no unit weighs anything — the validator refuses that shape,
        // and the firing arm refuses it by name again rather than trusting it only ever sees validated documents.
        public AliasTable<int>? Full { get; }
        // Prefix sums of unit weights for inverse-CDF selection under LowDiscrepancy / Stratified modes: each unit k
        // occupies the contiguous interval [C_{k-1}/W, C_k/W) on [0, 1), preserving 1D stratification without splitting
        // weights the way an alias table does.
        public UInt128[] CumulativeWeights { get; }
        public UInt128 TotalWeight { get; }
        // Kept separately from the arrays so an invalid, over-capacity declaration can be represented and refused
        // without first attempting an attacker-sized allocation. Validated documents never take this path.
        public long UnitCount { get; }
        // The entry ordinal each unit resolves to.
        public int[] UnitEntries { get; }
        // Each unit's weight — its entry's weight.
        public ulong[] UnitWeights { get; }

        public int PickByFraction(uint fraction) {
            if (TotalWeight == UInt128.Zero) {
                return -1;
            }

            // Exact floor((fraction / 2^32) * TotalWeight) without floating point: multiply the high and low 64-bit
            // halves of TotalWeight by fraction and shift right 32 bits.
            var high = (ulong)(TotalWeight >> 64);
            var low = (ulong)TotalWeight;
            var lowProd = ((UInt128)low * fraction);
            var highProd = ((UInt128)high * fraction);
            var target = ((highProd << 32) + (lowProd >> 32));
            var unit = PartitionPoint.Of<UInt128, UInt128>(
                isBefore: static (threshold, cumulative) => (cumulative <= threshold),
                span: CumulativeWeights,
                state: target
            );

            if (unit >= UnitEntries.Length) {
                unit = (UnitEntries.Length - 1);
            }

            return UnitEntries[unit];
        }

        public static EntrySet? TryBuild(int[] counts, ulong[] weights) {
            if (weights.Length == 0) { return null; }

            var units = 0L;

            for (var index = 0; (index < counts.Length); index++) {
                units += Math.Max(
                    val1: 1,
                    val2: counts[index]
                );
            }

            if (units > GeneratorCapacity.MaxEntriesPerSet) {
                return new EntrySet(
                    cumulativeWeights: [],
                    full: null,
                    totalWeight: UInt128.Zero,
                    unitCount: units,
                    unitEntries: [],
                    unitWeights: []
                );
            }

            var unitEntries = new int[((int)units)];
            var unitWeights = new ulong[((int)units)];
            var cumulativeWeights = new UInt128[((int)units)];
            var entries = new (int Element, ulong Weight)[((int)units)];
            var totalWeight = UInt128.Zero;
            var any = false;
            var unit = 0;

            for (var index = 0; (index < counts.Length); index++) {
                for (var copy = Math.Max(
                    val1: 1,
                    val2: counts[index]
                ); (copy > 0); copy--) {
                    unitEntries[unit] = index;
                    unitWeights[unit] = weights[index];
                    totalWeight += weights[index];
                    cumulativeWeights[unit] = totalWeight;
                    entries[unit] = (unit, weights[index]);
                    unit++;
                }

                any |= (weights[index] != 0UL);
            }

            return new EntrySet(
                cumulativeWeights: cumulativeWeights,
                unitEntries: unitEntries,
                unitWeights: unitWeights,
                totalWeight: totalWeight,
                full: (any
                ? WeightedSampler.Create<int>(entries: entries)
                : null),
                unitCount: units
            );
        }
    }

    private static CompiledSource Compiled(StateGenerator generator) =>
        CompiledValue.GetValue(
            key: generator,
            derive: static (StateGenerator source) => new CompiledSource(generator: source)
        );
    // One draw from a unit set under a mode: the full table when nothing is drawn (or the mode never exhausts), else
    // a table over the undrawn units. An exhausted mask refuses under WithoutReplacement and clears under
    // RestartOnExhaustion, in the same emission. The draw reports the advances it consumed (two, plus the words of an
    // exact wide draw on the rare threshold word), which the cursor adds; a refusal consumes none. On success the
    // picked unit's bit is set in `mask` (exhausting modes only) and the unit's ENTRY ordinal is returned; -1 with
    // `reason` set otherwise.
    private static int DrawEntry<TGenerator>(GeneratorMode mode, EntrySet? set, ref ClosedBitset256 mask, ref TGenerator rng, string what, out int advances, out string reason) where TGenerator : struct, IDrawGenerator {
        advances = 0;
        reason = string.Empty;

        if (set?.UnitCount > GeneratorCapacity.MaxEntriesPerSet) {
            reason = $"{what} holds {set.UnitCount} units, more than the {GeneratorCapacity.MaxEntriesPerSet} a drawn mask can hold";

            return -1;
        }

        if (
            (set is null) ||
            (set.Full is null)
        ) {
            reason = $"{what} declares no non-zero weight — nothing can be picked";

            return -1;
        }

        if (mode == GeneratorMode.WithReplacement) {
            return set.UnitEntries[set.Full.Sample(
                advances: out advances,
                generator: ref rng
            )];
        }

        var units = set.UnitEntries.Length;

        int picked;

        if (mask.IsEmpty) {
            picked = set.Full.Sample(
                advances: out advances,
                generator: ref rng
            );
        } else {
            Span<int> elements = stackalloc int[GeneratorCapacity.MaxEntriesPerSet];
            Span<ulong> weights = stackalloc ulong[GeneratorCapacity.MaxEntriesPerSet];
            var pooled = 0;
            var anyWeight = false;

            for (var unit = 0; (unit < units); unit++) {
                if (!mask.Contains(index: unit)) {
                    elements[pooled] = unit;
                    weights[pooled++] = set.UnitWeights[unit];
                    anyWeight |= (set.UnitWeights[unit] != 0UL);
                }
            }

            if (
                (pooled == 0) ||
                !anyWeight
            ) {
                // The mask is drawn out (or only weightless units remain). What happens next is authored, never
                // inferred.
                if (mode == GeneratorMode.WithoutReplacement) {
                    reason = ((pooled == 0)
                        ? $"{what} is drawn out ({units} units, mode withoutReplacement) — declare mode restartOnExhaustion to draw again from the full set"
                        : $"{what} has only zero-weight units left undrawn (mode withoutReplacement) — declare mode restartOnExhaustion or give every entry weight"
                    );

                    return -1;
                }

                mask = default;
                picked = set.Full.Sample(
                    advances: out advances,
                    generator: ref rng
                );
            } else {
                picked = elements[WeightedSampler.SampleOnce(
                    advances: out advances,
                    generator: ref rng,
                    weights: weights[..pooled]
                )];
            }
        }

        mask = mask.Add(index: picked);

        return set.UnitEntries[picked];
    }
    // One numeric sample of a non-Markov source at the generator's current position, threading the one mask a
    // weighted source draws through. The single draw TryFire answers and every cell of a TryFireBatch fill share
    // this body, single and batch draws thread the same raw position.
    private static bool TryDrawNumeric<TGenerator>(StateGenerator generator, CellKind targetKind, ref TGenerator rng, ref ClosedBitset256 mask, out long value, out long advances, out string reason) where TGenerator : struct, IDrawGenerator {
        advances = 0;
        switch (generator.Source) {
            case GeneratorSource.UniformRange: {
                    var words = new DrawGeneratorWords<TGenerator>(generator: rng);
                    var drawn = BoundedRandomSampling.TrySampleRange(
                        maxAttempts: GeneratorCapacity.MaxBoundedAttempts,
                        maximum: unchecked((uint)(generator.RangeMax!.Value - generator.RangeMin!.Value)),
                        minimum: 0U,
                        reason: out reason,
                        source: ref words,
                        value: out var offset,
                        word: out _,
                        words: out var consumed
                    );

                    rng = words.Generator;
                    advances = consumed;
                    value = (drawn
                        ? (generator.RangeMin.Value + offset)
                        : 0L
                    );
                    return drawn;
                }
            case GeneratorSource.WeightedNumeric: {
                    var picked = DrawEntry(
                        advances: out var drawnAdvances,
                        mask: ref mask,
                        mode: generator.Mode,
                        reason: out reason,
                        rng: ref rng,
                        set: Compiled(generator: generator).Weighted,
                        what: "weighted"
                    );

                    advances = drawnAdvances;
                    value = ((picked < 0)
                        ? 0L
                        : generator.Weighted![picked].Value
                    );

                    return (picked >= 0);
                }
            case GeneratorSource.StreamDraw:
                advances = 1;
                value = unchecked((long)rng.NextUInt32());
                reason = string.Empty;

                return true;
            case GeneratorSource.SymmetryOrbit: {
                    var compiled = Compiled(generator: generator);
                    var picked = DrawEntry(
                        advances: out var drawnAdvances,
                        mask: ref mask,
                        mode: generator.Mode,
                        reason: out reason,
                        rng: ref rng,
                        set: compiled.Orbit,
                        what: "orbit"
                    );

                    advances = drawnAdvances;
                    // A node lands in the site's displayed unit — the phase convention a cycle trait reads — so a
                    // fixed site stores node.0 rather than node raw bits.
                    value = ((picked < 0)
                        ? 0L
                        : EncodeNode(
                            node: compiled.OrbitNodes[picked],
                            targetKind: targetKind
                        )
                    );

                    return (picked >= 0);
                }
            case GeneratorSource.UniformPlane: {
                    var words = new DrawGeneratorWords<TGenerator>(generator: rng);
                    var rangeSpan = unchecked((uint)(generator.RangeMax!.Value - generator.RangeMin!.Value));

                    if (!BoundedRandomSampling.TrySampleRange(
                        maxAttempts: GeneratorCapacity.MaxBoundedAttempts,
                        maximum: rangeSpan,
                        minimum: 0U,
                        reason: out reason,
                        source: ref words,
                        value: out var offsetX,
                        word: out _,
                        words: out var consumedX
                    )) {
                        rng = words.Generator;
                        value = 0L;
                        return false;
                    }
                    if (!BoundedRandomSampling.TrySampleRange(
                        maxAttempts: GeneratorCapacity.MaxBoundedAttempts,
                        maximum: rangeSpan,
                        minimum: 0U,
                        reason: out reason,
                        source: ref words,
                        value: out var offsetY,
                        word: out _,
                        words: out var consumedY
                    )) {
                        rng = words.Generator;
                        value = 0L;
                        return false;
                    }

                    rng = words.Generator;
                    advances = (((long)consumedX) + ((long)consumedY));

                    var x = (generator.RangeMin.Value + offsetX);
                    var y = (generator.RangeMin.Value + offsetY);

                    if (!ExpressionArithmetic.TryPair(pair: out value, x: x, y: y)) {
                        reason = $"uniformPlane point ({x}, {y}) exceeds the paired-coordinate range ±{ExpressionArithmetic.MaxPairComponent}";
                        return false;
                    }

                    reason = string.Empty;
                    return true;
                }
            default:
                value = 0L;
                reason = $"unrecognized generator source '{generator.Source}'";

                return false;
        }
    }
    // Maps a UQ0.32 fraction uniformly onto [rangeMin, rangeMax] in exact 128-bit integer arithmetic.
    private static long MapFractionToRange(uint fraction, long rangeMin, long rangeMax) {
        var span = (unchecked((ulong)(rangeMax - rangeMin)) + 1UL);
        var offset = (ulong)(((UInt128)fraction * span) >> 32);

        return (rangeMin + ((long)offset));
    }
    // Derives the per-site salt, digital shift and additive recurrence offset from the site's DrawSeed.
    private static (uint Salt, (uint X, uint Y) Scramble, ulong Offset) DeriveSpreadSeed(DrawSeed seed) {
        var salt = PackedIntPair.FoldXor(value: InvertibleBitMix.Mix64(value: (seed.State ^ seed.Stream)));
        var scramble = DigitalNetSampler.DeriveScramble(key: salt);
        var offset = InvertibleBitMix.Mix64(value: (seed.State ^ (seed.Stream + 1UL)));

        return (salt, scramble, offset);
    }
    private static uint SampleSpread1D(GeneratorMode mode, DrawSeed seed, ulong position) {
        var (salt, scramble, offset) = DeriveSpreadSeed(seed: seed);

        return ((mode == GeneratorMode.LowDiscrepancy)
            ? LowDiscrepancy.R1(index: unchecked(offset + position)).Value
            : DigitalNetSampler.Sample(
                directionNumbers: PlaneDirectionNumbers.AsSpan(start: 0, length: DigitalNetSampler.DirectionNumberCount),
                index: DigitalNetSampler.ShuffleIndex(index: unchecked((uint)position), salt: salt),
                scramble: scramble.X
            )
        );
    }
    private static (uint X, uint Y) SampleSpread2D(GeneratorMode mode, DrawSeed seed, ulong position) {
        var (salt, scramble, offset) = DeriveSpreadSeed(seed: seed);

        if (mode == GeneratorMode.LowDiscrepancy) {
            var (x, y) = LowDiscrepancy.R2(index: unchecked(offset + position));

            return (x.Value, y.Value);
        }

        return DigitalNetSampler.SamplePlane(
            directionNumbers: PlaneDirectionNumbers,
            index: DigitalNetSampler.ShuffleIndex(index: unchecked((uint)position), salt: salt),
            scramble: scramble
        );
    }
    private static bool TryDrawSpread(StateGenerator generator, CellKind targetKind, DrawSeed seed, ulong position, out long value, out string reason) {
        reason = string.Empty;

        switch (generator.Source) {
            case GeneratorSource.UniformRange: {
                    var u = SampleSpread1D(mode: generator.Mode, position: position, seed: seed);

                    value = MapFractionToRange(fraction: u, rangeMax: generator.RangeMax!.Value, rangeMin: generator.RangeMin!.Value);
                    return true;
                }
            case GeneratorSource.UniformPlane: {
                    var (ux, uy) = SampleSpread2D(mode: generator.Mode, position: position, seed: seed);
                    var x = MapFractionToRange(fraction: ux, rangeMax: generator.RangeMax!.Value, rangeMin: generator.RangeMin!.Value);
                    var y = MapFractionToRange(fraction: uy, rangeMax: generator.RangeMax!.Value, rangeMin: generator.RangeMin!.Value);

                    if (!ExpressionArithmetic.TryPair(pair: out value, x: x, y: y)) {
                        reason = $"uniformPlane point ({x}, {y}) exceeds the paired-coordinate range ±{ExpressionArithmetic.MaxPairComponent}";
                        return false;
                    }

                    return true;
                }
            case GeneratorSource.WeightedNumeric: {
                    var set = Compiled(generator: generator).Weighted;

                    if (set?.UnitCount > GeneratorCapacity.MaxEntriesPerSet) {
                        value = 0L;
                        reason = $"weighted holds {set.UnitCount} units, more than {GeneratorCapacity.MaxEntriesPerSet}";
                        return false;
                    }

                    var u = SampleSpread1D(mode: generator.Mode, position: position, seed: seed);
                    var picked = (set?.PickByFraction(fraction: u) ?? -1);

                    if (picked < 0) {
                        value = 0L;
                        reason = "weighted declares no non-zero weight — nothing can be picked";
                        return false;
                    }

                    value = generator.Weighted![picked].Value;
                    return true;
                }
            case GeneratorSource.StreamDraw:
                value = SampleSpread1D(mode: generator.Mode, position: position, seed: seed);
                return true;
            case GeneratorSource.SymmetryOrbit: {
                    var compiled = Compiled(generator: generator);

                    if (compiled.Orbit is null || (compiled.OrbitNodes.Length == 0)) {
                        value = 0L;
                        reason = "orbit declares no nodes to draw from";
                        return false;
                    }

                    var u = SampleSpread1D(mode: generator.Mode, position: position, seed: seed);
                    var picked = compiled.Orbit.PickByFraction(fraction: u);

                    value = EncodeNode(node: compiled.OrbitNodes[picked], targetKind: targetKind);
                    return true;
                }
            default:
                value = 0L;
                reason = $"source={StateSpelling.GeneratorSource(source: generator.Source)} does not support mode={generator.Mode}";
                return false;
        }
    }
    /// <summary>Fills <paramref name="order"/> with a permutation of <c>0..order.Length-1</c> ordered by a seeded
    /// low-discrepancy (<see cref="LowDiscrepancy.R1"/>) or stratified (<see cref="StratifiedShuffle"/> +
    /// <see cref="DigitalNetSampler"/>) key sequence: contiguous blocks of the source order are spread evenly across
    /// the permuted output.</summary>
    public static void FillSpreadOrder(GeneratorMode mode, DrawSeed seed, ulong shuffleIndex, Span<int> order) {
        var count = order.Length;

        if (count <= 0) {
            return;
        }

        for (var position = 0; (position < count); position++) {
            order[position] = position;
        }
        if (count < 2) {
            return;
        }

        var (siteSalt, _, offset) = DeriveSpreadSeed(seed: seed);
        var keys = new ulong[count];

        if (mode == GeneratorMode.LowDiscrepancy) {
            var phase = unchecked(offset + InvertibleBitMix.Mix64(value: shuffleIndex));

            for (var position = 0; (position < count); position++) {
                // Pack the 32-bit R1 fraction in the high word and original index in the low word for total order.
                keys[position] = PackedIntPair.Pack(
                    high: LowDiscrepancy.R1(index: unchecked(phase + ((ulong)position))).Value,
                    low: ((uint)position)
                );
            }
        } else {
            var shuffleSalt = PackedIntPair.FoldXor(value: InvertibleBitMix.Mix64(value: ((((ulong)siteSalt) << 32) ^ shuffleIndex)));
            var scramble = DigitalNetSampler.DeriveScramble(key: shuffleSalt);
            var dim0 = PlaneDirectionNumbers.AsSpan(start: 0, length: DigitalNetSampler.DirectionNumberCount);

            for (var position = 0; (position < count); position++) {
                var permuted = StratifiedShuffle.Permute(index: ((uint)position), seed: shuffleSalt);
                var key = DigitalNetSampler.Sample(directionNumbers: dim0, index: permuted, scramble: scramble.X);

                keys[position] = PackedIntPair.Pack(high: key, low: ((uint)position));
            }
        }

        MemoryExtensions.Sort(items: order, keys: keys.AsSpan());
    }
    private static bool TryFireMarkov<TGenerator>(StateGenerator generator, long cursor, ref TGenerator rng, IReadOnlyList<ClosedBitset256>? masks, out FireResult result, out string reason) where TGenerator : struct, IDrawGenerator {
        var contexts = generator.Contexts!;
        var compiled = Compiled(generator: generator);
        var tokens = new List<string>(capacity: generator.Bound);
        var length = 0;
        var context = generator.Start!.Value;
        var samples = 0L;
        var working = new ClosedBitset256[contexts.Count];
        var drawn = false;

        for (var index = 0; (index < working.Length); index++) {
            working[index] = (((masks is not null) && (index < masks.Count))
                ? masks[index]
                : default
            );
        }

        while (true) {
            if (!compiled.Ordinals.TryGetValue(
                key: context,
                value: out var ordinal
            )) {
                result = default;
                reason = $"source has no context declared for '{context}'";

                return false;
            }

            var alternatives = (contexts[ordinal].Alternatives ?? []);

            // A TERMINAL context is one declaring no alternatives — a context with nothing to say ends the walk.
            if (alternatives.Count == 0) {
                break;
            }

            if (tokens.Count >= generator.Bound) {
                result = default;
                reason = $"source reached its emission bound of {generator.Bound} without terminating — refusing rather than truncating";

                return false;
            }

            var mask = working[ordinal];
            var picked = DrawEntry(
                advances: out var drawnAdvances,
                mask: ref mask,
                mode: generator.Mode,
                reason: out reason,
                rng: ref rng,
                set: compiled.Contexts[ordinal],
                what: $"context '{context}'"
            );

            if (picked < 0) {
                result = default;

                return false;
            }

            if (drawnAdvances > ((long.MaxValue - cursor) - samples)) {
                result = default;
                reason = "draw cursor would overflow";

                return false;
            }

            samples += drawnAdvances;

            if (generator.Mode != GeneratorMode.WithReplacement) {
                working[ordinal] = mask;
                drawn = true;
            }

            var token = alternatives[picked].Token;
            length += token.Length + (tokens.Count == 0 ? 0 : 1);
            if (length > StateCapacity.MaxTextValueLength) {
                result = default;
                reason = $"emission length {length} exceeds the {StateCapacity.MaxTextValueLength}-unit text bound";
                return false;
            }
            tokens.Add(item: token);
            context = alternatives[picked].Next;
        }

        result = new FireResult(
            Text: string.Join(
                separator: ' ',
                values: tokens
            ),
            Numeric: null,
            Advances: samples,
            Masks: (drawn
            ? working
            : null)
        );
        reason = string.Empty;

        return true;
    }
    // Leaves the site's cached extended generator positioned at (skip + cursor): reused in place when its base state
    // already equals the state a fresh seek lands on, rebuilt (one table allocation) otherwise — a reload, an undo, a
    // checkpoint restore, a refused draw that left the generator mid-sequence, or another site sharing the source.
    private static bool TryPositionExtended(CompiledSource compiled, StateGenerator generator, DrawSeed seed, long skip, long cursor, out string reason) {
        var advances = (((ulong)skip) + ((ulong)cursor));
        var expected = Pcg32XshRr.Create(
            state: seed.State,
            stream: seed.Stream
        );

        expected.Advance(count: advances);

        if (compiled.MatchesExtended(
            seed: seed,
            skip: skip,
            expectedBaseState: expected.State
        )) {
            reason = string.Empty;

            return true;
        }

        if (!TryBuildExtendedTable(
            generator: generator,
            reason: out reason,
            seed: seed,
            skip: skip,
            table: out var table
        )) {
            return false;
        }

        var fresh = Pcg32Extended.CreateWithTable(
            state: seed.State,
            stream: seed.Stream,
            table: table
        );

        fresh.Advance(count: advances);
        compiled.SetExtended(
            generator: fresh,
            seed: seed,
            skip: skip
        );

        return true;
    }
    // Named rather than Enum.IsDefined, which reads a type cache the runtime holds only weakly and allocates it again
    // after every collection, on a check every firing makes.
    private static bool IsDefinedMode(GeneratorMode mode) => (mode is (GeneratorMode.WithReplacement or GeneratorMode.WithoutReplacement or GeneratorMode.RestartOnExhaustion or GeneratorMode.LowDiscrepancy or GeneratorMode.Stratified));
    private static bool TryRunBatch(StateGenerator generator, CellKind targetKind, DrawSeed seed, long cursor, IReadOnlyList<ClosedBitset256>? masks, Span<long> values, int sampleCount, bool writeValues, out IReadOnlyList<ClosedBitset256>? masksAfter, out long advances, out string reason, long skip = 0L, PrivateDrawSample? secret = null) {
        masksAfter = null;
        advances = 0;
        if (sampleCount < 0) { reason = $"sample count {sampleCount} is negative"; return false; }
        if (!DrawStream.TryOpen(generator, targetKind, seed, cursor, masks, out var draws, out reason, skip: skip, secret: secret)) { return false; }
        for (var sample = 0; (sample < sampleCount); sample++) {
            if (!draws.TryNext(reason: out reason, value: out var value)) { return false; }
            if (writeValues) { values[sample] = value; }
        }
        advances = draws.Advances;
        masksAfter = draws.MasksAfter;
        reason = string.Empty;
        return true;
    }
    // One depth-first descent of a Markov source's reachable graph, from `ordinal` with `tokens` already emitted:
    // appends every distinct emission the subtree can produce to `found`, or returns the reason the subtree's
    // language cannot be enumerated. `onPath` carries the contexts already open on this descent, so a walk that can
    // re-enter one is reported as the unbounded language it is rather than explored forever; `budget` bounds the
    // path count, which a diamond-shaped graph grows faster than the distinct emissions do.
    private static string? WalkEmissions(IReadOnlyList<GeneratorContext> contexts, IReadOnlyDictionary<CellName, int> ordinals, int ordinal, List<string> tokens, bool[] onPath, List<string> found, int bound, int ceiling, ref int budget) {
        var alternatives = ((contexts[ordinal]?.Alternatives) ?? []);

        if (alternatives.Count == 0) {
            var emission = string.Join(
                separator: ' ',
                values: tokens
            );

            if (found.Contains(item: emission)) {
                return null;
            }

            if (found.Count >= ceiling) {
                return $"source emits more than {ceiling} distinct values";
            }

            found.Add(item: emission);

            return null;
        }

        if (tokens.Count >= bound) {
            return $"source reaches its emission bound of {bound} without terminating";
        }

        onPath[ordinal] = true;

        for (var index = 0; (index < alternatives.Count); index++) {
            if (alternatives[index] is not { } alternative) {
                continue;
            }

            if (budget <= 0) {
                onPath[ordinal] = false;

                return "source walks more distinct paths than this proof admits";
            }

            budget--;

            if (!ordinals.TryGetValue(
                key: alternative.Next,
                value: out var next
            )) {
                onPath[ordinal] = false;

                return $"source moves to context '{alternative.Next}', which it does not declare";
            }

            if (onPath[next]) {
                onPath[ordinal] = false;

                return $"source can re-enter context '{alternative.Next}', so its emissions are unbounded";
            }

            tokens.Add(item: alternative.Token);

            var refusal = WalkEmissions(
                bound: bound,
                budget: ref budget,
                ceiling: ceiling,
                contexts: contexts,
                found: found,
                onPath: onPath,
                ordinal: next,
                ordinals: ordinals,
                tokens: tokens
            );

            tokens.RemoveAt(index: (tokens.Count - 1));

            if (refusal is not null) {
                onPath[ordinal] = false;

                return refusal;
            }
        }

        onPath[ordinal] = false;

        return null;
    }

    /// <summary>Folds the seed ladder's four rungs into one <c>Pcg32XshRr</c> starting state — see this type's remarks
    /// for the ladder and why each rung is length-delimited. Allocation-free.</summary>
    /// <param name="documentSeed">The document's own reroll lever — the one authored value that moves every site at once.</param>
    /// <param name="instanceIdentity">The running instance's own identity.</param>
    /// <param name="site">The site descriptor.</param>
    /// <returns>The <c>Pcg32XshRr.Create</c> <c>state</c> argument.</returns>
    public static ulong ComputeSeedState(ulong documentSeed, string instanceIdentity, string site) => ComputeSiteSeed(
        instance: FoldInstance(
            documentSeed: documentSeed,
            instanceIdentity: instanceIdentity
        ),
        site: site
    );
    /// <summary>Returns a site's seed-ladder fold and stream id together — the pair every draw of the site seeks
    /// from.</summary>
    /// <param name="documentSeed">The document's own reroll lever.</param>
    /// <param name="instanceIdentity">The running instance's own identity.</param>
    /// <param name="site">The site descriptor.</param>
    /// <returns>The site's seed.</returns>
    public static DrawSeed ComputeDrawSeed(ulong documentSeed, string instanceIdentity, string site) => new(
        State: ComputeSeedState(
            documentSeed: documentSeed,
            instanceIdentity: instanceIdentity,
            site: site
        ),
        Stream: ComputeStreamId(site: site)
    );

    // The ladder's first three rungs, which every site of one running instance shares, folded once so a host that
    // seeds many sites folds the instance identity once rather than once per site.
    internal static ProbeHash FoldInstance(ulong documentSeed, string instanceIdentity) {
        ArgumentNullException.ThrowIfNull(argument: instanceIdentity);

        var hash = ProbeHash.Create();

        hash.Add(value: EngineConstant);
        hash.Add(value: documentSeed);
        // Each variable-width rung is framed by its 64-bit length; character folding is the shared Maths kernel.
        hash.Add(value: ((ulong)instanceIdentity.Length));
        hash.Add(values: instanceIdentity.AsSpan());

        return hash;
    }
    // The ladder's last rung over the instance's own fold; the fold is a value, so every site continues from the
    // same three rungs.
    internal static ulong ComputeSiteSeed(ProbeHash instance, string site) {
        ArgumentNullException.ThrowIfNull(argument: site);

        instance.Add(value: ((ulong)site.Length));
        instance.Add(values: site.AsSpan());

        return instance.Value;
    }

    /// <summary>Derives a site's <c>Pcg32XshRr</c> stream id from its descriptor alone, masked small — see this
    /// type's remarks.</summary>
    /// <param name="site">The site descriptor.</param>
    /// <returns>The stream id.</returns>
    public static ulong ComputeStreamId(string site) {
        ArgumentNullException.ThrowIfNull(argument: site);

        var hash = ProbeHash.Create();

        hash.Add(value: ((ulong)site.Length));
        hash.Add(values: site.AsSpan());

        return hash.Value & SiteStreamIdMask;
    }
    /// <summary>Encodes a lattice node as a site of <paramref name="targetKind"/> stores it: the node itself on an
    /// int site, the node as a whole fixed value on a fixed site.</summary>
    /// <param name="node">The node index.</param>
    /// <param name="targetKind">The site's declared kind.</param>
    /// <returns>The raw cell value.</returns>
    public static long EncodeNode(int node, CellKind targetKind) =>
        ((targetKind == CellKind.Fixed)
            ? (((long)node) << FixedQ4816.FractionBitCount)
            : node
        );
    /// <summary>Returns the drawn masks a site persists after an emission: the emission's own when it drew, the
    /// site's previous masks when a drawing source drew nothing this time, and none at all for a source that never
    /// exhausts — so a site re-authored to a non-drawing source sheds the masks its old source left behind.</summary>
    /// <param name="generator">The site's resolved source.</param>
    /// <param name="fired">The emission's drawn masks, or <see langword="null"/>.</param>
    /// <param name="previous">The site's persisted masks before the emission.</param>
    /// <returns>The masks to persist.</returns>
    public static IReadOnlyList<ClosedBitset256>? MasksAfter(StateGenerator generator, IReadOnlyList<ClosedBitset256>? fired, IReadOnlyList<ClosedBitset256>? previous) {
        ArgumentNullException.ThrowIfNull(argument: generator);

        return ((StateGenerator.Exhausts(source: generator.Source) && StateGenerator.IsExhausting(mode: generator.Mode))
            ? (fired ?? previous)
            : null
        );
    }
    /// <summary>Advances a numeric generator through <paramref name="sampleCount"/> consecutive samples without
    /// materializing their values. This is the compose-side half of a whole-field redraw: it computes the pass's
    /// final mask while the apply side later emits the same pass directly into the live field.</summary>
    /// <param name="generator">The resolved source; a text source is refused.</param>
    /// <param name="targetKind">The cells' declared kind.</param>
    /// <param name="seed">The site’s seed and stream id.</param>
    /// <param name="cursor">The site's current raw-word position.</param>
    /// <param name="masks">The site's current drawn masks.</param>
    /// <param name="secret">Optional authority key for an integer raw-stream batch.</param>
    /// <param name="sampleCount">How many samples to consume.</param>
    /// <param name="advances">The raw-word cursor delta, valid on success.</param>
    /// <param name="masksAfter">The drawn masks after the pass, or <see langword="null"/> when the source never exhausts.</param>
    /// <param name="reason">Why the pass was refused, on failure.</param>
    /// <returns><see langword="true"/> when all samples were consumed.</returns>
    public static bool TryAdvanceBatch(StateGenerator generator, CellKind targetKind, DrawSeed seed, long cursor, IReadOnlyList<ClosedBitset256>? masks, int sampleCount, out IReadOnlyList<ClosedBitset256>? masksAfter, out long advances, out string reason, PrivateDrawSample? secret = null) => TryRunBatch(
        generator: generator,
        targetKind: targetKind,
        seed: seed,
        cursor: cursor,
        masks: masks,
        values: Span<long>.Empty,
        sampleCount: sampleCount,
        writeValues: false,
        masksAfter: out masksAfter,
                advances: out advances,
        reason: out reason,
        secret: secret
    );
    /// <summary>Compiles an authored <see cref="GeneratorExtended"/> facet to a full <c>k</c>-word extension table —
    /// the fully-authored <see cref="GeneratorExtended.Table"/> verbatim, or a self-seeded table with its first
    /// <see cref="GeneratorExtended.Script"/>'s words overwritten so the site's first samples come out to the script,
    /// in order (see <see cref="GeneratorExtended"/>'s remarks). O(k), run only when a rebuild is needed — the
    /// per-tick cache (<see cref="CompiledSource"/>) never calls this on a cursor that matches its last build.</summary>
    /// <param name="generator">The source; its <see cref="StateGenerator.Extended"/> facet must be set.</param>
    /// <param name="seed">The site’s seed and stream id.</param>
    /// <param name="skip">The site's authored seek — the script governs the draws at <c>skip, skip + 1, …</c>, not
    /// unconditionally at <c>0, 1, …</c>.</param>
    /// <param name="table">The compiled table, on success.</param>
    /// <param name="reason">Why the facet was refused, on failure.</param>
    /// <returns><see langword="true"/> when the facet compiled to a table.</returns>
    public static bool TryBuildExtendedTable(StateGenerator generator, DrawSeed seed, long skip, out uint[] table, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: generator);

        table = [];

        if (generator.Extended is not { } extended) {
            reason = "generator declares no extended facet";

            return false;
        }

        if (!TryCheckExtendedShape(
            generator: generator,
            reason: out reason
        )) {
            return false;
        }

        if (extended.Table is { } authored) {
            table = [.. authored];
            reason = string.Empty;

            return true;
        }

        var script = extended.Script!;
        var k = extended.K;
        // Words past the script are the self-seeded table's own.
        var selfSeeded = Pcg32Extended.Create(
            k: k,
            state: seed.State,
            stream: seed.Stream
        );

        table = selfSeeded.Extension.ToArray();

        // A fresh (zero-offset) probe — the same base position CreateWithTable's own generator will start from — so
        // the index each of the first script.Count draws selects, and the base's own raw contribution to that draw,
        // are exactly what the real generator will see.
        var probe = Pcg32XshRr.Create(
            state: seed.State,
            stream: seed.Stream
        );

        probe.Advance(count: unchecked((ulong)skip));

        var indexMask = ((ulong)(k - 1));

        for (var index = 0; (index < script.Count); index++) {
            var tableIndex = ((int)(probe.State & indexMask));
            var baseDraw = probe.NextUInt32();

            _ = TryComputeScriptedRaw(
                generator: generator,
                scripted: script[index],
                wantedRaw: out var wantedRaw,
                reason: out _
            );

            table[tableIndex] = unchecked(wantedRaw ^ baseDraw);
        }

        reason = string.Empty;

        return true;
    }
    /// <summary>Checks whether a numeric source can complete one batch from its current drawn masks without
    /// executing it. Only <see cref="GeneratorMode.WithoutReplacement"/> can run out mid-batch; other modes
    /// either never exhaust or restart in the same sample.</summary>
    /// <param name="generator">The resolved source.</param>
    /// <param name="masks">The site's current drawn masks.</param>
    /// <param name="sampleCount">The required batch length.</param>
    /// <param name="reason">Why the source cannot supply the batch.</param>
    /// <returns><see langword="true"/> when batch execution cannot exhaust the source.</returns>
    public static bool TryCheckBatchCapacity(StateGenerator generator, IReadOnlyList<ClosedBitset256>? masks, long sampleCount, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: generator);

        reason = string.Empty;

        if (
            (sampleCount <= 0L) ||
            (generator.Source is not (GeneratorSource.WeightedNumeric or GeneratorSource.SymmetryOrbit)) ||
            (generator.Mode != GeneratorMode.WithoutReplacement)
        ) {
            return true;
        }

        var mask = ((masks is { Count: > 0 })
            ? masks[0]
            : default(ClosedBitset256)
        );
        var unit = 0;
        var available = 0L;

        if (generator.Source == GeneratorSource.SymmetryOrbit) {
            // Every orbit unit weighs one, so the undrawn count is the orbit length less the drawn bits; an
            // unresolvable orbit is the source-shape validator's refusal, not this one's.
            if (!TryResolveOrbit(
                generator: generator,
                nodes: out var orbitNodes,
                reason: out _
            )) {
                return true;
            }

            for (; (unit < orbitNodes.Length); unit++) {
                if (!mask.Contains(index: unit)) {
                    available++;
                }
            }
        } else {
            var outcomes = (generator.Weighted ?? []);
            var units = 0L;

            foreach (var outcome in outcomes) {
                if (outcome is not null) {
                    units += Math.Max(
                        val1: 1,
                        val2: (outcome.Multiplicity ?? 1)
                    );
                }
            }

            // The source-shape validator owns this earlier error. Stop here rather than attempting to enumerate an
            // invalid oversized mask or emitting a misleading second batch-capacity diagnosis.
            if (units > GeneratorCapacity.MaxEntriesPerSet) {
                return true;
            }

            foreach (var outcome in outcomes) {
                if (outcome is null) {
                    continue;
                }

                for (var copy = Math.Max(
                    val1: 1,
                    val2: (outcome.Multiplicity ?? 1)
                ); (copy > 0); copy--) {
                    if (
                        (outcome.Weight != 0UL) &&
                        (!mask.Contains(index: unit))
                    ) {
                        available++;
                    }

                    unit++;
                }
            }
        }

        if (available >= sampleCount) {
            return true;
        }

        reason = $"can supply only {available} positive-weight undrawn unit{((available == 1L)
            ? string.Empty
            : "s")} in mode=withoutReplacement, but the lattice pass requires {sampleCount} samples";

        return false;
    }
    /// <summary>Checks a source's authored <see cref="StateGenerator.Extended"/> facet shape — the one door both the
    /// document validator and the runtime table build share, so the two can never disagree about which sources admit
    /// a script or how long a table must be.</summary>
    /// <param name="generator">The source.</param>
    /// <param name="reason">Why the facet was refused, in the author's own vocabulary, or empty when it holds or the
    /// source declares no extended facet.</param>
    /// <returns><see langword="true"/> when the facet's shape holds (or the source carries none).</returns>
    public static bool TryCheckExtendedShape(StateGenerator generator, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: generator);

        if (generator.Extended is not { } extended) {
            reason = string.Empty;

            return true;
        }
        if (StateGenerator.IsSpread(mode: generator.Mode)) {
            reason = $"extended cannot be combined with mode={generator.Mode} — extended tables govern PCG streams, while {generator.Mode} samples a deterministic sequence directly";

            return false;
        }

        var k = extended.K;

        if (
            (k < GeneratorCapacity.MinExtendedTableSize) ||
            (k > GeneratorCapacity.MaxExtendedTableSize) ||
            ((k & (k - 1)) != 0)
        ) {
            reason = $"extended.k {k} must be a power of two in {GeneratorCapacity.MinExtendedTableSize}..{GeneratorCapacity.MaxExtendedTableSize}";

            return false;
        }

        if ((extended.Table is null) == (extended.Script is null)) {
            reason = ((extended.Table is null)
                ? "extended declares neither 'table' nor 'script' — an extended site authors one or the other"
                : "extended declares both 'table' and 'script' — an extended site authors one or the other, never both"
            );

            return false;
        }

        if (extended.Table is { } table) {
            if (table.Count != k) {
                reason = $"extended.table holds {table.Count} words, not k={k}";

                return false;
            }

            reason = string.Empty;

            return true;
        }

        var script = extended.Script!;

        if (script.Count > k) {
            reason = $"extended.script holds {script.Count} values, more than k={k}";

            return false;
        }

        if (generator.Source is not (GeneratorSource.StreamDraw or GeneratorSource.UniformRange)) {
            reason = $"extended.script names source={StateSpelling.GeneratorSource(source: generator.Source)} — only streamDraw and uniformRange sample in one accepted raw word with no drawn-mask state, so a wanted output maps back to a single raw draw; markov, weightedNumeric and symmetryOrbit draw through an alias table whose selection depends on the site's own drawn masks, so no script maps back to one";

            return false;
        }

        for (var index = 0; (index < script.Count); index++) {
            if (!TryComputeScriptedRaw(
                generator: generator,
                scripted: script[index],
                wantedRaw: out _,
                reason: out var scriptedReason
            )) {
                reason = $"extended.script[{index}] {scriptedReason}";

                return false;
            }
        }

        reason = string.Empty;

        return true;
    }
    /// <summary>Returns the one source-to-site kind rule, asked by every door that can reach a draw: document validation, a
    /// rule's <c>generate</c> effect at rule-compile time, the boot resolver, and the live mutation. Stated once
    /// because four readings of it is how they drift.</summary>
    /// <param name="source">The source shape.</param>
    /// <param name="targetKind">The site's declared cell kind.</param>
    /// <param name="reason">Why the pairing was refused, in the author's own vocabulary, or empty when it holds.</param>
    /// <returns><see langword="true"/> when <paramref name="source"/> may write a <paramref name="targetKind"/> site.</returns>
    public static bool TryCheckTargetKind(GeneratorSource source, CellKind targetKind, out string reason) {
        if (WritesText(source: source)) {
            if (targetKind == CellKind.Text) {
                reason = string.Empty;

                return true;
            }

            reason = $"source={StateSpelling.GeneratorSource(source: source)} writes text, but the site is kind={StateSpelling.Kind(kind: targetKind)}";

            return false;
        }

        if (source == GeneratorSource.UniformPlane) {
            if (targetKind == CellKind.Int) {
                reason = string.Empty;

                return true;
            }

            reason = $"source={StateSpelling.GeneratorSource(source: source)} writes a paired Int coordinate, but the site is kind={StateSpelling.Kind(kind: targetKind)}";

            return false;
        }

        if (targetKind is CellKind.Int or CellKind.Fixed) {
            reason = string.Empty;

            return true;
        }

        reason = $"source={StateSpelling.GeneratorSource(source: source)} writes a numeric value, but the site is kind={StateSpelling.Kind(kind: targetKind)}";

        return false;
    }
    /// <summary>Maps one scripted value, authored in <paramref name="generator"/>'s own output space, to the raw
    /// 32-bit draw that produces it — the inverse of <see cref="TryDrawNumeric{TGenerator}"/>'s own mapping for the
    /// two sources a script admits.</summary>
    /// <param name="generator">The source; must be <see cref="GeneratorSource.StreamDraw"/> or
    /// <see cref="GeneratorSource.UniformRange"/>.</param>
    /// <param name="scripted">The wanted value, in the source's own output space.</param>
    /// <param name="wantedRaw">The least raw draw the source's sampling maps onto <paramref name="scripted"/>, on
    /// success.</param>
    /// <param name="reason">Why the value could not be mapped, on failure.</param>
    /// <returns><see langword="true"/> when the value maps to a raw draw.</returns>
    public static bool TryComputeScriptedRaw(StateGenerator generator, long scripted, out uint wantedRaw, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: generator);

        switch (generator.Source) {
            case GeneratorSource.StreamDraw:
                if (
                    (scripted < 0L) ||
                    (scripted > uint.MaxValue)
                ) {
                    wantedRaw = 0U;
                    reason = $"value {scripted} is outside source=streamDraw's raw band 0..{uint.MaxValue}";

                    return false;
                }

                wantedRaw = unchecked((uint)scripted);
                reason = string.Empty;

                return true;
            case GeneratorSource.UniformRange: {
                    var min = generator.RangeMin!.Value;
                    var max = generator.RangeMax!.Value;

                    if (
                        (scripted < min) ||
                        (scripted > max)
                    ) {
                        wantedRaw = 0U;
                        reason = $"value {scripted} is outside source=uniformRange's declared range {min}..{max}";

                        return false;
                    }

                    var span = unchecked((uint)(max - min));
                    var n = (((ulong)span) + 1UL);
                    var offset = unchecked((ulong)(scripted - min));
                    // Choose the least raw x in this bucket whose low product is outside the rejection window.
                    // x*n >= offset*2^32 + threshold. Every bucket has an accepted preimage, including offset zero.
                    var threshold = ((1UL << 32) % n);
                    var numerator = ((offset << 32) + threshold);

                    wantedRaw = unchecked((uint)numerator.CeilingDivide(divisor: n));
                    reason = string.Empty;

                    return true;
                }
            default:
                wantedRaw = 0U;
                reason = $"source={StateSpelling.GeneratorSource(source: generator.Source)} cannot carry a script";

                return false;
        }
    }
    /// <summary>Returns every distinct text emission <paramref name="generator"/> can produce, independent of seed,
    /// instance identity, cursor and drawn masks.</summary>
    /// <remarks>Weight is not read: an alternative the source declares is an outcome this walk reports, the same
    /// reading a numeric site's domain narrowing takes of a zero-weight outcome. The enumeration is exact for a
    /// source whose reachable graph is acyclic and inside <paramref name="ceiling"/>; anything else refuses by name
    /// rather than reporting a truncated set a caller could mistake for the whole language.</remarks>
    /// <param name="generator">The resolved source, which must write text.</param>
    /// <param name="ceiling">The most distinct emissions this walk may report before refusing by name.</param>
    /// <param name="emissions">Every distinct emission, in walk order, on success.</param>
    /// <param name="reason">Why the language cannot be enumerated, on failure.</param>
    /// <returns><see langword="true"/> when the whole language was enumerated.</returns>
    public static bool TryEnumerateEmissions(StateGenerator generator, int ceiling, out string[] emissions, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: generator);

        emissions = [];

        if (!WritesText(source: generator.Source)) {
            reason = $"source={StateSpelling.GeneratorSource(source: generator.Source)} writes no text";

            return false;
        }

        var contexts = (generator.Contexts ?? []);
        var ordinals = new Dictionary<CellName, int>(capacity: contexts.Count);

        for (var index = 0; (index < contexts.Count); index++) {
            if (contexts[index] is { } context) {
                ordinals[context.Key] = index;
            }
        }

        if (
            (generator.Start is not { } start) ||
            !ordinals.TryGetValue(
            key: start,
            value: out var startOrdinal
        )
        ) {
            reason = "source declares no start context to walk from";

            return false;
        }

        var found = new List<string>(capacity: Math.Min(
            val1: ceiling,
            val2: GeneratorCapacity.MaxAlternativesPerContext
        ));
        var budget = (ceiling * GeneratorCapacity.MaxAlternativesPerContext);
        var refusal = WalkEmissions(
            bound: generator.Bound,
            budget: ref budget,
            ceiling: ceiling,
            contexts: contexts,
            found: found,
            onPath: new bool[contexts.Count],
            ordinal: startOrdinal,
            ordinals: ordinals,
            tokens: new List<string>(capacity: generator.Bound)
        );

        if (refusal is not null) {
            reason = refusal;

            return false;
        }

        emissions = [.. found];
        reason = string.Empty;

        return true;
    }
    /// <summary>Returns every distinct numeric value <paramref name="generator"/> can produce, independent of seed,
    /// instance identity, cursor and drawn masks.</summary>
    /// <remarks>Weight is not read, for the reason <see cref="TryEnumerateEmissions"/> states.
    /// <see cref="GeneratorSource.StreamDraw"/> spans the whole raw 32-bit band and is refused by name: a consuming
    /// field cannot be proven over it, and a bounded source is what an author writes instead.</remarks>
    /// <param name="generator">The resolved source, which must write numbers.</param>
    /// <param name="targetKind">The site's declared cell kind, which fixes an orbit node's encoding.</param>
    /// <param name="ceiling">The most distinct values this enumeration may report before refusing by name.</param>
    /// <param name="outcomes">Every distinct value, ascending, on success.</param>
    /// <param name="reason">Why the outcome set cannot be enumerated, on failure.</param>
    /// <returns><see langword="true"/> when the whole outcome set was enumerated.</returns>
    public static bool TryEnumerateOutcomes(StateGenerator generator, CellKind targetKind, int ceiling, out long[] outcomes, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: generator);

        outcomes = [];

        var values = new SortedSet<long>();

        switch (generator.Source) {
            case GeneratorSource.UniformRange:
                if (
                    (generator.RangeMin is not { } rangeMin) ||
                    (generator.RangeMax is not { } rangeMax) ||
                    (rangeMin > rangeMax)
                ) {
                    reason = "source declares no closed range to enumerate";

                    return false;
                }

                if (((rangeMax - rangeMin) + 1L) > ceiling) {
                    reason = $"source draws {rangeMin}..{rangeMax}, more than the {ceiling} distinct values this proof admits";

                    return false;
                }

                for (var value = rangeMin; (value <= rangeMax); value++) {
                    _ = values.Add(item: value);
                }

                break;
            case GeneratorSource.WeightedNumeric:
                if (generator.Weighted is not { Count: > 0 } weighted) {
                    reason = "source declares no weighted outcome to enumerate";

                    return false;
                }

                foreach (var outcome in weighted) {
                    if (outcome is null) {
                        reason = "source declares a missing weighted outcome";

                        return false;
                    }

                    _ = values.Add(item: outcome.Value);
                }

                break;
            case GeneratorSource.SymmetryOrbit:
                if (!TryResolveOrbit(
                    generator: generator,
                    nodes: out var nodes,
                    reason: out reason
                )) {
                    return false;
                }

                foreach (var node in nodes) {
                    _ = values.Add(item: EncodeNode(
                        node: node,
                        targetKind: targetKind
                    ));
                }

                break;
            default:
                reason = $"source={StateSpelling.GeneratorSource(source: generator.Source)} spans a band no consuming field can be proven over";

                return false;
        }

        if (values.Count > ceiling) {
            reason = $"source draws {values.Count} distinct values, more than the {ceiling} this proof admits";

            return false;
        }

        outcomes = [.. values];
        reason = string.Empty;

        return true;
    }
    /// <summary>Fires one emission of <paramref name="generator"/> at a site already seeked to
    /// <paramref name="cursor"/>.</summary>
    /// <param name="generator">The resolved source.</param>
    /// <param name="targetKind">The site's declared cell kind; a mismatch refuses by name before any draw runs.</param>
    /// <param name="seed">The site’s seed and stream id.</param>
    /// <param name="cursor">The site's current raw-word position.</param>
    /// <param name="masks">The site's current per-context drawn masks (may be empty).</param>
    /// <param name="result">The emission, on success.</param>
    /// <param name="reason">Why the emission was refused, on failure.</param>
    /// <returns><see langword="true"/> on a successful emission.</returns>
    /// <param name="secret">Optional authority secret; admitted only for integer streamDraw sources.</param>
    /// <param name="skip">The site's authored seek (see <see cref="Draw.Skip"/>); a rebuild advances by
    /// <c>(skip + cursor)</c> raw advances rather than <c>cursor</c> alone. Never applied to a secret draw.</param>
    public static bool TryFire(StateGenerator generator, CellKind targetKind, DrawSeed seed, long cursor, IReadOnlyList<ClosedBitset256>? masks, out FireResult result, out string reason, PrivateDrawSample? secret = null, long skip = 0L) {
        ArgumentNullException.ThrowIfNull(argument: generator);

        result = default;

        if (!WritesText(source: generator.Source)) {
            if (!DrawStream.TryOpen(generator, targetKind, seed, cursor, masks, out var draws, out reason, secret, skip) ||
                !draws.TryNext(reason: out reason, value: out var value)) { return false; }
            result = new FireResult(null, value, draws.Advances, draws.MasksAfter);
            return true;
        }
        if (!TryCheckFire(
            cursor: cursor,
            generator: generator,
            reason: out reason,
            secret: secret,
            skip: skip,
            targetKind: targetKind
        )) {
            return false;
        }

        if (generator.Extended is not null) {
            var compiled = Compiled(generator: generator);

            if (!TryPositionExtended(
                compiled: compiled,
                cursor: cursor,
                generator: generator,
                reason: out reason,
                seed: seed,
                skip: skip
            )) {
                return false;
            }

            return TryFireMarkov(
                cursor: cursor,
                generator: generator,
                masks: masks,
                reason: out reason,
                result: out result,
                rng: ref compiled.ExtendedGenerator
            );
        }

        var rng = Pcg32XshRr.Create(
            state: seed.State,
            stream: seed.Stream
        );

        // The seek: one jump to the site's recorded position. The cursor already counts raw words.
        rng.Advance(count: (((ulong)skip) + ((ulong)cursor)));

        return TryFireMarkov(
            cursor: cursor,
            generator: generator,
            masks: masks,
            reason: out reason,
            result: out result,
            rng: ref rng
        );
    }
    /// <summary>Fills <paramref name="values"/> with consecutive samples of a numeric <paramref name="generator"/> at
    /// a site already seeked to <paramref name="cursor"/> — the per-cell fill a lattice row's <c>draw</c> paint takes.
    /// Cell <c>k</c> receives exactly the sample successive <see cref="TryFire"/> calls with their reported advances would draw, with a
    /// weighted source's mask threaded from cell to cell, so one pass over a field is one run of the site's stream.</summary>
    /// <param name="generator">The resolved source; a text source is refused.</param>
    /// <param name="targetKind">The cells' declared kind; a mismatch refuses by name before any draw runs.</param>
    /// <param name="seed">The site’s seed and stream id.</param>
    /// <param name="cursor">The site's current raw-word position.</param>
    /// <param name="masks">The site's current drawn masks (may be empty).</param>
    /// <param name="secret">Optional authority key for an integer raw-stream batch.</param>
    /// <param name="values">Receives one raw sample per cell; its length is the result count, independent of raw advances.</param>
    /// <param name="advances">The raw-word cursor delta, valid on success.</param>
    /// <param name="masksAfter">The site's drawn masks after the fill, or <see langword="null"/> when the source never exhausts.</param>
    /// <param name="reason">Why the fill was refused, on failure.</param>
    /// <param name="skip">The site's authored seek (see <see cref="Draw.Skip"/>); a rebuild advances by
    /// <c>(skip + cursor)</c> raw advances rather than <c>cursor</c> alone.</param>
    /// <returns><see langword="true"/> when every cell was filled.</returns>
    public static bool TryFireBatch(StateGenerator generator, CellKind targetKind, DrawSeed seed, long cursor, IReadOnlyList<ClosedBitset256>? masks, Span<long> values, out IReadOnlyList<ClosedBitset256>? masksAfter, out long advances, out string reason, long skip = 0L, PrivateDrawSample? secret = null) => TryRunBatch(
        generator: generator,
        targetKind: targetKind,
        seed: seed,
        cursor: cursor,
        masks: masks,
        values: values,
        sampleCount: values.Length,
        writeValues: true,
        masksAfter: out masksAfter,
                advances: out advances,
        reason: out reason,
        skip: skip,
        secret: secret
    );
    /// <summary>Resolves the units of a <see cref="GeneratorSource.SymmetryOrbit"/> source: the nodes of its ring
    /// in cycle order, or the orbit of its node under its word in step order.</summary>
    /// <param name="generator">The source.</param>
    /// <param name="nodes">The orbit's nodes, on success; empty otherwise.</param>
    /// <param name="reason">Why the orbit could not be resolved, in the author's vocabulary, or empty on success.</param>
    /// <returns><see langword="true"/> when the source is an orbit source whose fields name one orbit.</returns>
    public static bool TryResolveOrbit(StateGenerator generator, out int[] nodes, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: generator);

        nodes = [];

        if (generator.Source != GeneratorSource.SymmetryOrbit) {
            reason = $"source={StateSpelling.GeneratorSource(source: generator.Source)} draws no symmetry orbit";

            return false;
        }

        if ((generator.Ring is null) == (generator.Node is null)) {
            reason = ((generator.Ring is null)
                ? "declares neither 'ring' nor 'node' — an orbit source names a ring 0..7 or a node 0..239 whose orbit is the units"
                : "declares both 'ring' and 'node' — an orbit source names one or the other"
            );

            return false;
        }

        if (generator.Ring is { } ring) {
            if (generator.Word is not null) {
                reason = "declares 'word' beside 'ring' — a ring is the orbit under the lattice's own cycle; author 'node' with 'word' for another generator's orbit";

                return false;
            }

            if (
                (ring < 0) ||
                (ring >= SymmetryLattice.RingCount)
            ) {
                reason = $"ring {ring} is not a symmetry-lattice ring 0..{(SymmetryLattice.RingCount - 1)}";

                return false;
            }

            nodes = new int[SymmetryLattice.RingSize];

            for (var position = 0; (position < nodes.Length); position++) {
                nodes[position] = SymmetryLattice.RingNode(
                    position: position,
                    ring: ring
                );
            }

            reason = string.Empty;

            return true;
        }

        var seed = generator.Node!.Value;

        if (
            (seed < 0) ||
            (seed >= SymmetryLattice.NodeCount)
        ) {
            reason = $"node {seed} is not a symmetry-lattice node 0..{(SymmetryLattice.NodeCount - 1)}";

            return false;
        }

        var cycle = new StateCycle(Word: generator.Word);

        if (!cycle.TryResolveGenerator(
            generator: out var word,
            reason: out var wordReason
        )) {
            reason = wordReason;

            return false;
        }

        nodes = new int[word.OrbitLength(node: seed)];

        for (var step = 0; (step < nodes.Length); step++) {
            nodes[step] = word.Apply(
                node: seed,
                steps: step
            );
        }

        reason = string.Empty;

        return true;
    }
    /// <summary>Resolves the source a site's facet draws from — the named row of the document's <c>generators</c>
    /// section, or the facet's own inline source. The one resolution both validation and every firing door share, so
    /// "which source is this site's" is never answered twice.</summary>
    /// <param name="generators">The document's declared sources.</param>
    /// <param name="draw">The site's facet.</param>
    /// <param name="generator">The resolved source, on success.</param>
    /// <param name="reason">Why resolution was refused, on failure.</param>
    /// <returns><see langword="true"/> when the facet resolves to exactly one source.</returns>
    public static bool TryResolveSource(IReadOnlyList<GeneratorRow>? generators, Draw draw, out StateGenerator generator, out string reason) {
        ArgumentNullException.ThrowIfNull(argument: draw);

        return TryResolveSource(generators, draw.Source, draw.Generator, out generator, out reason);
    }

    /// <summary>Resolves a site for execution and verifies its declared sampler has the required credential.</summary>
    public static bool TryResolveExecutableSource(IReadOnlyList<GeneratorRow>? generators, Draw draw, PrivateDrawAuthority? authority, out PrivateDrawSample? sample, out StateGenerator generator, out string reason) {
        ArgumentNullException.ThrowIfNull(draw);
        sample = draw.Secret?.Open(authority);
        if (draw.PrivateStream != (sample is not null)) {
            generator = null!;
            reason = "the declared draw sampler and its provisioned key do not agree";
            return false;
        }
        return TryResolveSource(generators, draw, out generator, out reason);
    }

    /// <summary>Resolves the source of a draw from its declaration alone.</summary>
    public static bool TryResolveSource(IReadOnlyList<GeneratorRow>? generators, StateDrawDeclaration draw, out StateGenerator generator, out string reason) {
        ArgumentNullException.ThrowIfNull(draw);
        return TryResolveSource(generators, draw.Source, draw.Generator, out generator, out reason);
    }

    private static bool TryResolveSource(IReadOnlyList<GeneratorRow>? generators, CellName? source, StateGenerator? inlineSource,
        out StateGenerator generator, out string reason) {
        generator = null!;

        if ((source is null) == (inlineSource is null)) {
            reason = ((source is null)
                ? "declares neither 'source' nor 'generator' — a draw names a declared source or inlines one"
                : "declares both 'source' and 'generator' — a draw names a declared source or inlines one, never both"
            );

            return false;
        }

        if (inlineSource is { } inline) {
            generator = inline;
            reason = string.Empty;

            return true;
        }

        foreach (var row in (generators ?? [])) {
            if (row.Name == source!.Value) {
                generator = row.Generator;
                reason = string.Empty;

                return true;
            }
        }

        reason = $"names no declared generator '{source}' — add it to the document's 'generators' section or inline the source at the site";

        return false;
    }
    /// <summary>Determines whether one emission of <paramref name="source"/> is text rather than a numeric value — the single
    /// fact behind the source/site kind rule (see <see cref="TryCheckTargetKind"/>).</summary>
    /// <param name="source">The source shape.</param>
    /// <returns><see langword="true"/> for <see cref="GeneratorSource.Markov"/>.</returns>
    public static bool WritesText(GeneratorSource source) => (source == GeneratorSource.Markov);
}
