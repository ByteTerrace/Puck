using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>What a <see cref="Code.Packed"/> operation does to four u32 side by side in an xmm register; <see cref="Operation.Number"/> is its immediate.</summary>
public enum PackedOp : byte {
    Constant, Add, Sub, Mul, And, Or, Xor, Min, Max, ShiftLeft, ShiftRight, Not, SwapBytes, Load, Store,
    /// <summary>One lane out, one lane in, one value in all four, and four values in order.</summary>
    Lane, Insert, Broadcast, Build,
    /// <summary>Any lanes of one register; the lanes a run apart across two; two lanes of each of two.</summary>
    Shuffle, Align, Halves,
    Select,
    /// <summary>The SHA extensions' three, and what cpuid leaves in its four registers.</summary>
    Rnds2, Msg1, Msg2, CpuId, CpuLane,
}

/// <summary>
/// A CPU <c>vec4&lt;u32&gt;</c> is one xmm register (SSE4.1, below x86-64-v3's floor), since the operations made for it take it
/// whole; every other vector stays its lanes. An operation the processor has no form of goes lane by lane and comes back.
/// A vector of four lanes just read from one or two others is a shuffle, and those reads are never made.
/// </summary>
public sealed partial class Selector {
    public static bool Packed(PType t) => t is { Kind: Kind.U32, Lanes: 4 };

    /// <summary>Where each lane that was read from a packed value came from.</summary>
    readonly Dictionary<string, (Value Vector, int Lane)> taken = new(StringComparer.Ordinal);
    /// <summary>How many of a lane's uses a shuffle takes from the vector itself.</summary>
    readonly Dictionary<string, int> shuffled = new(StringComparer.Ordinal);

    void FindShuffles(Region r) {
        foreach (var i in Rewrite.All(r)) {
            if (i is Extract e && Packed(e.Vector.Type)) {
                taken.Add(e.Result.Name, (e.Vector, e.Lane));
            }
        }
        foreach (var c in Rewrite.All(r).OfType<Construct>().Where(c => Packed(c.Result.Type) && ShuffleOf(c) is not null)) {
            foreach (var p in c.Parts) {
                shuffled[p.Name] = shuffled.GetValueOrDefault(p.Name) + 1;
            }
        }
    }

    /// <summary>The one instruction that puts these lanes together, or null when it takes more.</summary>
    (PackedOp Op, int Immediate, Value A, Value? B)? ShuffleOf(Construct c) {
        if (c.Parts.Any(p => !taken.ContainsKey(p.Name))) {
            return null;
        }
        var from = c.Parts.Select(p => taken[p.Name]).ToArray();
        var all = from[0].Lane | from[1].Lane << 2 | from[2].Lane << 4 | from[3].Lane << 6;
        var (a, b) = (from[0].Vector, from[3].Vector);
        if (from.All(x => x.Vector.Name == a.Name)) {
            return (PackedOp.Shuffle, all, a, null);
        }
        if (from[1].Vector.Name == a.Name && from[2].Vector.Name == b.Name) {
            return (PackedOp.Halves, all, a, b);
        }
        var first = from[0].Lane;
        return Enumerable.Range(0, 4).All(k => from[k] == (first + k < 4 ? (a, first + k) : (b, first + k - 4))) ? (PackedOp.Align, 4 * first, a, b) : null;
    }

    Operand Pack(PackedOp op, int immediate, params Operand[] uses) {
        var d = made.NewPacked();
        Add(new Operation(Code.Packed, [d], uses) { PackedOp = op, Number = immediate, Kind = Kind.U32 });
        return Operand.Reg(d);
    }

    // A processor query and reads of its words have to work before we know whether SSE4.1 is available.
    HashSet<int>? cpuResults;

    Operand LaneOf(Operand packed, int lane) {
        var d = made.New(Kind.U32);
        var op = lane != 0 && cpuResults?.Contains(packed.Register) == true ? PackedOp.CpuLane : PackedOp.Lane;
        Add(new Operation(Code.Packed, [d], [packed]) { PackedOp = op, Number = lane, Kind = Kind.U32 });
        return Operand.Reg(d);
    }

    /// <summary>A value's registers one scalar each: what a call, a return and an operation without a packed form take.</summary>
    Operand[] Scalars(Value v) => Packed(v.Type) ? [.. Enumerable.Range(0, 4).Select(k => LaneOf(One(v), k))] : Of(v);

