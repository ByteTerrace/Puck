using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>
/// Combines nearby machine operations before register allocation to exploit x86-64 instruction forms.
/// </summary>
/// <remarks>
/// Folds loads into consuming operands, <c>and</c> into flag tests, and load-op-store sequences into read-modify-write memory ops
/// (Davidson and Fraser, <i>Code Selection through Object Code Optimization</i>, TOPLAS 1984). Loads sink only to their sole use.
/// A load without a table lookup proof cannot cross any of the following.
/// <list type="bullet">
/// <item>stores, calls, or atomics that could alias the address;</item>
/// <item>in node code, other loads whose order other threads can observe (spec/pir.md §3.4);</item>
/// <item>labels, or writes to any register forming the load's address.</item>
/// </list>
/// </remarks>
static class Joins {
    /// <summary>Maximum backward scan window for folding a defining operation into its consumer, keeping analysis linear.</summary>
    const int Reach = 48;

    public static void Run(MachineFunction f, bool ordered) {
        var ops = f.Operations;
        var uses = new int[f.IsFloat.Count];
        foreach (var o in ops) {
            foreach (var u in o.Uses) {
                if (u.IsRegister) {
                    uses[u.Register]++;
                }
            }
        }
        var gone = new HashSet<Operation>();
        Unread(ops, uses, gone);
        // Scan backward so a load already sinks to its use before earlier loads test whether they may cross it.
        for (var at = ops.Count - 1; at >= 0; at--) {
            if (gone.Contains(ops[at])) {
                continue;
            }
            Test(at);
            Round(at);
            Accumulate(at);
            Update(at);
            Without(at);
            Halved(at);
            Counted(at);
            foreach (var (slot, swap) in Slots(ops[at])) {
                Take(at, slot, swap);
            }
        }
        ops.RemoveAll(gone.Contains);

        // Find the single-use producer within `Reach`, stopping at labels, unconditional jumps, returns and faults.
        int? Giver(int at, Operand o) {
            if (!o.IsRegister || uses[o.Register] != 1) {
                return null;
            }
            for (var i = at - 1; i >= 0 && i >= at - Reach; i--) {
                if (gone.Contains(ops[i])) {
                    continue;
                }
                if (ops[i].Defines.Contains(o.Register)) {
                    return i;
                }
                if (ops[i].Code is Code.Label or Code.Jump or Code.Return or Code.Fault) {
                    return null;
                }
            }
            return null;
        }

        // Check register and memory dependencies from `from` to `to`. Ignore `but` only for memory ordering.
        bool Passes(int from, int to, int but = -1) {
            var (registers, changes) = (Registers(ops[from]), Reads(ops[from]));
            for (var i = from + 1; i < to; i++) {
                var o = ops[i];
                if (changes && i != but && !gone.Contains(o) && (Writes(o) || ordered && Reads(o)) || o.Defines.Any(registers.Contains)) {
                    return false;
                }
            }
            return true;
        }

        void Test(int at) {
            var o = ops[at];
            if (o.Code is not (Code.JumpUnless or Code.Select or Code.Compare) || o.Tests || o.Cmp is not (Cmp.Eq or Cmp.Ne) || o.Compares == Kind.Float32 || Selector.Wide(o.Compares)
                || o.Uses[1] is not { IsConstant: true, Constant: 0 } || Giver(at, o.Uses[0]) is not { } i || ops[i] is not { Code: Code.Arith, Arith: Arith.And, Defines.Length: 1 } and
                || and.Uses[0].IsConstant && and.Uses[1].IsConstant) {
                return;
            }
            for (var k = i + 1; k < at; k++) {
                if (ops[k].Defines.Any(d => and.Uses.Contains(Operand.Reg(d)))) {
                    return;
                }
            }
            var (x, y) = and.Uses[0].IsConstant ? (and.Uses[1], and.Uses[0]) : (and.Uses[0], and.Uses[1]);
            gone.Add(and);
            ops[at] = o.With([x, y, .. o.Uses[2..]], tests: and.Kind);
        }

        // Fold rounding bias + retained tie bit into `bt` + two `adc`s. An odd offset inverts the bit, emitted as `sbb`.
        void Round(int at) {
            RoundWord(at);
            var pair = ops[at];
            if (pair is not { Code: Code.Arith, Kind: Kind.I128, Arith: Arith.Add, Uses.Length: 4 }
                || pair.Uses[3] != Operand.Const(0) || Giver(at, pair.Uses[2]) is not { } plus
                || ops[plus] is not { Code: Code.Arith, Kind: Kind.U64, Arith: Arith.Add, Mode: not Mode.Sat } bias
                || !bias.Uses[1].IsConstant || Giver(plus, bias.Uses[0]) is not { } bit) return;
            var invert = ops[bit] is { Code: Code.Arith, Kind: Kind.U64, Arith: Arith.Xor } xor && xor.Uses[1] == Operand.Const(1);
            var mask = invert ? Giver(bit, ops[bit].Uses[0]) : bit;
            if (mask is not { } m || ops[m] is not { Code: Code.Arith, Kind: Kind.U64, Arith: Arith.And } and
                || and.Uses[1] != Operand.Const(1) || Giver(m, and.Uses[0]) is not { } shr
                || ops[shr] is not { Code: Code.Arith, Kind: Kind.U64, Arith: Arith.Shr } shift
                || shift.Uses[0] != pair.Uses[0] || shift.Uses[1] is not { IsConstant: true, Constant: > 0 and < 64 } count
                || bias.Uses[1].Constant != (1UL << ((int)count.Constant - 1)) - 1 || !Passes(shr, at)) return;
            gone.Add(bias);
            gone.Add(ops[bit]);
            gone.Add(and);
            gone.Add(shift);
            ops[at] = pair.With([pair.Uses[0], pair.Uses[1], bias.Uses[1], Operand.Const(0)]);
            ops[at].Number = (int)count.Constant * (invert ? -1 : 1);
        }

        // Fold 64-bit rounding bias + retained tie bit into `bt` + one `adc`.
        void RoundWord(int at) {
            var sum = ops[at];
            if (sum is not { Code: Code.Arith, Kind: Kind.I64 or Kind.U64, Arith: Arith.Add, Mode: not Mode.Sat }
                || Giver(at, sum.Uses[0]) is not { } plus || Giver(at, sum.Uses[1]) is not { } mask
                || ops[plus] is not { Code: Code.Arith, Arith: Arith.Add, Mode: not Mode.Sat } bias || bias.Kind != sum.Kind || !bias.Uses[1].IsConstant
                || ops[mask] is not { Code: Code.Arith, Arith: Arith.And } and || and.Uses[1] != Operand.Const(1) || Giver(mask, and.Uses[0]) is not { } shr
                || ops[shr] is not { Code: Code.Arith, Kind: Kind.I64 or Kind.U64, Arith: Arith.Shr } shift
                || shift.Uses[0] != bias.Uses[0] || shift.Uses[1] is not { IsConstant: true, Constant: > 0 and < 64 } count
                || bias.Uses[1].Constant != (1UL << ((int)count.Constant - 1)) - 1 || !Passes(Math.Min(shr, plus), at)) return;
            gone.Add(bias);
            gone.Add(and);
            gone.Add(shift);
            ops[at] = sum.With([bias.Uses[0], bias.Uses[1]]);
            ops[at].Number = (int)count.Constant;
        }

        // Fuse a signed 64×64 product with its sole add/sub use before folding loads so the sum reads rdx:rax directly.
        void Accumulate(int at) {
            if (at == 0 || ops[at] is not { Code: Code.Arith, Kind: Kind.I128, Arith: Arith.Add or Arith.Sub,
                    Mode: not Mode.Sat, Number: 0, Uses.Length: 4 } sum
                || ops[at - 1] is not { Code: Code.MultiplyWide, Kind: Kind.I64 } product
                || gone.Contains(product)) return;
            var (lo, hi) = (product.Defines[0], product.Defines[1]);
            if (uses[lo] != 1 || uses[hi] != 1) return;
            var p = sum.Uses[2] == Operand.Reg(lo) ? 2 : 0;
            if (sum.Uses[p] != Operand.Reg(lo) || sum.Uses[p + 1] != Operand.Reg(hi) || p == 0 && sum.Arith == Arith.Sub) return;
            gone.Add(product);
            ops[at] = new Operation(Code.Accumulate, sum.Defines, [sum.Uses[2 - p], sum.Uses[3 - p], .. product.Uses]) {
                Kind = sum.Kind, Arith = sum.Arith, At = sum.At,
            };
        }

        void Update(int at) {
            var store = ops[at];
            if (store is not { Code: Code.Store, Swapped: false } || store.Kind == Kind.Float32 || store.Kind.Size == 2 || Giver(at, store.Uses[1]) is not { } i
                || ops[i] is not { Code: Code.Arith, Defines.Length: 1 } op || op.Mode == Mode.Sat || op.Kind is Kind.Float32 or Kind.Fixed64 or Kind.Fixed32 or Kind.Unit64
                || op.Arith is not (Arith.Add or Arith.Sub or Arith.And or Arith.Or or Arith.Xor)) {
                return;
            }
            foreach (var slot in op.Arith == Arith.Sub ? new[] { 0 } : [0, 1]) {
                var other = op.Uses[1 - slot];
                if (Giver(i, op.Uses[slot]) is not { } l || ops[l] is not { Code: Code.Load, Swapped: false } load || load.Kind.Size != store.Kind.Size
                    || (load.Uses[0].Scale, load.Uses[0].Past) != (store.Uses[0].Scale, store.Uses[0].Past) || !load.Uses[1..].SequenceEqual(store.Uses[2..])
                    || !Passes(l, at, i) || ops.Skip(i + 1).Take(at - i - 1).Any(o => other.IsRegister && o.Defines.Contains(other.Register))) {
                    continue;
                }
                gone.Add(load);
                gone.Add(op);
                ops[at] = new Operation(Code.Update, [], [store.Uses[0], other, .. store.Uses[2..]]) { Kind = store.Kind, Arith = op.Arith };
                return;
            }
        }

        // 32-bit operations ignore upper register bits, so strip redundant truncating conversions and widen wrapped i32 feeds.
        void Halved(int at) {
            static bool Adds(Operation o) => o is { Code: Code.Arith, Mode: not Mode.Sat, Arith: Arith.Add or Arith.Sub or Arith.Mul or Arith.And or Arith.Or or Arith.Xor };
            static bool Half(Kind k) => k is Kind.U32 or Kind.I32;
            static bool Cuts(Operation o) => o is { Code: Code.Convert, ConvertOp: ConvertOp.Wrap } && Half(o.Kind) && o.From is Kind.U32 or Kind.I32 or Kind.U64 or Kind.I64;
            if (!Cuts(ops[at]) && !(Adds(ops[at]) && (ops[at].Kind == Kind.U32 || ops[at] is { Kind: Kind.I32, Mode: Mode.Wrap }))) {
                return;
            }
            for (var slot = 0; slot < ops[at].Uses.Length; slot++) {
                if (Giver(at, ops[at].Uses[slot]) is not { } i) {
                    continue;
                }
                if (Cuts(ops[i]) && ops[i].Uses[0].IsRegister && !ops.Skip(i + 1).Take(at - i - 1).Any(x => x.Defines.Contains(ops[i].Uses[0].Register))) {
                    gone.Add(ops[i]);
                    var (uses, number) = (ops[at].Uses.ToArray(), ops[at].Number);
                    uses[slot--] = ops[i].Uses[0];
                    ops[at] = ops[at].With(uses);
                    ops[at].Number = number;
                } else if (Adds(ops[i]) && ops[i] is { Kind: Kind.I32, Mode: Mode.Wrap, Number: 0 } sum) {
                    ops[i] = new Operation(Code.Arith, sum.Defines, sum.Uses) { Kind = Kind.I64, Arith = sum.Arith, Mode = Mode.Wrap, At = sum.At };
                }
            }
        }

        // x86 shifts mask their count to 5 bits (32-bit) or 6 bits (64-bit); drop redundant masks.
        void Counted(int at) {
            if (ops[at] is { Code: Code.Arith, Arith: Arith.Shl or Arith.Shr } o && (o.Kind.Size == 8 || o.Kind == Kind.U32) && Giver(at, o.Uses[1]) is { } i
                && ops[i] is { Code: Code.Arith, Arith: Arith.And, Number: 0, Uses: [{ IsRegister: true } count, { IsConstant: true, Constant: var mask }] } && mask == (o.Kind.Size == 8 ? 63UL : 31)
                && !ops.Skip(i + 1).Take(at - i - 1).Any(x => x.Defines.Contains(count.Register))) {
                gone.Add(ops[i]);
                ops[at] = o.With([o.Uses[0], count]);
            }
        }

        // Fold `~a & b` into BMI1 `andn`.
        void Without(int at) {
            if (ops[at] is not { Code: Code.Arith, Arith: Arith.And, Number: 0, Kind: Kind.U64 or Kind.I64 or Kind.U32 } and || and.Uses.Any(u => u.IsConstant || u.IsMemory)) {
                return;
            }
            foreach (var slot in new[] { 0, 1 }) {
                if (Giver(at, and.Uses[slot]) is { } i && ops[i] is { Code: Code.Unary, UnaryOp: UnaryOp.Not } not && not.Kind == and.Kind && not.Uses[0].IsRegister
                    && !ops.Skip(i + 1).Take(at - i - 1).Any(o => o.Defines.Contains(not.Uses[0].Register))) {
                    gone.Add(not);
                    ops[at] = and.With([not.Uses[0], and.Uses[1 - slot]]);
                    ops[at].Number = 1;
                    return;
                }
            }
        }

        void Take(int at, int slot, bool swap) {
            var o = ops[at];
            if (swap && o.Uses[1].IsMemory || Giver(at, o.Uses[slot]) is not { } i || ops[i] is not { Code: Code.Load, Swapped: false } load || !Passes(i, at)) {
                return;
            }
            var (size, signed) = o.Takes;
            if (load.Kind.Size != size || load.Kind == Kind.Float32 || Selector.Signed(load.Kind) != signed && size < 8) {
                return;
            }
            var into = load.Uses[0];
            var operands = o.Uses.ToList();
            operands[slot] = Operand.Memory(operands.Count, into.Index is null ? null : operands.Count + 1, into.Scale, into.Past, into.IsLookup);
            operands.AddRange(load.Uses[1..]);
            gone.Add(load);
            if (swap) {
                (operands[0], operands[1]) = (operands[1], operands[0]);
            }
            ops[at] = o.With([.. operands], cmp: swap && o.Code != Code.Arith ? o.Cmp.Mirrored : o.Cmp);
        }
    }

