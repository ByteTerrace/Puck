using System.Numerics;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Lowers <c>bits.deposit</c> and <c>bits.extract</c> to plain operations for the baseline target (Zen 1 and Zen 2), whose <c>pdep</c> and <c>pext</c> run in microcode:
/// on the Steam Deck they cost about 4 cycles per set bit of the mask, slower at every bit count than a loop over the mask's set bits.
/// The upper target (Zen 4) keeps <c>pdep</c> and <c>pext</c> (<see cref="Tier.Scatters"/>).
/// </summary>
/// <remarks>
/// For a constant mask, selects the cheapest of four forms (counting multiplication as three operations for its latency):
/// <list type="bullet">
/// <item>a mask of alternating bits from bit 0 deposits as the carry-less square of the low half, as <c>Bits.spread2</c> does;</item>
/// <item>each contiguous run of set bits moves with one shift and one mask;</item>
/// <item>an extract multiplies the masked bits by a constant with one bit per run, placing each run in order at the top of the word
/// where no two partial products overlap below the word width, so no carries occur and the product's high bits hold the extract
/// (the kindergarten multiplication technique used in chess engines);</item>
/// <item>bits move by halving distances, using masks computed from the constant (Warren, <i>Hacker's Delight</i>,
/// 2nd ed., §7-4 and §7-5).</item>
/// </list>
/// For a runtime mask, emits a branchless loop over its set bits from lowest to highest: one iteration per set bit, and one
/// iteration when the mask is zero. The resulting PIR matches the instruction for every input and runs in the interpreter.
/// </remarks>
public static class Deposits {
    /// <summary>Lowers the deposits and extracts of <paramref name="f"/> unless the target has instructions for them that pay.</summary>
    public static Function Run(Function f, Asking tier) => !Rewrite.All(f.Body).Any(i => i is Deposit) ? f : !tier.Scatters ? Run(f) : Plants.Has(Plants.Swapped) ? Swapped(f) : f;

    static Function Swapped(Function f) {
        static Region Of(Region r) => r with { Body = r.Body.Select(i => i is Deposit d ? d with { Bits = d.Mask, Mask = d.Bits } : Rewrite.Map(i, v => v, v => v, Of)).ToArray() };
        return f with { Body = Of(f.Body) };
    }

    public static Function Run(Function f) {
        var constants = Rewrite.All(f.Body).OfType<Const>().Where(c => !c.Result.Type.IsVector)
            .ToDictionary(c => c.Result.Name, c => (ulong)c.Lanes[0], StringComparer.Ordinal);
        var made = 0;
        Region Of(Region r) {
            var body = new List<Instr>();
            foreach (var i in r.Body) {
                if (i is Deposit d) {
                    string Name() => $"{d.Result.Name}^bits{++made}";
                    body.AddRange(constants.TryGetValue(d.Mask.Name, out var mask) ? new Lowering(d, mask, Name).Made : Looped(d, Name));
                } else {
                    body.Add(Rewrite.Map(i, v => v, v => v, Of));
                }
            }
            return r with { Body = body.ToArray() };
        }
        return f with { Body = Of(f.Body) };
    }

    /// <summary>
    /// Lowers a deposit or extract with a runtime mask: each iteration extracts the mask's lowest set bit,
    /// deposits the next source bit there (or extracts that bit into the next result position), and clears it until none remain.
    /// </summary>
    static List<Instr> Looped(Deposit d, Func<string> name) {
        var type = d.Result.Type;
        var width = type.Kind == Kind.U64 ? 64 : 32;
        var (made, body) = (new List<Instr>(), new List<Instr>());
        Value Fresh(PType t) => new(name(), t);
        Value Constant(ulong v) {
            var c = Fresh(type);
            made.Add(new Const(c, new Seq<UInt128>([v])));
            return c;
        }
        Value Op(Arith op, Mode mode, Value a, Value b) {
            var r = Fresh(type);
            body.Add(new Binary(r, op, mode, a, b));
            return r;
        }
        var (zero, one, last) = (Constant(0), Constant(1), Constant((ulong)width - 1));
        var (r, m, k) = (Fresh(type), Fresh(type), Fresh(type));
        var low = Op(Arith.And, Mode.Proved, m, Op(Arith.Sub, Mode.Wrap, zero, m));
        // Bit position for this iteration, proved within 0..=width - 1 for shift legality.
        var at = Fresh(type);
        body.Add(new Prove(at, Op(Arith.And, Mode.Proved, k, last), 0, width - 1, false));
        Value bit;
        if (d.Extracts) {
            var count = Fresh(type);
            body.Add(new Unary(count, UnaryOp.Popcount, Op(Arith.And, Mode.Proved, d.Bits, low)));
            bit = Op(Arith.Shl, Mode.Wrap, count, at);
        } else {
            var taken = Op(Arith.And, Mode.Proved, Op(Arith.Shr, Mode.Proved, d.Bits, at), one);
            bit = Op(Arith.And, Mode.Proved, low, Op(Arith.Sub, Mode.Wrap, zero, taken));
        }
        var (r2, m2, k2) = (Op(Arith.Or, Mode.Proved, r, bit), Op(Arith.Xor, Mode.Proved, m, low), Op(Arith.Add, Mode.Wrap, k, one));
        var more = Fresh(PType.Bool);
        body.Add(new Compare(more, Cmp.Ne, m2, zero));
        body.Add(new Next(new Seq<Value>([r2, m2, k2]), more));
        made.Add(new Loop(new Seq<Value>([d.Result, Fresh(type), Fresh(type)]), false, width, new Seq<Value>([zero, d.Mask, zero]),
            new Region(new Seq<Value>([r, m, k]), body.ToArray())));
        return made;
    }

