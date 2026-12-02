using BenchmarkDotNet.Attributes;
using Puck.Maths;

namespace Puck.Cli.Bench;

// Exact 8d6 sum distribution (6^8 = 1,679,616 outcomes):
// - NaiveEnumeration visits all 1,679,616 leaf outcomes (sum-and-increment per tuple).
// - GeneratingFunction.Pow(8) transforms once at length N=64 (192 forward butterflies), runs 64 * 3 = 192
//   pointwise Montgomery squarings, and inverse-transforms once (192 butterflies + 64 scale multiplies): ~640
//   field multiplies total, >2,600x fewer arithmetic operations than brute-force enumeration.
[MemoryDiagnoser]
public class ChanceDicePowerVsNaive {
    private const int DiceCount = 8;
    private const int Sides = 6;

    private GeneratingFunction m_die = null!;
    private NumberTheoreticTransformPlan m_plan = null!;
    private ulong[] m_naiveCounts = [];

    [GlobalSetup]
    public void Setup() {
        m_die = GeneratingFunction.Uniform(minimum: 1L, maximum: Sides);
        m_plan = NumberTheoreticTransformPlan.Create(length: 64);
        m_naiveCounts = new ulong[(DiceCount * Sides) + 1];
    }
    [Benchmark(Baseline = true)]
    public ulong NaiveEnumeration() {
        Array.Clear(array: m_naiveCounts);
        Enumerate(remaining: DiceCount, runningSum: 0);

        return m_naiveCounts[28];
    }
    [Benchmark]
    public ulong GeneratingFunctionPow() => m_die.Pow(exponent: DiceCount)[28L];
    [Benchmark]
    public ulong GeneratingFunctionPowWithPlan() => m_die.Pow(exponent: DiceCount, plan: m_plan)[28L];

    private void Enumerate(int remaining, int runningSum) {
        if (remaining == 0) {
            ++m_naiveCounts[runningSum];

            return;
        }

        for (var face = 1; (face <= Sides); ++face) {
            Enumerate(remaining: (remaining - 1), runningSum: (runningSum + face));
        }
    }
}

// Exact 4-card hand sum distribution from a 52-card blackjack value deck (C(52, 4) = 270,725 subsets):
// - NaiveSubsetEnumeration visits all 270,725 4-card subsets.
// - GeneratingFunction.FromBagDraw compresses the 52 cards into 10 value groups and multiplies their bivariate
//   (1 + y * x^v)^m factors through a balanced NTT product tree (9 merges; root N=512).
[MemoryDiagnoser]
public class ChanceBagDrawVsNaive {
    private const int DrawCount = 4;

    private int[] m_flatDeck = [];
    private (long Value, int Multiplicity)[] m_deckItems = [];
    private ulong[] m_naiveCounts = [];

    [GlobalSetup]
    public void Setup() {
        m_deckItems = new (long Value, int Multiplicity)[10];

        for (var rank = 1; (rank <= 9); ++rank) { m_deckItems[rank - 1] = (rank, 4); }

        m_deckItems[9] = (10L, 16);

        var flat = new List<int>(capacity: 52);

        foreach (var (value, multiplicity) in m_deckItems) {
            for (var i = 0; (i < multiplicity); ++i) { flat.Add(item: (int)value); }
        }

        m_flatDeck = flat.ToArray();
        m_naiveCounts = new ulong[41];
    }
    [Benchmark(Baseline = true)]
    public ulong NaiveSubsetEnumeration() {
        Array.Clear(array: m_naiveCounts);

        var n = m_flatDeck.Length;

        for (var a = 0; (a < (n - 3)); ++a) {
            var va = m_flatDeck[a];

            for (var b = (a + 1); (b < (n - 2)); ++b) {
                var vab = (va + m_flatDeck[b]);

                for (var c = (b + 1); (c < (n - 1)); ++c) {
                    var vabc = (vab + m_flatDeck[c]);

                    for (var d = (c + 1); (d < n); ++d) {
                        ++m_naiveCounts[vabc + m_flatDeck[d]];
                    }
                }
            }
        }

        return m_naiveCounts[21];
    }
    [Benchmark]
    public ulong GeneratingFunctionBagDraw() =>
        GeneratingFunction.FromBagDraw(items: m_deckItems, drawCount: DrawCount)[21L];
}

// Schwartz–Zippel multiset fingerprint batch vs scalar paths over 128 elements:
// - AddScalar performs 128 modular reductions + multiplies.
// - AddRangeBatch keeps the product in Montgomery form with zero hardware divisions in the loop.
// - RemoveRangeBatch removes 128 elements with a single modular inversion for the entire batch.
[MemoryDiagnoser]
public class ChanceFingerprintBenchmarks {
    private const int ElementCount = 128;

    private ulong[] m_elements = [];
    private MultisetFingerprint m_empty;
    private MultisetFingerprint m_populated;

    [GlobalSetup]
    public void Setup() {
        var rng = Pcg32XshRr.Create(state: 0x0DD5_B34C_0001UL, stream: 5UL);

        m_elements = new ulong[ElementCount];

        for (var i = 0; (i < ElementCount); ++i) {
            m_elements[i] = (((ulong)rng.NextUInt32() << 32) | rng.NextUInt32());
        }

        m_empty = MultisetFingerprint.Empty(seed: 0x5075636B4B657973UL, stream: 1UL);
        m_populated = m_empty.AddRange(elements: m_elements);
    }
    [Benchmark(Baseline = true)]
    public ulong AddScalar() {
        var fp = m_empty;

        for (var i = 0; (i < m_elements.Length); ++i) { fp = fp.Add(element: m_elements[i]); }

        return fp.Value;
    }
    [Benchmark]
    public ulong AddRangeBatch() => m_empty.AddRange(elements: m_elements).Value;
    [Benchmark]
    public ulong RemoveRangeBatch() => m_populated.RemoveRange(elements: m_elements).Value;
}