    /// <summary>Removes operations whose defined registers have zero remaining uses and trims unread outputs from multi-result ops.</summary>
    static void Unread(List<Operation> ops, int[] uses, HashSet<Operation> gone) {
        for (var at = ops.Count - 1; at >= 0; at--) {
            var o = ops[at];
            if (o.Defines.Length == 0 || o.Code is Code.Parameters or Code.Call or Code.Atomic or Code.Turn || o.Defines.All(d => uses[d] > 0)) {
                continue;
            }
            if (o.Code == Code.Moves) {
                var kept = Enumerable.Range(0, o.Defines.Length).Where(k => uses[o.Defines[k]] > 0).ToArray();
                foreach (var k in Enumerable.Range(0, o.Defines.Length).Except(kept)) {
                    Drop(o.Uses[k]);
                }
                if (kept.Length == 0) {
                    gone.Add(o);
                } else {
                    ops[at] = new Operation(Code.Moves, [.. kept.Select(k => o.Defines[k])], [.. kept.Select(k => o.Uses[k])]);
                }
            } else if (o.Code is Code.Divide or Code.MultiplyCarryless && o.Defines.Any(d => uses[d] > 0)) {
                var read = o.Defines.Where(d => uses[d] > 0).ToArray();
                ops[at] = new Operation(o.Code, read, o.Uses) { Kind = o.Kind, Mode = o.Mode, At = o.At, Bits = o.Bits, Number = Enumerable.Range(0, o.Defines.Length).Where(k => uses[o.Defines[k]] == 0).Sum(k => 1 << k) };
            } else if (o.Defines.All(d => uses[d] == 0)) {
                gone.Add(o);
                foreach (var u in o.Uses) {
                    Drop(u);
                }
            }
        }
        void Drop(Operand u) {
            if (u.IsRegister) {
                uses[u.Register]--;
            }
        }
    }