    /// <summary>The operations of one lowered deposit or extract, ending in its result.</summary>
    sealed class Lowering {
        public readonly List<Instr> Made = [];
        readonly Deposit d;
        readonly Func<string> name;
        readonly PType type;
        readonly int width;
        readonly ulong all;

        public Lowering(Deposit d, ulong mask, Func<string> name) {
            (this.d, this.name, type) = (d, name, d.Result.Type);
            width = type.Kind == Kind.U64 ? 64 : 32;
            all = width == 64 ? ulong.MaxValue : uint.MaxValue;
            mask &= all;
            var runs = Runs(mask);
            var steps = Steps(mask, width);
            var halving = 1 + 4 * steps.Count(s => s != 0);
            var running = Math.Max(1, 3 * runs.Count - 1);
            var product = d.Extracts && mask != 0 && mask != all ? Product(runs, width) : null;
            // Costs: and, multiply, shift right, plus mask when the result does not reach the top bit.
            var multiplying = product is { } p ? 5 + (p.Shift + BitOperations.PopCount(mask) < width ? 1 : 0) : int.MaxValue;
            Value result;
            if (mask == 0) {
                result = Constant(0);
            } else if (mask == all) {
                result = d.Bits;
            } else if (!d.Extracts && mask == (0x5555555555555555UL & all)) {
                result = Square();
            } else if (product is { } q && multiplying < Math.Min(running, halving)) {
                result = ExtractProduct(mask, q.Multiplier, q.Shift);
            } else if (running <= halving) {
                result = d.Extracts ? ExtractRuns(runs) : DepositRuns(runs);
            } else {
                result = d.Extracts ? ExtractHalving(mask, steps) : DepositHalving(mask, steps);
            }
            // The last operation defines the instruction's own result, so its uses stay as they are.
            if (Made.Count > 0 && Made[^1].Defines.SingleOrDefault() == result) {
                Made[^1] = Rewrite.Map(Made[^1], v => v, v => v == result ? d.Result : v, x => x);
            } else {
                Made.Add(new Binary(d.Result, Arith.Or, Mode.Proved, result, Constant(0)));
            }
        }

        /// <summary>Returns the start bit and length of each contiguous run of set bits in <paramref name="mask"/>.</summary>
        static List<(int Start, int Length)> Runs(ulong mask) {
            var runs = new List<(int, int)>();
            for (var i = 0; i < 64;) {
                if ((mask >> i & 1) == 0) {
                    i++;
                    continue;
                }
                var start = i;
                while (i < 64 && (mask >> i & 1) != 0) {
                    i++;
                }
                runs.Add((start, i - start));
            }
            return runs;
        }

        /// <summary>
        /// Finds a multiplier with one bit per run that packs each run in order starting at <c>Shift</c> (picking the highest valid shift),
        /// or returns <see langword="null"/> if none exists. A shift is valid when all partial products below <paramref name="width"/> are disjoint
        /// so no carries occur and each run lands in its target bits.
        /// </summary>
        static (ulong Multiplier, int Shift)? Product(IReadOnlyList<(int Start, int Length)> runs, int width) {
            var count = runs.Sum(r => r.Length);
            if (runs.Count < 2) {
                return null;
            }
            // Run k moves from its start to shift + the bits below it: a multiplier bit at that distance, which must not be negative.
            var (lowest, below) = (0, 0);
            foreach (var (start, length) in runs) {
                lowest = Math.Max(lowest, start - below);
                below += length;
            }
            for (var shift = width - count; shift >= lowest; shift--) {
                var moves = new int[runs.Count];
                below = 0;
                for (var k = 0; k < runs.Count; k++) {
                    moves[k] = shift + below - runs[k].Start;
                    below += runs[k].Length;
                }
                var (taken, clean) = (new bool[width], true);
                for (var k = 0; k < runs.Count && clean; k++) {
                    for (var j = 0; j < runs.Count && clean; j++) {
                        for (var b = runs[k].Start + moves[j]; b < runs[k].Start + runs[k].Length + moves[j] && b < width && clean; b++) {
                            clean = !taken[b];
                            taken[b] = true;
                        }
                    }
                }
                if (clean) {
                    return (moves.Aggregate(0UL, (m, s) => m | 1UL << s), shift);
                }
            }
            return null;
        }

