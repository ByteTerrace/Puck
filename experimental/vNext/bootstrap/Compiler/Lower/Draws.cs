using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

public sealed partial class Lowering {
    sealed partial class Body {
        /// <summary>Lowers a random draw to the ten Philox4x32-10 rounds of its block and picks word <c>j &amp; 3</c> (spec/arithmetic.md §4).</summary>
        /// <remarks>
        /// The instance's draw words and the tick come from the TickEnv; the source's words are constants. Equal blocks are equal
        /// values, so draws that share <c>j &gt;&gt; 2</c> can share one block.
        /// </remarks>
        Value Drawn(Draw draw) {
            var env = Env ?? throw new InvalidOperationException($"`{function.Name}` draws without a TickEnv; only `begin` and `tick` draw.");
            var (u32, u64) = (PType.U32, PType.Of(Kind.U64));
            var j = One(draw.Index);
            Value Op(Arith op, Value a, Value b, Mode mode = Mode.Proved) => Emit(v => new Binary(v, op, mode, a, b), "t", a.Type);
            Value Low(Value x) => x.Type == u32 ? x : Emit(v => new Conversion(v, ConvertOp.Wrap, x), "t", u32);
            Value Wide(Value x) => Emit(v => new Conversion(v, ConvertOp.Convert, x), "t", u64);
            Value Word(int offset) => Emit(v => new Load(v, env, offset), "d", u32);
            var (e0, e1, e2) = Philox.Source(draw.Source.Root, draw.Source.Timeless ? "" : function.Name);
            var k0 = Op(Arith.Xor, Word(16), Constant(u32, e0));
            var k1 = Op(Arith.Xor, Word(20), Constant(u32, e1));
            var c3 = Op(Arith.Xor, Word(24), Constant(u32, e2));
            Value c0, c1, c2;
            if (draw.Source.Timeless) {
                var block = Op(Arith.Shr, j, Constant(u64, 2));
                (c0, c1, c2) = (Low(block), Low(Op(Arith.Shr, block, Constant(u64, 32))), Constant(u32, 0));
            } else {
                var tick = Emit(v => new Load(v, env, 0), "tick", u64);
                (c0, c1, c2) = (Op(Arith.Shr, j, Constant(u32, 2)), Low(tick), Low(Op(Arith.Shr, tick, Constant(u64, 32))));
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
            var lane = Low(Op(Arith.And, j, Constant(j.Type, 3)));
            Value Holds(uint bit) {
                var masked = Op(Arith.And, lane, Constant(u32, bit));
                return Emit(v => new Compare(v, Cmp.Ne, masked, Constant(u32, 0)), "t", PType.Bool);
            }
            var odd = Holds(1);
            Value Pick(Value cond, Value a, Value b) => Emit(v => new Select(v, cond, a, b), "word", u32);
            return Pick(Holds(2), Pick(odd, c3, c2), Pick(odd, c1, c0));
        }
    }
}
