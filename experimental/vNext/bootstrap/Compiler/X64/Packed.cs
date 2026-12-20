using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>What a <see cref="Code.Packed"/> operation does to four u32 in an xmm register, or four u64 in a ymm; <see cref="Operation.Number"/> is its immediate.</summary>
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
/// A CPU <c>u32x4</c> is one xmm register and a <c>u64x4</c> one ymm (SSE4.1 and AVX2, in x86-64-v3), since the operations
/// made for them take them whole; every other vector stays its lanes. An operation the processor has no form of goes lane by
/// lane and comes back; of a <c>u64x4</c> the language asks for none (spec/lang.md §4). A vector of four lanes just read from
/// one or two others is a shuffle, and those reads are never made.
/// </summary>
public sealed partial class Selector {
    public static bool Packed(PType t) => t is { Kind: Kind.U32 or Kind.U64, Lanes: 4 };

    /// <summary>Where each lane that was read from a packed value came from.</summary>
    readonly Dictionary<string, (Value Vector, int Lane)> taken = new(StringComparer.Ordinal);
    /// <summary>How many of a lane's uses a shuffle takes from the vector itself.</summary>
    readonly Dictionary<string, int> shuffled = new(StringComparer.Ordinal);

    void FindShuffles(Region r) {
        foreach (var i in Rewrite.All(r)) {
            if (i is Extract e && Packed(e.Vector.Type)) {
                taken.Add(e.Result.Name, (e.Vector, e.Lane));
            }
            if (i is Binary { B.Type.IsVector: false } b && b.Op is Arith.And or Arith.Shr) {
                narrowed.Add(b.Result.Name, b);
            }
        }
        foreach (var c in Rewrite.All(r).OfType<Construct>().Where(c => Packed(c.Result.Type) && ShuffleOf(c) is not null)) {
            foreach (var p in c.Parts) {
                shuffled[p.Name] = shuffled.GetValueOrDefault(p.Name) + 1;
            }
        }
        FindTests(r);
        foreach (var b in Rewrite.All(r).OfType<Binary>().Where(IsHalves)) {
            foreach (var v in b.Uses.Where(v => Low(v) != v)) {
                var low = Low(v)!;
                useCounts[low.Name]++;
                for (var at = v; at.Name != low.Name && --useCounts[at.Name] == 0; at = narrowed[at.Name].A) {
                    unmade.Add(at.Name);
                }
            }
        }
    }

    /// <summary>The compares that ask whether any bit of a packed value is set, with that value: its four lanes joined by or, against zero.</summary>
    readonly Dictionary<string, Value> tested = new(StringComparer.Ordinal);

    void FindTests(Region r) {
        var joined = Rewrite.All(r).OfType<Binary>().Where(b => b is { Op: Arith.Or, Result.Type.IsVector: false }).ToDictionary(b => b.Result.Name, StringComparer.Ordinal);
        foreach (var c in Rewrite.All(r).OfType<Compare>().Where(c => c.Op is Cmp.Eq or Cmp.Ne && Constant(c.B) == 0)) {
            var (ors, lanes) = (new List<string>(), new List<string>());
            void Take(Value v) {
                if (useCounts[v.Name] == 1 && joined.TryGetValue(v.Name, out var or)) {
                    ors.Add(v.Name);
                    Take(or.A);
                    Take(or.B);
                } else {
                    lanes.Add(v.Name);
                }
            }
            Take(c.A);
            if (lanes.Count == 4 && lanes.All(taken.ContainsKey) && lanes.Select(l => taken[l]).ToArray() is var of && of.All(l => l.Vector == of[0].Vector) && of.Sum(l => 1 << l.Lane) == 15) {
                tested.Add(c.Result.Name, of[0].Vector);
                unmade.UnionWith(ors);
                foreach (var l in lanes) {
                    shuffled[l] = shuffled.GetValueOrDefault(l) + 1;
                }
            }
        }
    }

