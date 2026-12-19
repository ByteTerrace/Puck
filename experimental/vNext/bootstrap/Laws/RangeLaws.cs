using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;
using Range = Puck.Compiler.Range;

namespace Puck.Laws;

/// <summary>
/// The checker's rules for what a range becomes (spec/lang.md §4), each against every value its operands may have: a rule that leaves one
/// out would let an index or a sum pass that is not in range. Small intervals are tried whole, so the laws are proofs there.
/// </summary>
public static class RangeLaws {
    const int Least = -5, Most = 6;

    /// <summary>Every interval between the two ends, and again without zero where it holds zero and more.</summary>
    static IEnumerable<Range> Intervals(int least, int most) =>
        from low in Enumerable.Range(least, most - least + 1)
        from high in Enumerable.Range(low, most - low + 1)
        from bare in low <= 0 && high >= 0 && low < high ? new[] { false, true } : [false]
        select new Range(low, high, bare);

    static IEnumerable<BigInteger> Members(Range r) {
        for (var v = r.Low; v <= r.High; v++) {
            if (!(r.NotZero && v.IsZero)) {
                yield return v;
            }
        }
    }

    static bool Holds(Range r, BigInteger v) => v >= r.Low && v <= r.High && !(r.NotZero && v.IsZero);

    /// <summary>How many results of a rule hold, and how many of its bounds some value reaches.</summary>
    sealed class Tally {
        readonly SortedDictionary<string, (int Rules, int Low, int High)> tallies = new(StringComparer.Ordinal);
        public void Add(string name, Range made, BigInteger least, BigInteger most) =>
            tallies[name] = tallies.GetValueOrDefault(name) is var t ? (t.Rules + 1, t.Low + (least == made.Low ? 1 : 0), t.High + (most == made.High ? 1 : 0)) : default;
        public override string ToString() => string.Join(", ", tallies.Select(t => $"{t.Key} {100 * t.Value.Low / t.Value.Rules}/{100 * t.Value.High / t.Value.Rules}"));
    }

    [Law("front/ranges-hold")]
    public static void Integers() {
        var tally = new Tally();
        var all = Intervals(Least, Most).ToList();
        foreach (var op in Enum.GetValues<Arith>().Where(o => o is not (Arith.Rotl or Arith.Rotr))) {
            var seconds = op is Arith.Shl or Arith.Shr ? [.. Intervals(0, 4)] : all;
            foreach (var a in all) {
                foreach (var b in seconds.Where(b => op is not (Arith.Div or Arith.Rem) || b.ExcludesZero)) {
                    var made = Range.Arith(op, a, b);
                    BigInteger? least = null, most = null;
                    foreach (var x in Members(a)) {
                        foreach (var y in Members(b)) {
                            var v = op switch {
                                Arith.Add => x + y, Arith.Sub => x - y, Arith.Mul => x * y, Arith.Div => BigInteger.Divide(x, y), Arith.Rem => BigInteger.Remainder(x, y), Arith.Min => BigInteger.Min(x, y), Arith.Max => BigInteger.Max(x, y),
                                Arith.And => x & y, Arith.Or => x | y, Arith.Xor => x ^ y, Arith.Shl => x << (int)y, _ => x >> (int)y,
                            };
                            if (!Holds(made, v)) {
                                throw new LawFailure($"{op} of {a} and {b} is believed to be {made}, and {x} and {y} give {v}");
                            }
                            (least, most) = (least is { } l && l <= v ? l : v, most is { } m && m >= v ? m : v);
                        }
                    }
                    if (made != Range.Any) {
                        tally.Add(op.ToString().ToLowerInvariant(), made, least!.Value, most!.Value);
                    }
                }
            }
        }
        Console.WriteLine($"front/ranges-hold: {all.Count} intervals by {all.Count}; the share of low and high bounds that some value reaches: {tally}");
    }

    [Law("front/clmul-ranges")]
    public static void Carryless() {
        // Check whole small intervals (with and without zero), the top bit transition and the largest words.
        var top = BigInteger.One << 63;
        var all = Intervals(0, 7).Concat([new Range(top - 2, top + 2), new Range(ulong.MaxValue - 3, ulong.MaxValue)]).ToArray();
        foreach (var a in all) {
            foreach (var b in all) {
                var made = Range.Carryless(a, b);
                foreach (var x in Members(a)) {
                    foreach (var y in Members(b)) {
                        if (!Holds(made, Int.Carryless(x, y))) {
                            throw new LawFailure($"clmul({x}, {y}) outside {made} for {a} and {b}");
                        }
                    }
                }
            }
        }
        var word = new Range(0, ulong.MaxValue);
        Assert.Equal(new Range(0, (BigInteger.One << 127) - 1), Range.Carryless(word, word), "the top bit stays clear");
    }

