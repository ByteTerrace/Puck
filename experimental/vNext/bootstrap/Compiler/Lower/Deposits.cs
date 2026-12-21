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
/// For a constant mask each form that can do it is made, and the one with the shortest chain and the fewest operations stays:
/// <list type="bullet">
/// <item>each contiguous run of set bits moves by itself, with one shift and one mask;</item>
/// <item>all bits move together, in steps that halve what is left to go. A mask of regular blocks, such as each second or each third bit, takes one step for each doubling from one block
/// to all of them, and most of these steps are a shift, an <c>or</c> and a mask;</item>
/// <item>one multiplication moves every run at once, where no two of its partial products meet, as chess engines gather a file of a board;</item>
/// <item>a deposit into each second bit is the carry-less square of the source.</item>
/// </list>
/// So a program says which bits it means, and neither how they move nor on which processor. What is known of the source, and which bits of the result are read, saves masks.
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
        var makers = Rewrite.All(f.Body).SelectMany(i => i.Defines.Select(v => (v.Name, i))).ToDictionary(x => x.Name, x => x.i, StringComparer.Ordinal);
        var made = 0;
        // The bits that a value can have.
        ulong Given(Value v, int deep = 0) => deep > 8 ? ulong.MaxValue : makers.GetValueOrDefault(v.Name) switch {
            Const { Result.Type.IsVector: false } c => (ulong)c.Lanes[0],
            Conversion { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type: { IsInt: true, IsSigned: false, IsVector: false } } x => Given(x.A, deep + 1) & Whole(v.Type),
            Binary { Op: Arith.And } x => Given(x.A, deep + 1) & Given(x.B, deep + 1),
            Binary { Op: Arith.Or or Arith.Xor } x => Given(x.A, deep + 1) | Given(x.B, deep + 1),
            Binary { Op: Arith.Shr } x when constants.TryGetValue(x.B.Name, out var by) && by < 64 => Given(x.A, deep + 1) >> (int)by,
            Prove x when x.High > 0 && x.High <= ulong.MaxValue => Given(x.A, deep + 1) & ulong.MaxValue >> BitOperations.LeadingZeroCount((ulong)x.High),
            _ => Whole(v.Type),
        };
        // The bits of a value that its readers look at. What is claimed of a result that all readers of the claim then wrap is claimed of what they get: bits above that may be left in it.
        var readers = Rewrite.All(f.Body).SelectMany(i => i.Uses.Select(u => (u.Name, i))).ToLookup(x => x.Name, x => x.i, StringComparer.Ordinal);
        bool Wraps(Instr i, BigInteger high) => i is Conversion { Op: ConvertOp.Wrap, Result.Type: { IsInt: true, IsVector: false } t } && high <= Formats.Int.MaxOf(t.Kind);
        var claims = Rewrite.All(f.Body).OfType<Prove>().Where(p => makers.GetValueOrDefault(p.A.Name) is Deposit d && constants.ContainsKey(d.Mask.Name) && readers[p.Result.Name].All(i => Wraps(i, p.High)))
            .ToDictionary(p => p.Result.Name, StringComparer.Ordinal);
        ulong Wanted(Value v) => readers[v.Name].Select(i => i switch {
            Prove p when claims.ContainsKey(p.Result.Name) => Wanted(p.Result),
            Conversion { Op: ConvertOp.Wrap, Result.Type: { IsInt: true, IsVector: false } t } => ulong.MaxValue >> 64 - Math.Min(64, t.Width),
            _ => ulong.MaxValue,
        }).Aggregate(0UL, (x, y) => x | y);
        static ulong Whole(PType t) => t is { IsInt: true, IsSigned: false, IsVector: false, Width: < 64 } ? (1UL << t.Width) - 1 : ulong.MaxValue;
        Region Of(Region r) {
            var body = new List<Instr>();
            foreach (var i in r.Body) {
                if (i is Deposit d) {
                    string Name() => $"{d.Result.Name}^bits{++made}";
                    body.AddRange(constants.TryGetValue(d.Mask.Name, out var mask) ? new Lowering(d, mask, Given(d.Bits), Wanted(d.Result), Name).Made : Looped(d, Name));
                } else if (i is Conversion c && claims.TryGetValue(c.A.Name, out var claim)) {
                    var bare = c.Result with { Name = $"{c.Result.Name}^bits{++made}" };
                    body.Add(c with { A = claim.A, Result = bare });
                    body.Add(claim with { A = bare, Result = c.Result });
                } else if (i is not Prove p || !claims.ContainsKey(p.Result.Name)) {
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

    /// <summary>For the law: each form of <paramref name="d"/> under a mask that is known and not zero, for a source with no bit outside <paramref name="given"/> and readers that look at
    /// <paramref name="wanted"/>.</summary>
    internal static IEnumerable<(string Name, List<Instr> Made)> Forms(Deposit d, ulong mask, ulong given, ulong wanted = ulong.MaxValue) {
        var made = 0;
        return new Lowering(d, mask, given, wanted, () => $"{d.Result.Name}^bits{++made}").Forms(mask);
    }

    /// <summary>The operations of one lowered deposit or extract, ending in its result.</summary>
    sealed class Lowering {
        public readonly List<Instr> Made;
        readonly Deposit d;
        readonly Func<string> name;
        readonly PType type;
        readonly int width;
        readonly ulong all;
        /// <summary>The bits that the source can have.</summary>
        readonly ulong given;
        /// <summary>The bits of the result that somebody reads.</summary>
        readonly ulong wanted;
        List<Instr> made = [];

        public Lowering(Deposit d, ulong mask, ulong given, ulong wanted, Func<string> name) {
            (this.d, this.name, type) = (d, name, d.Result.Type);
            width = type.Kind == Kind.U64 ? 64 : 32;
            all = width == 64 ? ulong.MaxValue : uint.MaxValue;
            (this.given, this.wanted) = (given & all, wanted & all);
            mask &= all;
            Made = mask == 0 ? Form(() => Constant(0)) : Forms(mask).MinBy(f => Cycles(f.Made)).Made;
        }

        /// <summary>Each way to do it, for a mask that is not zero.</summary>
        public IEnumerable<(string Name, List<Instr> Made)> Forms(ulong mask) {
            var runs = Runs(mask);
            yield return ("runs", Form(() => d.Extracts ? ExtractRuns(runs) : DepositRuns(runs)));
            yield return ("steps", Form(() => d.Extracts ? ExtractSteps(mask) : DepositSteps(mask)));
            if (Product(runs, d.Extracts, width) is { } p) yield return ("product", Form(() => d.Extracts ? ExtractProduct(mask, p.Multiplier, p.Shift) : DepositProduct(mask, p.Multiplier)));
            if (!d.Extracts && mask >> BitOperations.TrailingZeroCount(mask) is var low && low == (0x5555555555555555UL & Ones(64 - BitOperations.LeadingZeroCount(low)))) yield return ("square", Form(() => Square(mask)));
        }

        /// <summary>Makes the operations of one form. The last one defines the result of the instruction, so that its uses stay as they are.</summary>
        List<Instr> Form(Func<Value> make) {
            made = [];
            var result = make();
            if (made.Count > 0 && made[^1].Defines.SingleOrDefault() == result) {
                made[^1] = Rewrite.Map(made[^1], v => v, v => v == result ? d.Result : v, x => x);
            } else {
                made.Add(new Binary(d.Result, Arith.Or, Mode.Proved, result, Constant(0)));
            }
            return made;
        }

        /// <summary>About how long the operations take, in quarters of a cycle: the longest chain, and a quarter for each operation, of which four begin in one cycle.</summary>
        static int Cycles(List<Instr> made) {
            var (ready, longest, count) = (new Dictionary<string, int>(StringComparer.Ordinal), 0, 0);
            foreach (var i in made) {
                // A carry-less multiplication waits for its operand to get to the vector registers, and its result to come back.
                var takes = i switch { Const or Conversion => 0, MultiplyWide => 10, Binary { Op: Arith.Mul } => 3, _ => 1 };
                var at = i.Uses.Select(u => ready.GetValueOrDefault(u.Name)).DefaultIfEmpty().Max() + takes;
                foreach (var v in i.Defines) ready[v.Name] = at;
                longest = Math.Max(longest, at);
                if (takes > 0) count++;
            }
            return 4 * longest + count;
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
        /// Finds a multiplier with one bit for each run that moves every run to its place: for a deposit up from the low bits, for an extract next to each other from <c>Shift</c> on, the
        /// highest that will do. Null if there is none. No two partial products may meet below <paramref name="width"/>, so that nothing carries.
        /// </summary>
        static (ulong Multiplier, int Shift)? Product(IReadOnlyList<(int Start, int Length)> runs, bool extracts, int width) {
            if (runs.Count < 2) return null;
            var count = runs.Sum(r => r.Length);
            var below = 0;
            var ranks = runs.Select(r => (below += r.Length) - r.Length).ToArray();
            // A run cannot move down, so the shift of an extract is at least the farthest that one has to.
            var (highest, lowest) = extracts ? (width - count, runs.Zip(ranks, (r, k) => r.Start - k).Max()) : (0, 0);
            for (var shift = highest; shift >= lowest; shift--) {
                var moves = runs.Zip(ranks, (r, k) => extracts ? shift + k - r.Start : r.Start - k).ToArray();
                var (taken, clean) = (0UL, true);
                foreach (var move in moves) {
                    for (var k = 0; k < runs.Count && clean; k++) {
                        var from = (extracts ? runs[k].Start : ranks[k]) + move;
                        if (from >= width) continue;
                        var bits = Ones(runs[k].Length) << from;
                        clean = (taken & bits) == 0;
                        taken |= bits;
                    }
                }
                if (clean && moves.Distinct().Count() == moves.Length) return (moves.Aggregate(0UL, (m, s) => m | 1UL << s), shift);
            }
            return null;
        }

        static ulong Ones(int count) => count == 64 ? ulong.MaxValue : (1UL << count) - 1;

        /// <summary>
        /// The steps by which an extract moves the bits of a mask down. A bit moves by its place less its rank. All of them move by the least of these distances first, and of what is left
        /// every distance is a multiple of one number: step <c>i</c> moves those by <c>2^i</c> times that number whose multiple has bit <c>i</c>. So no two bits come to one place
        /// (Warren, <i>Hacker's Delight</i>, 2nd ed., §7-4, where that number is 1), and a mask of regular blocks takes as many steps as there are doublings from one block to all.
        /// </summary>
        /// <returns>How far all move first, and for each step its distance, the places that stay and those that move, as they are before it.</returns>
        static (int First, List<(int By, ulong Stay, ulong Move)> Steps) Halved(ulong mask) {
            int[] places = [.. Enumerable.Range(0, 64).Where(b => (mask >> b & 1) != 0)];
            var first = places[0];
            for (var k = 0; k < places.Length; k++) places[k] -= first;
            int[] left = [.. places.Select((p, rank) => p - rank)];
            var unit = (int)left.Aggregate(BigInteger.Zero, (a, b) => BigInteger.GreatestCommonDivisor(a, b));
            var steps = new List<(int, ulong, ulong)>();
            for (var by = unit; by > 0 && by <= left[^1]; by *= 2) {
                var (stay, move) = (0UL, 0UL);
                for (var k = 0; k < places.Length; k++) {
                    if ((left[k] / by & 1) == 0) {
                        stay |= 1UL << places[k];
                    } else {
                        move |= 1UL << places[k];
                        places[k] -= by;
                    }
                }
                steps.Add((by, stay, move));
            }
            return (first, steps);
        }

        Value Fresh(PType t) => new(name(), t);

        Value Constant(ulong v) {
            var c = Fresh(type);
            made.Add(new Const(c, new Seq<UInt128>([v & all])));
            return c;
        }

        Value Op(Arith op, Value a, Value b, Mode mode = Mode.Proved) {
            var r = Fresh(type);
            made.Add(new Binary(r, op, mode, a, b));
            return r;
        }

        Value Op(Arith op, Value a, ulong b) => Op(op, a, Constant(b), op == Arith.Shl ? Mode.Wrap : Mode.Proved);

        /// <summary><paramref name="x"/> without the bits outside <paramref name="mask"/>, of which it can have <paramref name="may"/>.</summary>
        Value Only(Value x, ulong mask, ulong may) => (may & ~mask) == 0 ? x : Op(Arith.And, x, mask);

        Value Convert(ConvertOp op, Value a, PType to) {
            var r = Fresh(to);
            made.Add(new Conversion(r, op, a));
            return r;
        }

        /// <summary>Deposits into every second bit by the carry-less square of the source, which moves bit <c>k</c> to bit <c>2k</c>.</summary>
        Value Square(ulong mask) {
            var word = PType.Of(Kind.U64);
            var low = Only(d.Bits, Ones(BitOperations.PopCount(mask)), given);
            var wide = width == 64 ? low : Convert(ConvertOp.Convert, low, word);
            var product = Fresh(PType.Of(Kind.U128));
            made.Add(new MultiplyWide(product, wide, wide, true));
            var square = Convert(ConvertOp.Wrap, product, word);
            if (width != 64) square = Convert(ConvertOp.Wrap, square, type);
            return BitOperations.TrailingZeroCount(mask) is not 0 and var first ? Op(Arith.Shl, square, (ulong)first) : square;
        }

        Value DepositRuns(List<(int Start, int Length)> runs) {
            Value? r = null;
            var below = 0;
            foreach (var (start, length) in runs) {
                var part = start == below ? d.Bits : Op(Arith.Shl, d.Bits, (ulong)(start - below));
                part = Only(part, Ones(length) << start, given << start - below & all);
                r = r is null ? part : Op(Arith.Or, r, part);
                below += length;
            }
            return r!;
        }

        Value ExtractRuns(List<(int Start, int Length)> runs) {
            Value? r = null;
            var below = 0;
            foreach (var (start, length) in runs) {
                var part = start == below ? d.Bits : Op(Arith.Shr, d.Bits, (ulong)(start - below));
                part = Only(part, Ones(length) << below, given >> start - below);
                r = r is null ? part : Op(Arith.Or, r, part);
                below += length;
            }
            return r!;
        }

        /// <summary>Masks input bits, multiplies them into place at the top (<see cref="Product"/>), and shifts the result down.</summary>
        Value ExtractProduct(ulong mask, ulong multiplier, int shift) {
            var x = Op(Arith.Shr, Op(Arith.Mul, Only(d.Bits, mask, given), Constant(multiplier), Mode.Wrap), (ulong)shift);
            var count = BitOperations.PopCount(mask);
            return Only(x, Ones(count), all >> shift & wanted);
        }

        /// <summary>Copies the source to the place of each run with one multiplication (<see cref="Product"/>), and keeps of each copy its run.</summary>
        Value DepositProduct(ulong mask, ulong multiplier) =>
            Op(Arith.And, Op(Arith.Mul, Only(d.Bits, Ones(BitOperations.PopCount(mask)), given), Constant(multiplier), Mode.Wrap), mask);

        /// <summary>Moves bits down by <see cref="Halved"/>.</summary>
        Value ExtractSteps(ulong mask) {
            var (first, steps) = Halved(mask);
            var (x, may) = (d.Bits, given);
            if (first > 0) (x, may) = (Op(Arith.Shr, x, (ulong)first), may >> first);
            foreach (var (by, stay, move) in steps) (x, may) = Stepped(x, may, stay, move, by, false);
            return Only(x, Ones(BitOperations.PopCount(mask)), may & wanted);
        }

        /// <summary>Moves bits up by the steps of <see cref="Halved"/>, last to first.</summary>
        Value DepositSteps(ulong mask) {
            var (first, steps) = Halved(mask);
            var (x, may) = (d.Bits, given);
            foreach (var (by, stay, move) in steps.AsEnumerable().Reverse()) (x, may) = Stepped(x, may, stay, move >> by, by, true);
            x = Only(x, mask >> first, may & wanted >> first);
            return first > 0 ? Op(Arith.Shl, x, (ulong)first) : x;
        }

        /// <summary>
        /// Moves the bits at <paramref name="move"/> by <paramref name="by"/> places and leaves those at <paramref name="stay"/>. Where no bit falls onto one that is wanted, a shift and an
        /// <c>or</c> do that, after a mask if only the bits at other places are in the way. Else each of the two sides is masked.
        /// </summary>
        /// <param name="may">The places at which <paramref name="x"/> can have a bit, wanted or not.</param>
        (Value, ulong) Stepped(Value x, ulong may, ulong stay, ulong move, int by, bool up) {
            ulong Moved(ulong bits) => up ? bits << by & all : bits >> by;
            Value Shifted(Value v) => Op(up ? Arith.Shl : Arith.Shr, v, (ulong)by);
            if (move == 0) return (x, may);
            bool Clear(ulong at) => (Moved(at) & stay) == 0 && (at & Moved(move)) == 0;
            if (!Clear(may)) {
                if (!Clear(stay | move)) return (Op(Arith.Or, Op(Arith.And, x, stay), Op(Arith.And, Shifted(x), Moved(move))), stay | Moved(move));
                (x, may) = (Op(Arith.And, x, stay | move), stay | move);
            }
            return (Op(Arith.Or, x, Shifted(x)), may | Moved(may));
        }
    }
}
