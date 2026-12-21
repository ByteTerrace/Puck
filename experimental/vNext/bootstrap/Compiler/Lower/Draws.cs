using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

public sealed partial class Lowering {
    /// <summary>Returns whether a body takes a random draw anywhere, including inside the statements an expression runs first.</summary>
    static bool Draws(IEnumerable<Statement> list) {
        static bool In(Expr e) => e is Draw || e is Sequence q && Draws(q.First) || e is Handed h && Draws(h.Body) || Escapes.Children(e).Any(In);
        return list.Any(s => s switch {
            Store x => In(x.Value), Branch x => In(x.Condition) || Draws(x.Then) || Draws(x.Else), Count x => In(x.First) || In(x.Last) || Draws(x.Body),
            Repeat x => In(x.Condition) || Draws(x.Body), Leave { Value: { } value } => In(value), Do x => In(x.Call), MemoryWrite x => In(x.At) || In(x.Value),
            _ => false,
        });
    }

    sealed partial class Body {
        /// <summary>Lowers a random draw to the ten Philox4x32-10 rounds of its block and picks word <c>j &amp; 3</c> (spec/arithmetic.md §4).</summary>
        /// <remarks>
        /// The instance's draw words and the tick come from the TickEnv, loaded once at entry; the source's words are constants. Equal
        /// blocks are equal values, so value numbering lets draws that share a source and <c>j &gt;&gt; 2</c> share one block.
        /// </remarks>
        Value Drawn(Draw draw) {
            var (tick, d0, d1, d2) = Drawing ?? throw new InvalidOperationException($"`{function.Name}` draws without a TickEnv; only `begin` and `tick` draw.");
            var (u32, u64) = (PType.U32, PType.Of(Kind.U64));
            var j = One(draw.Index);
            Value Op(Arith op, Value a, Value b, Mode mode = Mode.Proved) => Emit(v => new Binary(v, op, mode, a, b), "t", a.Type);
            Value Low(Value x) => x.Type == u32 ? x : Emit(v => new Conversion(v, ConvertOp.Wrap, x), "t", u32);
            Value Wide(Value x) => Emit(v => new Conversion(v, ConvertOp.Convert, x), "t", u64);
            // A block draws as the function that it is written in, and a script as the script, however its steps are cut.
            var drawn = Outermost.function;
            var (e0, e1, e2) = Philox.Source(draw.Source.Root, draw.Source.Timeless ? "" : drawn.Steps && Checker.EarlierNames(drawn.Syntax) is { Count: > 0 } was ? was[0] : drawn.Name);
            var k0 = Op(Arith.Xor, d0, Constant(u32, e0));
            var k1 = Op(Arith.Xor, d1, Constant(u32, e1));
            var c3 = Op(Arith.Xor, d2, Constant(u32, e2));
            // When the index is a constant plus multiples of 4, derive block and word directly so
            // `random_at(sea, 4 * i + k)` for k in 0..4 shares one block value with constant word selection.
            var (block, word) = Quarters(draw.Index, j.Type) is var (whole, at) ? (whole, at) : (Op(Arith.Shr, j, Constant(j.Type, 2)), (int?)null);
            Value c0, c1, c2;
            if (draw.Source.Timeless) {
                (c0, c1, c2) = (Low(block), Low(Op(Arith.Shr, block, Constant(u64, 32))), Constant(u32, 0));
            } else {
                (c0, c1, c2) = (block, Low(tick), Low(Op(Arith.Shr, tick, Constant(u64, 32))));
            }
            for (var round = 0; round < Philox.Rounds; round++) {
                if (round > 0) {
                    (k0, k1) = (Op(Arith.Add, k0, Constant(u32, Philox.W0), Mode.Wrap), Op(Arith.Add, k1, Constant(u32, Philox.W1), Mode.Wrap));
                }
                // Each product of two u32 fits a u64; its high and low halves feed the next round.
                var p0 = Op(Arith.Mul, Wide(c0), Constant(u64, Philox.M0), Mode.Wrap);
                var p1 = Op(Arith.Mul, Wide(c2), Constant(u64, Philox.M1), Mode.Wrap);
                (c0, c1, c2, c3) = (Op(Arith.Xor, Op(Arith.Xor, Low(Op(Arith.Shr, p1, Constant(u64, 32))), c1), k0), Low(p1),
                    Op(Arith.Xor, Op(Arith.Xor, Low(Op(Arith.Shr, p0, Constant(u64, 32))), c3), k1), Low(p0));
            }
            if (word is { } known) {
                return known switch { 0 => c0, 1 => c1, 2 => c2, _ => c3 };
            }
            var lane = Low(Op(Arith.And, j, Constant(j.Type, 3)));
            Value Holds(uint bit) {
                var masked = Op(Arith.And, lane, Constant(u32, bit));
                return Emit(v => new Compare(v, Cmp.Ne, masked, Constant(u32, 0)), "t", PType.Bool);
            }
            var odd = Holds(1);
            Value Pick(Value cond, Value a, Value b) => Emit(v => new Select(v, cond, a, b), "word", u32);
            return Pick(Holds(2), Pick(odd, c3, c2), Pick(odd, c1, c0));
        }