    /// <summary>Returns the set of virtual registers read by <paramref name="o"/>.</summary>
    static HashSet<int> Registers(Operation o) => [.. o.Uses.Where(u => u.IsRegister).Select(u => u.Register)];

    static bool Writes(Operation o) => o.Code is Code.Store or Code.Update or Code.Atomic or Code.Call or Code.Buffer || o is { Code: Code.Packed, PackedOp: PackedOp.Store };

    /// <summary>Tests for non-table reads. Only <c>lookup</c> proves the whole read stays in a constant table. A raw table address can reach other memory.</summary>
    static bool Reads(Operation o) => o.Uses.Any(u => u.IsMemory && !u.IsLookup);

    /// <summary>
    /// Returns foldable memory-operand slots for <paramref name="o"/> (highest slot first) and whether operands must swap to fold.
    /// For ordinary integer ALU operations beside a constant, prefer a separate load and an immediate.
    /// </summary>
    static (int Slot, bool Swap)[] Slots(Operation o) {
        // Only an operation with a kind has a size: labels, jumps and moves have none.
        bool Full() => o.Kind.Size == 8 && o.Kind != Kind.Bool || o.Kind == Kind.U32;
        return o.Code switch {
            Code.Arith when Selector.Wide(o.Kind) => o.Arith is Arith.Add or Arith.Sub ? [(3, false), (2, false)] : [],
            Code.Arith when o.Kind is Kind.Fixed64 or Kind.Unit64 => o.Arith switch {
                Arith.Add or Arith.Sub or Arith.Mul => [(1, false), (0, false)],
                Arith.Min or Arith.Max => [(0, false)],
                Arith.Div or Arith.Rem or Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr => [],
            },
            Code.Arith when o.Kind == Kind.Fixed32 => o.Arith is Arith.Add or Arith.Sub ? [(0, false)] : [],
            Code.Arith when o is { Arith: Arith.And, Number: 1 } => [(1, false)],
            Code.Arith when Full() && o.Mode != Mode.Sat && o.Arith is Arith.Add or Arith.Sub or Arith.Mul or Arith.And or Arith.Or or Arith.Xor
                => o.Uses[0].IsConstant || o.Uses[1].IsConstant ? [] : o.Arith == Arith.Sub ? [(1, false)] : [(1, false), (0, true)],
            Code.MultiplyWide => [(1, false), (0, false)],
            Code.Checksum => [(1, false)],
            Code.Carry => o.Arith == Arith.Add ? [(1, false), (0, true)] : [(1, false)],
            Code.Convert => o.From == Kind.Float32 || Selector.Wide(o.From) ? [] : [(0, false)],
            Code.Compare or Code.JumpUnless or Code.Select when o.Compares != Kind.Float32 && !Selector.Wide(o.Compares) => o.Compares.Size switch {
                1 => o.Uses[1].IsConstant ? [(0, false)] : [],
                2 => [],
                _ => o.Uses[1].IsConstant ? [(0, false)] : [(1, false), (0, true)],
            },
            Code.Arith or Code.Compare or Code.JumpUnless or Code.Select => [],
            Code.Label or Code.Jump or Code.Turn or Code.Moves or Code.Parameters or Code.Return or Code.Call or Code.Unary or Code.Load or Code.Store or Code.Update
                or Code.Atomic or Code.Address or Code.AddressOf or Code.Buffer or Code.Divide or Code.MultiplyCarryless or Code.Deposit or Code.Extract or Code.Packed or Code.Xcr0 or Code.Fault
                or Code.Accumulate => [],
        };
    }
}