    /// <summary>What was masked or shifted right by one number, by its name; and those of them that only products read, which read past them.</summary>
    readonly Dictionary<string, Binary> narrowed = new(StringComparer.Ordinal);
    readonly HashSet<string> unmade = new(StringComparer.Ordinal);

    /// <summary>A value whose low half of each word is the whole of this one's word, or null where none is known: what a mask masks, or itself.</summary>
    Value? Low(Value v) => constants.GetValueOrDefault(v.Name) is { } c ? c.All(x => x <= uint.MaxValue) ? v : null
        : narrowed.GetValueOrDefault(v.Name) is not { } b || Constant(b.B) is not { } by ? null
        : b.Op == Arith.Shr ? by >= 32 ? v : null
        : by == uint.MaxValue ? Low(b.A) ?? b.A : by < uint.MaxValue ? v : null;

    /// <summary>A product of four u64 that are each below 2^32, which is one instruction.</summary>
    bool IsHalves(Binary b) => b is { Op: Arith.Mul, Result.Type: { Kind: Kind.U64, Lanes: 4 } } && b.Mode != Mode.Sat && Low(b.A) is not null && Low(b.B) is not null;

    /// <summary>The one instruction that puts these lanes together, or null when it takes more.</summary>
    (PackedOp Op, int Immediate, Value A, Value? B)? ShuffleOf(Construct c) {
        if (c.Parts.Any(p => !taken.ContainsKey(p.Name) || taken[p.Name].Vector.Type != c.Result.Type)) {
            return null;
        }
        var from = c.Parts.Select(p => taken[p.Name]).ToArray();
        var all = from[0].Lane | from[1].Lane << 2 | from[2].Lane << 4 | from[3].Lane << 6;
        var (a, b) = (from[0].Vector, from[3].Vector);
        if (from.All(x => x.Vector.Name == a.Name)) {
            return (PackedOp.Shuffle, all, a, null);
        }
        if (c.Result.Type.Kind == Kind.U64) {
            return null;
        }
        if (from[1].Vector.Name == a.Name && from[2].Vector.Name == b.Name) {
            return (PackedOp.Halves, all, a, b);
        }
        var first = from[0].Lane;
        return Enumerable.Range(0, 4).All(k => from[k] == (first + k < 4 ? (a, first + k) : (b, first + k - 4))) ? (PackedOp.Align, 4 * first, a, b) : null;
    }

    Operand Pack(Kind kind, PackedOp op, int immediate, params Operand[] uses) {
        var d = made.NewPacked(kind);
        Add(new Operation(Code.Packed, [d], uses) { PackedOp = op, Number = immediate, Kind = kind });
        return Operand.Reg(d);
    }

    // A processor query and reads of its words have to work before we know whether SSE4.1 is available.
    HashSet<int>? cpuResults;

    Operand LaneOf(Kind kind, Operand packed, int lane) {
        var d = made.New(kind);
        var op = lane != 0 && cpuResults?.Contains(packed.Register) == true ? PackedOp.CpuLane : PackedOp.Lane;
        Add(new Operation(Code.Packed, [d], [packed]) { PackedOp = op, Number = lane, Kind = kind });
        return Operand.Reg(d);
    }

    /// <summary>A value's registers one scalar each: what a call, a return and an operation without a packed form take.</summary>
    Operand[] Scalars(Value v) => Packed(v.Type) ? [.. Enumerable.Range(0, 4).Select(k => LaneOf(v.Type.Kind, One(v), k))] : Of(v);

    /// <summary>The scalars that are in all four lanes of a register already, on the way to here.</summary>
    readonly List<(Kind Kind, Operand Scalar, Operand Whole)> spread = [];

    /// <summary>A value as four lanes: its own register, or a scalar in each.</summary>
    Operand Whole(Value v) {
        if (Packed(v.Type)) {
            return One(v);
        }
        var (kind, scalar) = (v.Type.Kind, One(v));
        var at = spread.FindLastIndex(s => s.Kind == kind && s.Scalar == scalar);
        if (at < 0) {
            at = spread.Count;
            spread.Add((kind, scalar, Pack(kind, PackedOp.Broadcast, 0, scalar)));
        }
        return spread[at].Whole;
    }