        /// <summary>Computes the masks of bits moved by <c>2^i</c> at each halving step from <paramref name="mask"/> alone (Hacker's Delight §7-4); zero when a step moves no bits.</summary>
        static ulong[] Steps(ulong mask, int width) {
            var all = width == 64 ? ulong.MaxValue : uint.MaxValue;
            var levels = width == 64 ? 6 : 5;
            var (m, mk) = (mask, ~mask << 1 & all);
            var moves = new ulong[levels];
            for (var i = 0; i < levels; i++) {
                // Parallel suffix: bit k of mp is the parity of the zeros below k that mk still counts.
                var mp = mk ^ mk << 1 & all;
                for (var s = 2; s < width; s <<= 1) {
                    mp ^= mp << s & all;
                }
                var mv = mp & m;
                moves[i] = mv;
                m = m ^ mv | mv >> (1 << i);
                mk &= ~mp & all;
            }
            return moves;
        }

        Value Fresh(PType t) => new(name(), t);

        Value Constant(ulong v) {
            var c = Fresh(type);
            Made.Add(new Const(c, new Seq<UInt128>([v & all])));
            return c;
        }

        Value Op(Arith op, Value a, Value b, Mode mode = Mode.Proved) {
            var r = Fresh(type);
            Made.Add(new Binary(r, op, mode, a, b));
            return r;
        }

        Value Op(Arith op, Value a, ulong b) => Op(op, a, Constant(b), op == Arith.Shl ? Mode.Wrap : Mode.Proved);

        Value Convert(ConvertOp op, Value a, PType to) {
            var r = Fresh(to);
            Made.Add(new Conversion(r, op, a));
            return r;
        }

        /// <summary>Deposits alternating bits from bit 0 by carry-less squaring the low half, spreading bit <c>k</c> to bit <c>2k</c>.</summary>
        Value Square() {
            var half = width == 64 ? Convert(ConvertOp.Wrap, d.Bits, PType.U32) : Op(Arith.And, d.Bits, 0xFFFF);
            var wide = Convert(ConvertOp.Convert, half, PType.Of(Kind.U64));
            var product = Fresh(PType.Of(Kind.U128));
            Made.Add(new MultiplyWide(product, wide, wide, true));
            var low = Convert(ConvertOp.Wrap, product, PType.Of(Kind.U64));
            return width == 64 ? low : Convert(ConvertOp.Wrap, low, type);
        }

        Value DepositRuns(List<(int Start, int Length)> runs) {
            Value? r = null;
            var below = 0;
            foreach (var (start, length) in runs) {
                var run = (length == 64 ? ulong.MaxValue : (1UL << length) - 1) << start;
                var moved = start == below ? d.Bits : Op(Arith.Shl, d.Bits, (ulong)(start - below));
                var part = Op(Arith.And, moved, run);
                r = r is null ? part : Op(Arith.Or, r, part);
                below += length;
            }
            return r!;
        }

        Value ExtractRuns(List<(int Start, int Length)> runs) {
            Value? r = null;
            var below = 0;
            foreach (var (start, length) in runs) {
                var run = (length == 64 ? ulong.MaxValue : (1UL << length) - 1) << start;
                var part = Op(Arith.And, d.Bits, run);
                if (start != below) {
                    part = Op(Arith.Shr, part, (ulong)(start - below));
                }
                r = r is null ? part : Op(Arith.Or, r, part);
                below += length;
            }
            return r!;
        }

        /// <summary>Masks input bits, multiplies them into place at the top (<see cref="Product"/>), and shifts the result down.</summary>
        Value ExtractProduct(ulong mask, ulong multiplier, int shift) {
            var x = Op(Arith.Shr, Op(Arith.Mul, Op(Arith.And, d.Bits, mask), Constant(multiplier), Mode.Wrap), (ulong)shift);
            var count = BitOperations.PopCount(mask);
            return shift + count < width ? Op(Arith.And, x, (1UL << count) - 1) : x;
        }

        /// <summary>Masks input bits and compacts them downward by each step's power-of-two distance (Hacker's Delight §7-4).</summary>
        Value ExtractHalving(ulong mask, ulong[] steps) {
            var x = Op(Arith.And, d.Bits, mask);
            for (var i = 0; i < steps.Length; i++) {
                if (steps[i] == 0) {
                    continue;
                }
                var t = Op(Arith.And, x, steps[i]);
                x = Op(Arith.Or, Op(Arith.Xor, x, t), Op(Arith.Shr, t, (ulong)(1 << i)));
            }
            return x;
        }

        /// <summary>Reverses the halving steps of Hacker's Delight §7-4 and masks the result (Hacker's Delight §7-5).</summary>
        Value DepositHalving(ulong mask, ulong[] steps) {
            var x = d.Bits;
            for (var i = steps.Length - 1; i >= 0; i--) {
                if (steps[i] == 0) {
                    continue;
                }
                var t = Op(Arith.Shl, x, (ulong)(1 << i));
                x = Op(Arith.Or, Op(Arith.And, x, ~steps[i] & all), Op(Arith.And, t, steps[i]));
            }
            return Op(Arith.And, x, mask);
        }
    }
}