    /// <summary>A value as four lanes: its own register, or a scalar in each.</summary>
    Operand Whole(Value v) => Packed(v.Type) ? One(v) : Pack(PackedOp.Broadcast, 0, One(v));

    static PackedOp? PackedForm(Arith op) => op switch {
        Arith.Add => PackedOp.Add, Arith.Sub => PackedOp.Sub, Arith.Mul => PackedOp.Mul, Arith.And => PackedOp.And, Arith.Or => PackedOp.Or, Arith.Xor => PackedOp.Xor,
        Arith.Min => PackedOp.Min, Arith.Max => PackedOp.Max, Arith.Shl => PackedOp.ShiftLeft, Arith.Shr => PackedOp.ShiftRight, _ => null,
    };

    /// <summary>Selects an instruction that takes or gives a packed value; false leaves it to the scalar selection, which then sees no lane of one.</summary>
    bool SelectPacked(Instr instr) {
        void Give(Value v, Operand packed) => values[v.Name] = [packed];
        switch (instr) {
            case Const c when Packed(c.Result.Type):
                Give(c.Result, Pack(PackedOp.Constant, 0, Operand.Const((ulong)(c.Lanes[0] | c.Lanes[1] << 32)), Operand.Const((ulong)(c.Lanes[2] | c.Lanes[3] << 32))));
                return true;
            case Binary b when Packed(b.Result.Type): {
                var shift = b.Op is Arith.Shl or Arith.Shr;
                if (b.Mode != Mode.Sat && PackedForm(b.Op) is { } op && (!shift || (!b.B.Type.IsVector && One(b.B).IsConstant))) {
                    Give(b.Result, shift ? Pack(op, (int)One(b.B).Constant, Whole(b.A)) : Pack(op, 0, Whole(b.A), Whole(b.B)));
                    return true;
                }
                var (x, y) = (Scalars(b.A), Scalars(b.B));
                Give(b.Result, Pack(PackedOp.Build, 0, [.. Enumerable.Range(0, 4).Select(k => {
                    var d = made.New(Kind.U32);
                    Add(new Operation(Code.Arith, [d], [Lane(x, k), Lane(y, k)]) { Arith = b.Op, Mode = b.Mode, Kind = Kind.U32 });
                    return Operand.Reg(d);
                })]));
                return true;
            }
            case Unary u when Packed(u.A.Type):
                Give(u.Result, Pack(u.Op == UnaryOp.Bswap ? PackedOp.SwapBytes : PackedOp.Not, 0, One(u.A)));
                return true;
            case Select s when Packed(s.Result.Type):
                Give(s.Result, Pack(PackedOp.Select, 0, One(s.Cond), One(s.A), One(s.B)));
                return true;
            case Clamp c when Packed(c.Result.Type):
                Give(c.Result, Pack(PackedOp.Min, 0, Pack(PackedOp.Max, 0, One(c.X), One(c.Lo)), One(c.Hi)));
                return true;
            case Conversion c when Packed(c.A.Type) || Packed(c.Result.Type): {
                var (x, to) = (Scalars(c.A), c.Result.Type.Element);
                var lanes = x.Select(one => {
                    var d = made.New(to.Kind);
                    Add(new Operation(Code.Convert, [d], [one]) { ConvertOp = c.Op, From = c.A.Type.Kind, Kind = to.Kind });
                    return Operand.Reg(d);
                });
                if (Wide(c.A.Type.Kind) || Wide(to.Kind)) {
                    lanes = Enumerable.Range(0, 4).SelectMany(k => wide.Convert(c.Op, c.A.Type.Kind, to.Kind, Wide(c.A.Type.Kind) ? WideLane(c.A, k) : [x[k]]));
                } else if (c.Op == ConvertOp.Convert && c.A.Type.IsInt && to.IsInt) {
                    lanes = x;  // A widening keeps its register: it is extended already.
                }
                values[c.Result.Name] = Packed(c.Result.Type) ? [Pack(PackedOp.Build, 0, [.. lanes])] : [.. lanes];
                return true;
            }
            case Construct c when Packed(c.Result.Type):
                Give(c.Result, ShuffleOf(c) is not { } how ? Pack(PackedOp.Build, 0, [.. c.Parts.Select(One)])
                    : how is (PackedOp.Shuffle, 0b11_10_01_00, _, _) ? One(how.A) : how.B is null ? Pack(how.Op, how.Immediate, One(how.A)) : Pack(how.Op, how.Immediate, One(how.A), One(how.B)));
                return true;
            case Extract e when Packed(e.Vector.Type):
                if (shuffled.GetValueOrDefault(e.Result.Name) < useCounts.GetValueOrDefault(e.Result.Name)) {
                    values[e.Result.Name] = [LaneOf(One(e.Vector), e.Lane)];
                }
                return true;
            case Insert i when Packed(i.Vector.Type):
                Give(i.Result, Pack(PackedOp.Insert, i.Lane, One(i.Vector), One(i.Part)));
                return true;
            case Load l when Packed(l.Result.Type):
                Give(l.Result, Pack(PackedOp.Load, 0, Memory(At(l.Address), l.Offset)));
                return true;
            case Pir.Store s when Packed(s.Stored.Type):
                Add(new Operation(Code.Packed, [], Memory(At(s.Address), s.Offset, One(s.Stored))) { PackedOp = PackedOp.Store, Kind = Kind.U32 });
                return true;
            case Sha256Step h:
                Give(h.Result, Pack(h.Op switch { Sha256Op.Rnds2 => PackedOp.Rnds2, Sha256Op.Msg1 => PackedOp.Msg1, _ => PackedOp.Msg2 }, 0, [.. h.Words.Select(One)]));
                return true;
            case CpuId c:
                Give(c.Result, Pack(PackedOp.CpuId, 0, One(c.Leaf), One(c.Subleaf)));
                (cpuResults ??= []).Add(One(c.Result).Register);
                return true;
            default:
                return false;
        }
    }
}