    static PackedOp? PackedForm(Kind kind, Arith op) => op switch {
        Arith.Sub or Arith.Mul or Arith.Min or Arith.Max when kind == Kind.U64 => null,
        Arith.Add => PackedOp.Add, Arith.Sub => PackedOp.Sub, Arith.Mul => PackedOp.Mul, Arith.And => PackedOp.And, Arith.Or => PackedOp.Or, Arith.Xor => PackedOp.Xor,
        Arith.Min => PackedOp.Min, Arith.Max => PackedOp.Max, Arith.Shl => PackedOp.ShiftLeft, Arith.Shr => PackedOp.ShiftRight, _ => null,
    };

    /// <summary>Selects an instruction that takes or gives a packed value; false leaves it to the scalar selection, which then sees no lane of one.</summary>
    bool SelectPacked(Instr instr) {
        void Give(Value v, Operand packed) => values[v.Name] = [packed];
        // The way of what has no packed form: a scalar operation for each lane, then all four together.
        Operand[] Each(Func<int, Operation> one) => [.. Enumerable.Range(0, 4).Select(k => {
            var o = one(k);
            Add(o);
            return Operand.Reg(o.Defines[0]);
        })];
        void ByLane(Value v, Func<int, Operation> one) => Give(v, Pack(v.Type.Kind, PackedOp.Build, 0, Each(one)));
        switch (instr) {
            case Binary b when unmade.Contains(b.Result.Name):
                return true;
            case Const { Result.Type: { Kind: Kind.U64, Lanes: 4 } } c:
                Give(c.Result, c.Lanes.All(l => l == c.Lanes[0]) ? Pack(Kind.U64, PackedOp.Broadcast, 0, Operand.Const((ulong)c.Lanes[0])) : Pack(Kind.U64, PackedOp.Build, 0, [.. c.Lanes.Select(l => Operand.Const((ulong)l))]));
                return true;
            case Const c when Packed(c.Result.Type):
                Give(c.Result, Pack(Kind.U32, PackedOp.Constant, 0, Operand.Const((ulong)(c.Lanes[0] | c.Lanes[1] << 32)), Operand.Const((ulong)(c.Lanes[2] | c.Lanes[3] << 32))));
                return true;
            case Binary b when Packed(b.Result.Type): {
                var (shift, kind) = (b.Op is Arith.Shl or Arith.Shr, b.Result.Type.Kind);
                if (IsHalves(b)) {
                    Give(b.Result, Pack(kind, PackedOp.Mul, 0, Whole(Low(b.A)!), Whole(Low(b.B)!)));
                    return true;
                }
                if (b.Mode != Mode.Sat && PackedForm(kind, b.Op) is { } op && (!shift || (!b.B.Type.IsVector && One(b.B).IsConstant))) {
                    Give(b.Result, shift ? Pack(kind, op, (int)One(b.B).Constant, Whole(b.A)) : Pack(kind, op, 0, Whole(b.A), Whole(b.B)));
                    return true;
                }
                if (b.Op is Arith.Div or Arith.Rem) {
                    Give(b.Result, Pack(kind, PackedOp.Build, 0, Divide(b)));
                    return true;
                }
                var (x, y) = (Scalars(b.A), Scalars(b.B));
                ByLane(b.Result, k => new(Code.Arith, [made.New(kind)], [Lane(x, k), Lane(y, k)]) { Arith = b.Op, Mode = b.Mode, Kind = kind });
                return true;
            }
            case Unary { A.Type: { Kind: Kind.U64, Lanes: 4 } } u: {
                var x = Scalars(u.A);
                ByLane(u.Result, k => new(Code.Unary, [made.New(Kind.U64)], [x[k]]) { UnaryOp = u.Op, Kind = Kind.U64 });
                return true;
            }
            case Unary u when Packed(u.A.Type):
                Give(u.Result, Pack(Kind.U32, u.Op == UnaryOp.Bswap ? PackedOp.SwapBytes : PackedOp.Not, 0, One(u.A)));
                return true;
            case Select s when Packed(s.Result.Type):
                Give(s.Result, Pack(s.Result.Type.Kind, PackedOp.Select, 0, One(s.Cond), One(s.A), One(s.B)));
                return true;
            case Clamp { Result.Type.Kind: Kind.U64 } c when Packed(c.Result.Type): {
                var (x, lo, hi) = (Scalars(c.X), Scalars(c.Lo), Scalars(c.Hi));
                var raised = Each(k => new(Code.Arith, [made.New(Kind.U64)], [x[k], Lane(lo, k)]) { Arith = Arith.Max, Kind = Kind.U64 });
                ByLane(c.Result, k => new(Code.Arith, [made.New(Kind.U64)], [raised[k], Lane(hi, k)]) { Arith = Arith.Min, Kind = Kind.U64 });
                return true;
            }
            case Clamp c when Packed(c.Result.Type):
                Give(c.Result, Pack(Kind.U32, PackedOp.Min, 0, Pack(Kind.U32, PackedOp.Max, 0, One(c.X), One(c.Lo)), One(c.Hi)));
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
                values[c.Result.Name] = Packed(c.Result.Type) ? [Pack(to.Kind, PackedOp.Build, 0, [.. lanes])] : [.. lanes];
                return true;
            }
            case Construct c when Packed(c.Result.Type):
                Give(c.Result, ShuffleOf(c) is not { } how ? Pack(c.Result.Type.Kind, PackedOp.Build, 0, [.. c.Parts.Select(One)])
                    : how is (PackedOp.Shuffle, 0b11_10_01_00, _, _) ? One(how.A) : Pack(c.Result.Type.Kind, how.Op, how.Immediate, how.B is null ? [One(how.A)] : [One(how.A), One(how.B)]));
                return true;
            case Extract e when Packed(e.Vector.Type):
                if (shuffled.GetValueOrDefault(e.Result.Name) < useCounts.GetValueOrDefault(e.Result.Name)) {
                    values[e.Result.Name] = [LaneOf(e.Vector.Type.Kind, One(e.Vector), e.Lane)];
                }
                return true;
            case Insert { Vector.Type: { Kind: Kind.U64, Lanes: 4 } } i: {
                var lanes = Scalars(i.Vector);
                lanes[i.Lane] = One(i.Part);
                Give(i.Result, Pack(Kind.U64, PackedOp.Build, 0, lanes));
                return true;
            }
            case Insert i when Packed(i.Vector.Type):
                Give(i.Result, Pack(Kind.U32, PackedOp.Insert, i.Lane, One(i.Vector), One(i.Part)));
                return true;
            case Load l when Packed(l.Result.Type):
                Give(l.Result, Pack(l.Result.Type.Kind, PackedOp.Load, 0, Memory(At(l.Address), l.Offset)));
                return true;
            case Pir.Store s when Packed(s.Stored.Type):
                Add(new Operation(Code.Packed, [], Memory(At(s.Address), s.Offset, One(s.Stored))) { PackedOp = PackedOp.Store, Kind = s.Stored.Type.Kind });
                return true;
            case Sha256Step h:
                Give(h.Result, Pack(Kind.U32, h.Op switch { Sha256Op.Rnds2 => PackedOp.Rnds2, Sha256Op.Msg1 => PackedOp.Msg1, _ => PackedOp.Msg2 }, 0, [.. h.Words.Select(One)]));
                return true;
            case CpuId c:
                Give(c.Result, Pack(Kind.U32, PackedOp.CpuId, 0, One(c.Leaf), One(c.Subleaf)));
                (cpuResults ??= []).Add(One(c.Result).Register);
                return true;
            default:
                return false;
        }
    }
}

