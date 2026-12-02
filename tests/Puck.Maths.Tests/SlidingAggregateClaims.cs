namespace Puck.Maths.Tests;

/// <summary>Claims over <see cref="SlidingAggregate{TMonoid, TValue, TAggregate}"/>: after every push and pop of a seeded
/// sequence, the window's summary equals a fold of the values it holds taken in plain age order, for each shipped monoid
/// and for monoids whose operands do not commute.</summary>
internal static class SlidingAggregateClaims {
    private const int Operations = 400;
    private const int Trials = 60;

    /// <summary>Concatenation: associative, not commutative. Its Combine is the plain left-then-right append.</summary>
    private readonly struct ConcatMonoid : IAggregateMonoid<int, string> {
        public static string Empty => string.Empty;
        public static string Combine(string left, string right) => (left + right);
        public static string Unit(int value) => $"[{value}]";
    }
    /// <summary>Concatenation with its operands swapped: it appends the earlier run after the later, so it builds the
    /// values in another order than the age-ordered fold.</summary>
    private readonly struct SwappedConcatMonoid : IAggregateMonoid<int, string> {
        public static string Empty => string.Empty;
        public static string Combine(string left, string right) => (right + left);
        public static string Unit(int value) => $"[{value}]";
    }
    /// <summary>One affine map x to a*x + b modulo a prime; composing two maps is associative and not commutative.</summary>
    private readonly record struct Affine(long Scale, long Offset);
    private readonly struct AffineMonoid : IAggregateMonoid<int, Affine> {
        public const long Prime = 1_000_003L;

        public static Affine Empty => new(Scale: 1L, Offset: 0L);
        // Apply the earlier map, then the later: later(earlier(x)) = r.a * (l.a * x + l.b) + r.b.
        public static Affine Combine(Affine left, Affine right) => new(
            Scale: ((right.Scale * left.Scale) % Prime),
            Offset: (((right.Scale * left.Offset) + right.Offset) % Prime)
        );
        public static Affine Unit(int value) => new(Scale: (2L + (value % 7)), Offset: value);
    }

    public static string? WindowVsNaive() {
        var random = new Random(Seed: 20261202);

        if (!Throws<ArgumentOutOfRangeException>(action: () => new SlidingAggregate<MinMonoid<long>, long, long>(capacity: 0))) { return "a zero capacity is not refused"; }
        if (!Throws<ArgumentOutOfRangeException>(action: () => new SlidingAggregate<MinMonoid<long>, long, long>(capacity: -3))) { return "a negative capacity is not refused"; }

        for (var trial = 0; (trial < Trials); trial++) {
            var capacity = (((trial % 5) == 0) ? 1 : (1 + random.Next(maxValue: 40)));
            var seed = random.Next();

            if (Drive<MinMonoid<long>, long, long>(capacity: capacity, seed: seed, draw: Draw, oracle: static held => ((held.Count == 0) ? long.MaxValue : held.Min())) is { } min) { return $"minimum, trial {trial}, capacity {capacity}: {min}"; }
            if (Drive<MaxMonoid<long>, long, long>(capacity: capacity, seed: seed, draw: Draw, oracle: static held => ((held.Count == 0) ? long.MinValue : held.Max())) is { } max) { return $"maximum, trial {trial}, capacity {capacity}: {max}"; }
            if (Drive<MinMaxMonoid<long>, long, MinMax<long>>(capacity: capacity, seed: seed, draw: Draw, oracle: static held => ((held.Count == 0) ? MinMax<long>.Empty : new MinMax<long>(Minimum: held.Min(), Maximum: held.Max()))) is { } pair) { return $"minimum and maximum, trial {trial}, capacity {capacity}: {pair}"; }
            if (Drive<SumMonoid<long>, long, long>(capacity: capacity, seed: seed, draw: Draw, oracle: static held => held.Sum()) is { } sum) { return $"sum, trial {trial}, capacity {capacity}: {sum}"; }
            if (Drive<MaxMonoid<int>, int, int>(capacity: capacity, seed: seed, draw: static source => (int)Draw(source: source), oracle: static held => ((held.Count == 0) ? int.MinValue : held.Max())) is { } wide) { return $"maximum of ints, trial {trial}, capacity {capacity}: {wide}"; }

            // Whole numbers keep a double sum exact, so the summary equals the plain fold regardless of grouping.
            if (Drive<SampleSummaryMonoid, double, SampleSummary>(capacity: capacity, seed: seed, draw: static source => (double)Draw(source: source), oracle: Summarize) is { } summary) { return $"summary, trial {trial}, capacity {capacity}: {summary}"; }
            if (Drive<SampleSummaryMonoid<long>, long, SampleSummary<long>>(capacity: capacity, seed: seed, draw: Draw, oracle: SummarizeLong) is { } longSummary) { return $"long summary, trial {trial}, capacity {capacity}: {longSummary}"; }
            if (DriveTimestamped(capacity: capacity, seed: seed) is { } timed) { return $"timestamped, trial {trial}, capacity {capacity}: {timed}"; }
        }

        return null;

        static long Draw(Random source) => source.NextInt64(minValue: -1000L, maxValue: 1000L);
    }
    public static string? NonCommutativeKeepsOrder() {
        var random = new Random(Seed: 20261203);

        for (var trial = 0; (trial < Trials); trial++) {
            var capacity = (((trial % 6) == 0) ? 1 : (2 + random.Next(maxValue: 30)));
            var seed = random.Next();

            if (Drive<ConcatMonoid, int, string>(capacity: capacity, seed: seed, draw: static source => source.Next(maxValue: 100), oracle: Concatenate) is { } concat) { return $"concatenation, trial {trial}, capacity {capacity}: {concat}"; }
            if (Drive<AffineMonoid, int, Affine>(capacity: capacity, seed: seed, draw: static source => source.Next(maxValue: 100), oracle: ComposeAffine) is { } affine) { return $"affine composition, trial {trial}, capacity {capacity}: {affine}"; }
        }

        return null;
    }
    public static string? SwappedOperandsDiffer() {
        var random = new Random(Seed: 20261204);
        var caught = 0;

        for (var trial = 0; (trial < Trials); trial++) {
            var capacity = (3 + random.Next(maxValue: 30));

            // The same check that holds for the plain concatenation must fail for the swapped one, whatever the window's shape.
            if (Drive<SwappedConcatMonoid, int, string>(capacity: capacity, seed: random.Next(), draw: static source => source.Next(maxValue: 100), oracle: Concatenate) is not null) {
                caught++;
            }
        }

        return ((caught == Trials) ? null : $"only {caught} of {Trials} windows with swapped operands differed from the age-ordered fold");
    }