public sealed partial class Emitter {
    const Xmm X14 = Xmm.X14, X15 = Xmm.X15;

    Xmm ReadPacked(Operand o, Xmm scratch) => Read(o, scratch);
    Xmm TargetPacked(int define) => homes.Homes[define].InRegister ? (Xmm)homes.Homes[define].Number : X14;
    bool In(Operand o, Xmm r) => o.IsRegister && HomeOf(o) is { InRegister: true } h && (Xmm)h.Number == r;
    void Into(Xmm d, Operand o) => ParallelMove.Emit(a, [(Spot.Of(d), SpotOf(o))]);

    /// <summary>One operation on four u32. Each makes its result in the register it lives in, unless an operand it still reads is there.</summary>
    void Packed(Operation o) {
        var u = o.Uses;
        switch (o.PackedOp) {
            case PackedOp.Load: {
                var d = TargetPacked(o.Defines[0]);
                a.LoadAll(d, At(u[0]));
                Write(o.Defines[0], d);
                return;
            }
            case PackedOp.Store:
                a.StoreAll(At(u[0]), ReadPacked(u[1], X14));
                return;
            case PackedOp.CpuLane:
                a.Shuffle(X14, ReadPacked(u[0], X14), o.Number);
                a.Move(Rax, X14);
                Write(o.Defines[0], Rax);
                return;
            case PackedOp.Lane: {
                var d = Target(o.Defines[0], Rax);
                a.Lane(d, ReadPacked(u[0], X14), o.Number);
                Write(o.Defines[0], d);
                return;
            }
            case PackedOp.Constant: {
                var d = TargetPacked(o.Defines[0]);
                if ((u[0].Constant | u[1].Constant) == 0) {
                    a.Zero(d);
                } else {
                    a.Move(R10, u[0].Constant);
                    a.MoveWord(d, R10);
                    if (u[0].Constant == u[1].Constant) {
                        a.Shuffle(d, d, 0b01_00_01_00);
                    } else {
                        a.Move(R10, u[1].Constant);
                        a.InsertWord(d, R10);
                    }
                }
                Write(o.Defines[0], d);
                return;
            }
            case PackedOp.Broadcast:
                a.Move(X14, Read(u[0], Rax));
                a.Shuffle(X14, X14, 0);
                Write(o.Defines[0], X14);
                return;
            case PackedOp.Build:
                a.Move(X14, Read(u[0], Rax));
                for (var k = 1; k < 4; k++) {
                    a.Insert(X14, Read(u[k], Rax), k);
                }
                Write(o.Defines[0], X14);
                return;
            case PackedOp.Shuffle: {
                var d = TargetPacked(o.Defines[0]);
                a.Shuffle(d, ReadPacked(u[0], X14), o.Number);
                Write(o.Defines[0], d);
                return;
            }
            case PackedOp.Rnds2: {
                // It reads its words from xmm0, which no value here lives in.
                Into(Xmm.X0, u[2]);
                Into(X14, u[0]);
                a.Sha256(0xCB, X14, ReadPacked(u[1], X15));
                Write(o.Defines[0], X14);
                return;
            }
            case PackedOp.CpuId:
                // It writes four registers: two are scratch, and the owners of the other two get them back.
                a.Move(R10, Gpr.Rbx);
                a.Move(R11, Gpr.Rcx);
                ParallelMove.Emit(a, [(Spot.Of(Rax), SpotOf(u[0])), (Spot.Of(Gpr.Rcx), SpotOf(u[1]))]);
                a.CpuId();
                // SSE2: interleave the low dwords in each pair, then the two low qwords.
                a.Move(X14, Rax);
                a.Move(X15, Gpr.Rbx);
                a.Packed(0x62, X14, X15); // punpckldq
                a.Move(X15, Gpr.Rcx);
                a.Move(Xmm.X0, Rdx);
                a.Packed(0x62, X15, Xmm.X0);
                a.Packed(0x6C, X14, X15); // punpcklqdq
                a.Move(Gpr.Rbx, R10);
                a.Move(Gpr.Rcx, R11);
                Write(o.Defines[0], X14);
                return;
            case PackedOp.Select: {
                var (other, done) = (a.NewLabel(), a.NewLabel());
                var c = Read(u[0], Rax);
                a.Test(c, c);
                a.Jump(Cc.Equal, other);
                Into(X14, u[1]);
                a.Jump(done);
                a.Bind(other);
                Into(X14, u[2]);
                a.Bind(done);
                Write(o.Defines[0], X14);
                return;
            }
        }
        // The rest change their first operand. An align's is the later one, whose lanes come out above.
        var (x, y) = o.PackedOp == PackedOp.Align ? (u[1], u[0]) : (u[0], u.Length > 1 ? u[1] : default);
        var to = TargetPacked(o.Defines[0]);
        if (u.Length > 1 && o.PackedOp != PackedOp.Insert && In(y, to) && !In(x, to)) {
            if (o.PackedOp is PackedOp.Add or PackedOp.Mul or PackedOp.And or PackedOp.Or or PackedOp.Xor or PackedOp.Min or PackedOp.Max) {
                (x, y) = (y, x);
            } else {
                to = X14;
            }
        }
        Into(to, x);
        switch (o.PackedOp) {
            case PackedOp.ShiftLeft: a.ShiftLanes(to, o.Number, true); break;
            case PackedOp.ShiftRight: a.ShiftLanes(to, o.Number, false); break;
            case PackedOp.Not:
                a.Packed(0x76, X15, X15);  // each lane equals itself, so each bit is one
                a.Packed(0xEF, to, X15);
                break;
            case PackedOp.SwapBytes:
                a.Move(R10, 0x0405060700010203);
                a.MoveWord(X15, R10);
                a.Move(R10, 0x0C0D0E0F08090A0B);
                a.InsertWord(X15, R10);
                a.Packed(0x3800, to, X15);
                break;
            case PackedOp.Insert: a.Insert(to, Read(u[1], Rax), o.Number); break;
            case PackedOp.Msg1: a.Sha256(0xCC, to, ReadPacked(y, X15)); break;
            case PackedOp.Msg2: a.Sha256(0xCD, to, ReadPacked(y, X15)); break;
            case PackedOp.Align: a.Align(to, ReadPacked(y, X15), o.Number); break;
            case PackedOp.Halves: a.Halves(to, ReadPacked(y, X15), o.Number); break;
            default:
                a.Packed(o.PackedOp switch {
                    PackedOp.Add => 0xFE, PackedOp.Sub => 0xFA, PackedOp.Mul => 0x3840, PackedOp.And => 0xDB, PackedOp.Or => 0xEB, PackedOp.Xor => 0xEF, PackedOp.Min => 0x383B, _ => 0x383F,
                }, to, ReadPacked(y, X15));
                break;
        }
        Write(o.Defines[0], to);
    }
}