public sealed partial class Emitter {
    const Xmm X14 = Xmm.X14, X15 = Xmm.X15;

    bool In(Operand o, Xmm r) => o.IsRegister && HomeOf(o) is { InRegister: true } h && (Xmm)h.Number == r;
    void Into(Xmm d, Operand o) => ParallelMove.Emit(a, [(Spot.Of(d), SpotOf(o))]);

    /// <summary>One operation on four u64, which takes three operands.</summary>
    void PackedWords(Operation o) {
        var u = o.Uses;
        switch (o.PackedOp) {
            case PackedOp.Store:
                a.StoreWhole(At(u[0]), Read(u[1], X14));
                return;
            case PackedOp.Lane: {
                var (d, x) = (Target(o.Defines[0], Rax), Read(u[0], X14));
                if (o.Number > 1) {
                    a.UpperHalf(X14, x);
                    x = X14;
                }
                if ((o.Number & 1) == 0) {
                    a.MoveWord(d, x);
                } else {
                    a.HighWord(d, x);
                }
                Write(o.Defines[0], d);
                return;
            }
        }
        var to = Target(o.Defines[0], X14);
        switch (o.PackedOp) {
            case PackedOp.Load: a.LoadWhole(to, At(u[0])); break;
            case PackedOp.Broadcast when u[0] is { IsConstant: true, Constant: 0 }: a.Whole(0xEF, to, to, to); break;
            case PackedOp.Broadcast:
                a.MoveWord(X14, Read(u[0], Rax));
                a.Broadcast(to, X14);
                break;
            case PackedOp.Build:
                a.MoveWord(X14, Read(u[0], Rax));
                a.InsertWord(X14, Read(u[1], Rax));
                a.MoveWord(X15, Read(u[2], Rax));
                a.InsertWord(X15, Read(u[3], Rax));
                a.Join(to, X14, X15);
                break;
            case PackedOp.Shuffle: a.ShuffleWords(to, Read(u[0], X14), o.Number); break;
            case PackedOp.ShiftLeft or PackedOp.ShiftRight: a.ShiftWords(to, Read(u[0], X14), o.Number, o.PackedOp == PackedOp.ShiftLeft); break;
            default:
                a.Whole(o.PackedOp switch { PackedOp.Add => 0xD4, PackedOp.And => 0xDB, PackedOp.Or => 0xEB, PackedOp.Xor => 0xEF, _ => 0xF4 }, to, Read(u[0], X14), Read(u[1], X15));
                break;
        }
        Write(o.Defines[0], to);
    }