    [Law("front/ranges-join")]
    public static void Joins() {
        var all = Intervals(Least, Most).ToList();
        foreach (var a in all) {
            Assert.Equal(!Members(a).Contains(0), a.ExcludesZero, $"{a} excludes zero");
            Assert.True(Members(a).Where(v => v != 0).All(v => Holds(a.Without0(), v)) && a.Without0().ExcludesZero, $"{a} without zero is {a.Without0()}");
            foreach (var b in all) {
                Assert.True(Members(a).Concat(Members(b)).All(v => Holds(a.Join(b), v)), $"{a} or {b} is {a.Join(b)}");
                Assert.True(Members(a).Where(v => Holds(b, v)).All(v => Holds(a.Meet(b), v)), $"{a} and {b} is {a.Meet(b)}");
                Assert.Equal(a.Low >= b.Low && a.High <= b.High, a.Within(b), $"{a} within {b}");
                if (b is { NotZero: false } && b.Low <= 0 && b.High > 0) {  // as every type's limits are
                    Assert.True(Members(a).All(v => Holds(a.Saturate(b), BigInteger.Clamp(v, b.Low, b.High))), $"{a} saturated to {b} is {a.Saturate(b)}");
                }
            }
        }
    }

    /// <summary>Fixed values by their raw ones: around every place where a result rounds, changes its sign or saturates.</summary>
    [Law("front/ranges-fixed")]
    public static void Fixeds() {
        foreach (var type in new[] { FixedType.Fixed32, FixedType.Fixed }) {
            var top = Formats.Fixed.Max(type);
            long[] points = [-top, 1 - top, -(top >> 8), -65537, -65536, -32768, -3, -1, 0, 1, 2, 32768, 65536, 98304, top >> 8, top - 1, top];
            var all = (from i in Enumerable.Range(0, points.Length) from j in Enumerable.Range(i, points.Length - i) select (Range: new Range(points[i], points[j]), From: i, To: j)).ToList();
            foreach (var op in new[] { Arith.Add, Arith.Sub, Arith.Mul, Arith.Div, Arith.Min, Arith.Max }) {
                foreach (var a in all) {
                    foreach (var b in all.Where(b => op != Arith.Div || b.Range.ExcludesZero)) {
                        var made = Range.Fixed(op, type, a.Range, b.Range);
                        for (var i = a.From; i <= a.To; i++) {
                            for (var j = b.From; j <= b.To; j++) {
                                var (x, y) = (points[i], points[j]);
                                var v = op switch {
                                    Arith.Add => Formats.Fixed.Add(type, x, y), Arith.Sub => Formats.Fixed.Sub(type, x, y), Arith.Mul => Formats.Fixed.Mul(type, x, y), Arith.Div => Formats.Fixed.Div(type, x, y),
                                    Arith.Min => Math.Min(x, y), _ => Math.Max(x, y),
                                };
                                if (!Holds(made, v)) {
                                    throw new LawFailure($"{op} of {type} {a.Range} and {b.Range} is believed to be {made}, and {x} and {y} give {v}");
                                }
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// What a condition proves, put to every value: two names of small ranges, under every comparison of them or with a number, alone and under
    /// "not", "and" and "or", in an arm and in the other, in an if, a conditional and a while. Each name is read where the condition holds, so a
    /// belief one value too narrow is refused at that value, and the ends are all reached since every value is run.
    /// </summary>
    [Law("front/conditions-narrow")]
    public static void Conditions() {
        string[] signs = ["<", "<=", ">", ">=", "==", "!="];
        var text = new System.Text.StringBuilder("module N\n");
        var conditions = signs.SelectMany(s => new[] { $"x {s} y", $"y {s} x", $"x {s} 2", $"2 {s} x", $"x {s} -3", $"x {s} 4", $"i64(x) {s} i64(y)" })
            .SelectMany(c => new[] { c, $"not ({c})" })
            .Concat(from a in signs from b in signs select $"x {a} y and y {b} 1").Concat(from a in signs from b in signs select $"x {a} y or y {b} 1").ToList();
        for (var i = 0; i < conditions.Count; i++) {
            // x from -3 to 4 and y from -2 to 5, which the clamps prove; the sums read each name where the condition is known.
            text.Append($$"""
                export fn f{{i}}(a: i32, b: i32) -> i32 {
                  let x = clamp(a, -3, 4)
                  let y = clamp(b, -2, 5)
                  var s: i32 = if {{conditions[i]}} then x * 100 + y else y * 100 - x
                  if {{conditions[i]}} { s = wrap(s + x + y) } else { s = wrap(s - x - y) }
                  while {{conditions[i]}} bound 1 { s = wrap(s + x * 3 + y) }
                  return s
                }

                """.ReplaceLineEndings("\n"));
        }
        var c = FrontLaws.Compile(text.ToString());
        Assert.True(c.Succeeded, string.Join("\n", c.Diagnostics));
        var (believed, beliefs) = Lowering.Believed(c.Modules["N"].Symbol!);
        var (plain, checkedOne) = (new Interpreter(c.Modules["N"].Pir!, []), new Interpreter(believed, []));
        for (var i = 0; i < conditions.Count; i++) {
            for (var a = -3; a <= 4; a++) {
                for (var b = -2; b <= 5; b++) {
                    BigInteger sum;
                    try {
                        sum = checkedOne.Call($"f{i}", [a], [b])[0][0];
                    } catch (Refusal r) {
                        throw new LawFailure($"if {conditions[i]}, with x {a} and y {b}: {r.Message}");
                    }
                    Assert.Equal(sum, plain.Call($"f{i}", [a], [b])[0][0], $"{conditions[i]}, with x {a} and y {b}: with each belief checked and without");
                }
            }
        }
        Console.WriteLine($"front/conditions-narrow: {conditions.Count} conditions over 64 pairs, {beliefs.Count} beliefs");
    }
}