        /// <summary>
        /// Parses <paramref name="index"/> as <c>c + Σ 4 aₓ x</c> over integer variables of its own type and returns its block
        /// (<c>⌊c / 4⌋ + Σ aₓ x</c> modulo the type width) and word (<c>c &amp; 3</c>), or <see langword="null"/> for another form.
        /// </summary>
        /// <remarks>Because the checker proved the index fits its type, the computed block is exact (<c>spec/arithmetic.md</c> §4).</remarks>
        (Value Block, int Word)? Quarters(Expr index, PType type) {
            if (Reading(index, index.Type, 0) is not var (constant, terms) || terms.Any(t => !(t.Step % 4).IsZero)) {
                return null;
            }
            var bits = (BigInteger.One << (type.Kind.Size * 8)) - 1;
            UInt128 Wrapped(BigInteger x) => (UInt128)(x & bits);
            var floor = BigInteger.DivRem(constant, 4) is (var q, var r) && r.Sign < 0 ? q - 1 : q;
            var block = Constant(type, Wrapped(floor));
            foreach (var (atom, step) in terms) {
                var scaled = Emit(v => new Binary(v, Arith.Mul, Mode.Wrap, One(atom), Constant(type, Wrapped(step / 4))), "t", type);
                block = Emit(v => new Binary(v, Arith.Add, Mode.Wrap, block, scaled), "t", type);
            }
            return (block, (int)(constant & 3));
        }

        /// <summary>Parses <paramref name="e"/> as an integer constant plus integer multiples of reads of variables of type <paramref name="type"/>.</summary>
        static (BigInteger Constant, List<(Expr Atom, BigInteger Step)> Terms)? Reading(Expr e, Ty type, int depth) {
            if (depth > 64 || e.Type.Scalar is not { IsInt: true }) {
                return null;
            }
            if (e.Range.Low == e.Range.High) {
                return (e.Range.Low, []);
            }
            switch (e) {
                case Read { Place: { Leaf: 0, Lane: -1 } place } when e.Type == type && place.Count == place.Root.Type.Leaves.Count():
                    return (0, [(e, BigInteger.One)]);
                case Cast { Op: ConvertOp.Convert } c:
                    return Reading(c.A, type, depth + 1);
                case Retyped r:
                    return Reading(r.A, type, depth + 1);
                case Vouched v:
                    return Reading(v.At, type, depth + 1);
                case Operate { Mode: Mode.Proved, Op: Arith.Add or Arith.Sub } o when Reading(o.A, type, depth + 1) is var (ac, at) && Reading(o.B, type, depth + 1) is var (bc, bt):
                    var sign = o.Op == Arith.Add ? 1 : -1;
                    return (ac + sign * bc, [.. at, .. bt.Select(t => (t.Atom, sign * t.Step))]);
                case Operate { Mode: Mode.Proved, Op: Arith.Mul or Arith.Shl } o when Reading(o.A, type, depth + 1) is var (ac, at) && Reading(o.B, type, depth + 1) is var (bc, bt):
                    if (o.Op == Arith.Shl) {
                        return bt.Count == 0 && bc >= 0 && bc < 64 ? (ac << (int)bc, [.. at.Select(t => (t.Atom, t.Step << (int)bc))]) : null;
                    }
                    return at.Count == 0 ? (ac * bc, [.. bt.Select(t => (t.Atom, t.Step * ac))]) : bt.Count == 0 ? (ac * bc, [.. at.Select(t => (t.Atom, t.Step * bc))]) : null;
                default:
                    return null;
            }
        }
    }
}