    /// <summary>One operation on four u32. Each makes its result in the register it lives in, unless an operand it still reads is there.</summary>
    void Packed(Operation o) {
        var u = o.Uses;
        if (o.Kind == Kind.U64 && o.PackedOp != PackedOp.Select) {
            PackedWords(o);
            return;
        }
        switch (o.PackedOp) {
            case PackedOp.Store:
                a.StoreAll(At(u[0]), Read(u[1], X14));
                return;
            case PackedOp.CpuLane:
                a.Shuffle(X14, Read(u[0], X14), o.Number);
                a.Move(Rax, X14);
                Write(o.Defines[0], Rax);
                return;
            case PackedOp.Lane: {
                var d = Target(o.Defines[0], Rax);
                a.Lane(d, Read(u[0], X14), o.Number);
                Write(o.Defines[0], d);
                return;
            }
        }
        // What reads several operands after its first write is made in the scratch register.
        var to = o.PackedOp is PackedOp.Rnds2 or PackedOp.CpuId or PackedOp.Select ? X14 : Target(o.Defines[0], X14);
        switch (o.PackedOp) {
            case PackedOp.Load: a.LoadAll(to, At(u[0])); break;
            case PackedOp.Shuffle: a.Shuffle(to, Read(u[0], X14), o.Number); break;
            case PackedOp.Constant when (u[0].Constant | u[1].Constant) == 0: a.Zero(to); break;
            case PackedOp.Constant:
                a.Move(R10, u[0].Constant);
                a.MoveWord(to, R10);
                if (u[0].Constant == u[1].Constant) {
                    a.Shuffle(to, to, 0b01_00_01_00);
                } else {
                    a.Move(R10, u[1].Constant);
                    a.InsertWord(to, R10);
                }
                break;
            case PackedOp.Broadcast:
                a.Move(to, Read(u[0], Rax));
                a.Shuffle(to, to, 0);
                break;
            case PackedOp.Build: {
                // Two values in any order are put in once each and then spread.
                var first = u.Distinct().ToArray();
                var lanes = first.Length < 3 ? first : u;
                a.Move(to, Read(lanes[0], Rax));
                for (var k = 1; k < lanes.Length; k++) {
                    a.Insert(to, Read(lanes[k], Rax), k);
                }
                if (lanes.Length < 4) {
                    a.Shuffle(to, to, Enumerable.Range(0, 4).Sum(k => Array.IndexOf(first, u[k]) << 2 * k));
                }
                break;
            }
            case PackedOp.Rnds2:
                // It reads its words from xmm0, which no value here lives in.
                Into(Xmm.X0, u[2]);
                Into(to, u[0]);
                a.Sha256(0xCB, to, Read(u[1], X15));
                break;
            case PackedOp.CpuId:
                // It writes four registers: two are scratch, and the owners of the other two get them back.
                a.Move(R10, Gpr.Rbx);
                a.Move(R11, Gpr.Rcx);
                ParallelMove.Emit(a, [(Spot.Of(Rax), SpotOf(u[0])), (Spot.Of(Gpr.Rcx), SpotOf(u[1]))]);
                a.CpuId();
                // SSE2: interleave the low dwords in each pair, then the two low qwords.
                a.Move(to, Rax);
                a.Move(X15, Gpr.Rbx);
                a.Packed(0x62, to, X15); // punpckldq
                a.Move(X15, Gpr.Rcx);
                a.Move(Xmm.X0, Rdx);
                a.Packed(0x62, X15, Xmm.X0);
                a.Packed(0x6C, to, X15); // punpcklqdq
                a.Move(Gpr.Rbx, R10);
                a.Move(Gpr.Rcx, R11);
                break;
            case PackedOp.Select: {
                var (other, done) = (a.NewLabel(), a.NewLabel());
                var c = Read(u[0], Rax);
                a.Test(c, c);
                a.Jump(Cc.Equal, other);
                Into(to, u[1]);
                a.Jump(done);
                a.Bind(other);
                Into(to, u[2]);
                a.Bind(done);
                break;
            }
            default:
                to = InPlace(o, to);
                break;
        }
        Write(o.Defines[0], to);
    }

    /// <summary>What changes its first operand: where that is made, which is the scratch register where the target holds what is still read.</summary>
    Xmm InPlace(Operation o, Xmm to) {
        var u = o.Uses;
        // An align's first is the later one, whose lanes come out above.
        var (x, y) = o.PackedOp == PackedOp.Align ? (u[1], u[0]) : (u[0], u.Length > 1 ? u[1] : default);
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
            case PackedOp.Msg1: a.Sha256(0xCC, to, Read(y, X15)); break;
            case PackedOp.Msg2: a.Sha256(0xCD, to, Read(y, X15)); break;
            case PackedOp.Align: a.Align(to, Read(y, X15), o.Number); break;
            case PackedOp.Halves: a.Halves(to, Read(y, X15), o.Number); break;
            default:
                a.Packed(o.PackedOp switch {
                    PackedOp.Add => 0xFE, PackedOp.Sub => 0xFA, PackedOp.Mul => 0x3840, PackedOp.And => 0xDB, PackedOp.Or => 0xEB, PackedOp.Xor => 0xEF, PackedOp.Min => 0x383B, _ => 0x383F,
                }, to, Read(y, X15));
                break;
        }
        return to;
    }
}