    // Drives a window and a plain list with one seeded sequence of pushes, evicting pushes and pops, comparing the window's
    // summary to the oracle's fold of the list (oldest first) after every step.
    private static string? Drive<TMonoid, TValue, TAggregate>(int capacity, int seed, Func<Random, TValue> draw, Func<IReadOnlyList<TValue>, TAggregate> oracle)
        where TMonoid : struct, IAggregateMonoid<TValue, TAggregate> {
        var random = new Random(Seed: seed);
        var window = new SlidingAggregate<TMonoid, TValue, TAggregate>(capacity: capacity);
        var held = new List<TValue>();
        var comparer = EqualityComparer<TAggregate>.Default;

        if (window.Capacity != capacity) { return $"Capacity reads {window.Capacity}"; }
        if (!comparer.Equals(x: window.Aggregate, y: oracle(held))) { return $"an empty window reads {window.Aggregate}, not {oracle(held)}"; }

        for (var step = 0; (step < Operations); step++) {
            // The mix shifts through the run: pop-heavy stretches empty the window, push-heavy ones keep it full.
            var pushing = (random.Next(maxValue: 100) < (((step / 50) % 2) == 0 ? 65 : 35));
            var kind = random.Next(maxValue: 4);
            string operation;

            if (pushing && (kind == 0)) {
                var value = draw(random);
                var accepted = window.TryPush(value: value);

                operation = $"TryPush({value})";
                if (accepted != (held.Count < capacity)) { return $"step {step} {operation} answered {accepted} with {held.Count} held"; }
                if (accepted) { held.Add(item: value); }
            } else if (pushing) {
                var value = draw(random);

                operation = $"Push({value})";
                window.Push(value: value);
                if (held.Count == capacity) { held.RemoveAt(index: 0); }
                held.Add(item: value);
            } else {
                var popped = window.TryPop();

                operation = "TryPop()";
                if (popped != (held.Count > 0)) { return $"step {step} {operation} answered {popped} with {held.Count} held"; }
                if (popped) { held.RemoveAt(index: 0); }
            }
            if (window.Count != held.Count) { return $"step {step} {operation} left {window.Count} held, not {held.Count}"; }
            if (!comparer.Equals(x: window.Aggregate, y: oracle(held))) { return $"step {step} {operation} left {window.Aggregate}, not {oracle(held)} over {held.Count} values"; }
            if (step == (Operations / 2)) {
                window.Clear();
                held.Clear();
                if (!comparer.Equals(x: window.Aggregate, y: oracle(held)) || (window.Count != 0)) { return $"Clear left {window.Count} values reading {window.Aggregate}"; }
            }
        }

        return null;
    }
    private static string Concatenate(IReadOnlyList<int> held) => string.Concat(values: held.Select(selector: static value => $"[{value}]"));
    private static SampleSummary Summarize(IReadOnlyList<double> held) {
        if (held.Count == 0) {
            return SampleSummaryMonoid.Empty;
        }

        return new SampleSummary(Count: held.Count, Maximum: held.Max(), Minimum: held.Min(), Sum: held.Sum());
    }
    private static SampleSummary<long> SummarizeLong(IReadOnlyList<long> held) {
        if (held.Count == 0) {
            return SampleSummaryMonoid<long>.Empty;
        }

        return new SampleSummary<long>(Count: held.Count, Maximum: held.Max(), Minimum: held.Min(), Sum: held.Sum());
    }
    private readonly struct TestStore<T>(T[] items) : ISlidingAggregateStore<T> {
        public int Capacity => items.Length;
        public T Read(int index) => items[index];
        public void Write(int index, T value) => items[index] = value;
    }
    private static string? DriveTimestamped(int capacity, int seed) {
        var random = new Random(Seed: seed ^ 0x5A5A5A5A);
        var items = new TimestampedAggregate<SampleSummary<long>>[capacity];
        var store = new TestStore<TimestampedAggregate<SampleSummary<long>>>(items: items);
        var front = 0;
        var back = 0;
        var backAgg = TimestampedMonoid<SampleSummaryMonoid<long>, long, SampleSummary<long>>.Empty;
        var held = new List<(long Tick, long Value)>();
        var tick = 0L;

        for (var step = 0; (step < 120); step++) {
            tick += random.Next(maxValue: 5);
            if ((random.Next(maxValue: 100) < 70)) {
                var val = random.NextInt64(minValue: -500L, maxValue: 500L);

                SlidingAggregate.Push<TimestampedMonoid<SampleSummaryMonoid<long>, long, SampleSummary<long>>, (long, long), TimestampedAggregate<SampleSummary<long>>, TestStore<TimestampedAggregate<SampleSummary<long>>>>(
                    back: ref back,
                    backAggregate: ref backAgg,
                    front: ref front,
                    store: ref store,
                    value: (tick, val)
                );
                if (held.Count == capacity) { held.RemoveAt(index: 0); }
                held.Add(item: (tick, val));
            } else {
                var popped = SlidingAggregate.TryPop<TimestampedMonoid<SampleSummaryMonoid<long>, long, SampleSummary<long>>, (long, long), TimestampedAggregate<SampleSummary<long>>, TestStore<TimestampedAggregate<SampleSummary<long>>>>(
                    back: ref back,
                    backAggregate: ref backAgg,
                    front: ref front,
                    store: ref store
                );
                if (popped != (held.Count > 0)) { return $"step {step} TryPop mismatch"; }
                if (popped) { held.RemoveAt(index: 0); }
            }

            // Probe multiple cutoff ticks (all live, partial front, partial back, all expired).
            for (var probe = 0; (probe < 5); probe++) {
                var cutoff = (tick - random.Next(minValue: -2, maxValue: 40));
                var got = SlidingAggregate.AggregateSince<SampleSummaryMonoid<long>, long, SampleSummary<long>, TestStore<TimestampedAggregate<SampleSummary<long>>>>(
                    back: back,
                    backAggregate: backAgg,
                    front: front,
                    liveCount: out var liveCount,
                    minTickInclusive: cutoff,
                    store: ref store
                );
                var expectedValues = held.Where(predicate: entry => (entry.Tick >= cutoff)).ToList();

                if (liveCount != expectedValues.Count) { return $"step {step} cutoff {cutoff}: liveCount {liveCount} != {expectedValues.Count}"; }
                if (got.HasValue != (expectedValues.Count > 0)) { return $"step {step} cutoff {cutoff}: HasValue {got.HasValue} != {(expectedValues.Count > 0)}"; }
                if (expectedValues.Count > 0) {
                    if (got.OldestTick != expectedValues[0].Tick) { return $"step {step} cutoff {cutoff}: OldestTick {got.OldestTick} != {expectedValues[0].Tick}"; }
                    var expectedSummary = SummarizeLong(held: expectedValues.Select(selector: static entry => entry.Value).ToList());
                    if (got.Value != expectedSummary) { return $"step {step} cutoff {cutoff}: summary {got.Value} != {expectedSummary}"; }
                }
            }
        }

        return null;
    }
    private static Affine ComposeAffine(IReadOnlyList<int> held) {
        // Apply the maps in age order to a probe point and keep the map's coefficients by evaluating at 0 and 1: the oracle
        // never calls the monoid's Combine.
        var atZero = 0L;
        var atOne = 1L;

        foreach (var value in held) {
            var scale = (2L + (value % 7));

            atZero = (((scale * atZero) + value) % AffineMonoid.Prime);
            atOne = (((scale * atOne) + value) % AffineMonoid.Prime);
        }

        return new Affine(Scale: (((atOne - atZero) % AffineMonoid.Prime) + AffineMonoid.Prime) % AffineMonoid.Prime, Offset: atZero);
    }
}
