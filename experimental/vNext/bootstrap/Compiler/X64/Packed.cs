using System.Diagnostics;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>Sub-operation for <see cref="Code.Packed"/> on <c>u32x4</c> (xmm), <c>u64x4</c>, <c>u8x32</c>, <c>u16x16</c> or <c>u32x8</c> (ymm); <see cref="Operation.Number"/> carries any immediate.</summary>
public enum PackedOp : byte {
    Constant, Add, Sub, Mul, And, Or, Xor, Min, Max,
    /// <summary>Of <c>u8x32</c>, <c>u16x16</c> and <c>u32x8</c> alone: sum and difference held to what a lane of the first two holds, lanes that are the same, and lanes chosen by a mask.</summary>
    AddHeld, SubHeld, Matches, Blend,
    /// <summary>One value of all lanes of these three (<see cref="Pir.Gather"/>). The sums are a <c>u64x4</c>, the others a scalar.</summary>
    Sums, Bits, Least,
    /// <summary>Any bitwise function of three vectors, whose table is <see cref="Operation.Number"/> (<see cref="Pir.Ternary"/>). ISA 2 only.</summary>
    Table,
    ShiftLeft, ShiftRight, Not, SwapBytes, Load, Store,
    /// <summary>Extract lane, insert lane, broadcast scalar to all lanes, and assemble vector from four scalars.</summary>
    Lane, Insert, Broadcast, Build,
    /// <summary>Permute within one register (<c>pshufd</c>/<c>vpermq</c>), byte-align across two (<c>palignr</c>), or combine two lanes from each (<c>shufps</c>).</summary>
    Shuffle, Align, Halves,
    Select,
    /// <summary>SHA-NI instructions and <c>cpuid</c> (plus pre-SSE4.1 <c>cpuid</c> lane extract).</summary>
    Rnds2, Msg1, Msg2, CpuId, CpuLane,
}

/// <summary>
/// Selects SIMD operations for CPU <c>u32x4</c> (xmm, SSE4.1) and vectors of 32 bytes (ymm, AVX2) in x86-64-v3.
/// </summary>
/// <remarks>
/// Other vector types are scalarized. Operations lacking packed instructions (such as <c>u64x4</c> clamps and integer conversions)
/// run lane by lane (spec/lang.md §5). Recognized lane patterns use shuffles and need no separate extracts for those uses.
/// </remarks>
public sealed partial class Selector {
    public static bool Packed(PType t) => t is { Kind: Kind.U32 or Kind.U64, Lanes: 4 } or { IsFull: true };

    /// <summary>
    /// The kind that an operation on <paramref name="t"/> goes by. <see cref="Kind.U32"/> is the four lanes of <c>u32x4</c>, so the eight of <c>u32x8</c> go by <see cref="Kind.I32"/>,
    /// which no other vector here has.
    /// </summary>
    static Kind Held(PType t) => t is { Kind: Kind.U32, Lanes: 8 } ? Kind.I32 : t.Kind;

    /// <summary>Whether a vector whose operations go by <paramref name="held"/> fills 32 bytes.</summary>
    public static bool Full(Kind held) => held is Kind.U64 or Kind.U8 or Kind.U16 or Kind.I32;

    /// <summary>Source vector and lane index for each <see cref="Extract"/> from a packed value.</summary>
    readonly Dictionary<string, (Value Vector, int Lane)> taken = new(StringComparer.Ordinal);
    /// <summary>Count of each extracted lane's uses absorbed directly by a shuffle or zero test.</summary>
    readonly Dictionary<string, int> shuffled = new(StringComparer.Ordinal);

    /// <summary>
    /// Packed parameters and packed vectors made from scalars whose uses only extract lanes or return the vector. They stay in their
    /// lanes and never enter a vector register: packing them would only be undone.
    /// </summary>
    readonly HashSet<string> loose = new(StringComparer.Ordinal);

    void FindLoose(Region r) {
        var bound = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (var i in Rewrite.All(r)) {
            foreach (var u in i.Uses.Where(u => Packed(u.Type))) {
                bound[u.Name] = bound.GetValueOrDefault(u.Name, true) && i is Extract or Return;
            }
        }
        bool Free(Value v) => bound.GetValueOrDefault(v.Name, true);
        loose.UnionWith(function.Params.Where(p => Packed(p.Type) && Free(p)).Select(p => p.Name));
        loose.UnionWith(Rewrite.All(r).OfType<Construct>().Where(c => Packed(c.Result.Type) && c.Parts.All(p => !p.Type.IsVector) && Free(c.Result)).Select(c => c.Result.Name));
    }

    void FindShuffles(Region r) {
        FindLoose(r);
        foreach (var i in Rewrite.All(r)) {
            if (i is Extract e && Packed(e.Vector.Type) && !loose.Contains(e.Vector.Name)) {
                taken.Add(e.Result.Name, (e.Vector, e.Lane));
            }
            if (i is Binary { B.Type.IsVector: false } b && b.Op is Arith.And or Arith.Shr) {
                narrowed.Add(b.Result.Name, b);
            }
        }
        // A loose vector is made from its lanes, never by a shuffle, so its parts are not absorbed by one.
        foreach (var c in Rewrite.All(r).OfType<Construct>().Where(c => Packed(c.Result.Type) && !loose.Contains(c.Result.Name) && ShuffleOf(c) is not null)) {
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

    /// <summary>Zero-tests on packed vectors matched from OR-reducing all four extracted lanes against zero (<c>ptest</c>/<c>vptest</c>).</summary>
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

    /// <summary>Scalar-count shifts right and scalar masks. A constant operand can allow <c>vpmuludq</c> to bypass a mask.</summary>
    readonly Dictionary<string, Binary> narrowed = new(StringComparer.Ordinal);
    readonly HashSet<string> unmade = new(StringComparer.Ordinal);

    /// <summary>Returns an operand whose low 32 bits in each lane equal the corresponding value of <paramref name="v"/>, or null if unknown.</summary>
    Value? Low(Value v) => constants.GetValueOrDefault(v.Name) is { } c ? c.All(x => x <= uint.MaxValue) ? v : null
        : narrowed.GetValueOrDefault(v.Name) is not { } b || Constant(b.B) is not { } by ? null
        : b.Op == Arith.Shr ? by >= 32 ? v : null
        : by == uint.MaxValue ? Low(b.A) ?? b.A : by < uint.MaxValue ? v : null;

    /// <summary>Returns whether <paramref name="b"/> multiplies four <c>u64</c> lanes proved below 2^32, lowering to a single <c>vpmuludq</c>.</summary>
    bool IsHalves(Binary b) => b is { Op: Arith.Mul, Result.Type: { Kind: Kind.U64, Lanes: 4 } } && b.Mode != Mode.Sat && Low(b.A) is not null && Low(b.B) is not null;

    /// <summary>Returns a recognized shuffle, align or two-source lane selection for <paramref name="c"/>, or null.</summary>
    (PackedOp Op, int Immediate, Value A, Value? B)? ShuffleOf(Construct c) =>
        c.Parts.All(p => taken.ContainsKey(p.Name)) ? Shuffling(c.Result.Type, [.. c.Parts.Select(p => taken[p.Name])]) : null;

    /// <summary>
    /// Returns the one instruction that makes a packed vector of <paramref name="type"/> whose lanes in order are <paramref name="from"/>:
    /// a permutation of one vector (<c>pshufd</c>/<c>vpermq</c>), two lanes of each of two (<c>shufps</c>), or four consecutive lanes across
    /// two (<c>palignr</c>); or null.
    /// </summary>
    public static (PackedOp Op, int Immediate, Value A, Value? B)? Shuffling(PType type, IReadOnlyList<(Value Vector, int Lane)> from) {
        if (!Packed(type) || from.Count != 4 || from.Any(x => x.Vector.Type != type)) {
            return null;
        }
        var all = from[0].Lane | from[1].Lane << 2 | from[2].Lane << 4 | from[3].Lane << 6;
        var (a, b) = (from[0].Vector, from[3].Vector);
        if (from.All(x => x.Vector.Name == a.Name)) {
            return (PackedOp.Shuffle, all, a, null);
        }
        if (type.Kind == Kind.U64) {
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

    // CPUID and reads of its result lanes must work before SSE4.1 availability is confirmed.
    HashSet<int>? cpuResults;

    Operand LaneOf(Kind kind, Operand packed, int lane) {
        var d = made.New(kind);
        var op = lane != 0 && cpuResults?.Contains(packed.Register) == true ? PackedOp.CpuLane : PackedOp.Lane;
        Add(new Operation(Code.Packed, [d], [packed]) { PackedOp = op, Number = lane, Kind = kind });
        return Operand.Reg(d);
    }

    /// <summary>Returns <paramref name="v"/> as individual scalar lane operands (extracting from packed vectors for calls, returns, or scalar fallback ops).</summary>
    Operand[] Scalars(Value v) => Packed(v.Type) && !loose.Contains(v.Name) ? [.. Enumerable.Range(0, 4).Select(k => LaneOf(v.Type.Kind, One(v), k))] : Of(v);

    /// <summary>Cached scalar-to-vector broadcasts and constants in scope, a constant by its symbol.</summary>
    readonly List<(Kind Kind, Operand Scalar, Operand Whole)> spread = [];

    /// <summary>Returns <paramref name="v"/> as a packed vector register, broadcasting a scalar if needed.</summary>
    Operand Whole(Value v) {
        if (Packed(v.Type)) {
            return One(v);
        }
        return Whole(v.Type.Kind, 4, One(v));
    }

    /// <summary>Returns <paramref name="scalar"/> in each of <paramref name="lanes"/> lanes.</summary>
    Operand Whole(Kind kind, int lanes, Operand scalar) {
        if (scalar.IsConstant) {
            return Lanes(kind, [.. Enumerable.Repeat(scalar.Constant, lanes)]);
        }
        var at = spread.FindLastIndex(s => s.Kind == kind && s.Scalar == scalar);
        if (at < 0) {
            at = spread.Count;
            spread.Add((kind, scalar, Pack(kind, PackedOp.Broadcast, 0, scalar)));
        }
        return spread[at].Whole;
    }

    /// <summary>
    /// The outermost loop being selected: an empty operation before it stands where the loop's vector constants are made, once for the
    /// whole loop, and <see cref="Select"/> puts them there.
    /// </summary>
    sealed class Preheader(Operation marker) {
        public Operation Marker { get; } = marker;
        public List<Operation> Made { get; } = [];
        public Dictionary<int, Operand> Known { get; } = [];
    }
    Preheader? preheader;
    readonly List<Preheader> preheaders = [];

    /// <summary>The name of a vector constant in read-only data: its type and lanes, which cannot collide with any table name.</summary>
    public static string Pooled(Kind kind, IReadOnlyList<ulong> lanes) =>
        $"{kind.Name}x{lanes.Count}({string.Join(", ", lanes.Select(l => "0x" + l.ToString($"x{2 * kind.Size}", System.Globalization.CultureInfo.InvariantCulture)))})";

    /// <summary>
    /// Returns a packed register holding four constant <paramref name="lanes"/>. Zero is a register cleared by itself; any other constant is
    /// read from read-only data, once in the scope, and in a loop once before the outermost loop.
    /// </summary>
    Operand Lanes(Kind kind, ulong[] lanes) {
        lanes = [.. lanes.Select(l => l & ulong.MaxValue >> 64 - 8 * kind.Size)];
        if (lanes.All(l => l == 0)) {
            return Pack(kind, PackedOp.Constant, 0);
        }
        var name = Pooled(kind, lanes);
        if (!made.Constants.ContainsKey(name)) {
            made.Constants.Add(name, [.. lanes.SelectMany(l => BitConverter.GetBytes(l).AsSpan(0, kind.Size).ToArray())]);
        }
        var symbol = Named(new Symbol(SymbolKind.Table, name));
        if (preheader is { } p) {
            if (!p.Known.TryGetValue(symbol.Number, out var held)) {
                var d = made.NewPacked(kind);
                p.Made.Add(new Operation(Code.Packed, [d], Memory(new Address(symbol, null, 1, 0, true), 0)) { PackedOp = PackedOp.Constant, Kind = kind, At = p.Marker.At });
                p.Known.Add(symbol.Number, held = Operand.Reg(d));
            }
            return held;
        }
        var at = spread.FindLastIndex(s => s.Kind == kind && s.Scalar == symbol);
        if (at < 0) {
            at = spread.Count;
            spread.Add((kind, symbol, Pack(kind, PackedOp.Constant, 0, Memory(new Address(symbol, null, 1, 0, true), 0))));
        }
        return spread[at].Whole;
    }

    static PackedOp? PackedForm(Kind kind, Arith op) => op switch {
        Arith.Mul when kind == Kind.U64 => null,
        Arith.Add => PackedOp.Add, Arith.Sub => PackedOp.Sub, Arith.Mul => PackedOp.Mul, Arith.And => PackedOp.And, Arith.Or => PackedOp.Or, Arith.Xor => PackedOp.Xor,
        Arith.Min => PackedOp.Min, Arith.Max => PackedOp.Max, Arith.Shl => PackedOp.ShiftLeft, Arith.Shr => PackedOp.ShiftRight,
        Arith.Div or Arith.Rem or Arith.Rotl or Arith.Rotr => null,
    };

    /// <summary>Lowers a packed PIR instruction; returns <see langword="false"/> to defer to scalar selection.</summary>
    bool SelectPacked(Instr instr) {
        void Give(Value v, Operand packed) => values[v.Name] = [packed];
        // Scalar fallback: compute each lane independently, then pack all four back together.
        Operand[] Each(Func<int, Operation> one) => [.. Enumerable.Range(0, 4).Select(k => {
            var o = one(k);
            Add(o);
            return Operand.Reg(o.Defines[0]);
        })];
        // A scalar stands in every lane of the result, of which there may be more than the four that Whole(Value) fills.
        Operand Side(PType of, Value v) => v.Type.IsVector ? One(v) : Whole(Held(of), of.Lanes, One(v));
        void ByLane(Value v, Func<int, Operation> one) => Give(v, Pack(v.Type.Kind, PackedOp.Build, 0, Each(one)));
        switch (instr) {
            case Binary b when unmade.Contains(b.Result.Name):
                return true;
            case Const c when Packed(c.Result.Type):
                Give(c.Result, Lanes(Held(c.Result.Type), [.. c.Lanes.Select(l => (ulong)l)]));
                return true;
            // Lanes of 64 bits shift by a count in a register lane by lane, below.
            case Binary { Op: Arith.Shl or Arith.Shr, Result.Type.IsFull: true } b when b.Result.Type.Kind != Kind.U64 || !b.B.Type.IsVector && One(b.B).IsConstant:
                Give(b.Result, Pack(Held(b.Result.Type), b.Op == Arith.Shl ? PackedOp.ShiftLeft : PackedOp.ShiftRight, (int)One(b.B).Constant, Side(b.Result.Type, b.A)));
                return true;
            // Lanes of 64 bits have no product, quotient, turn or held sum: those go below, by halves or lane by lane.
            case Binary { Result.Type.IsFull: true } b when b.Result.Type.Kind != Kind.U64 || b.Mode != Mode.Sat && b.Op is Arith.Add or Arith.Sub or Arith.And or Arith.Or or Arith.Xor or Arith.Min or Arith.Max: {
                var kind = Held(b.Result.Type);
                Give(b.Result, Pack(kind, (b.Op, b.Mode) switch {
                    (Arith.Mul, not Mode.Sat) when kind != Kind.U8 => PackedOp.Mul,
                    (Arith.Add, Mode.Sat) => PackedOp.AddHeld, (Arith.Sub, Mode.Sat) => PackedOp.SubHeld, (Arith.Add, _) => PackedOp.Add, (Arith.Sub, _) => PackedOp.Sub,
                    (Arith.Min, _) => PackedOp.Min, (Arith.Max, _) => PackedOp.Max, (Arith.And, _) => PackedOp.And, (Arith.Or, _) => PackedOp.Or, (Arith.Xor, _) => PackedOp.Xor,
                    _ => throw new InvalidOperationException($"`{b.Op}` has no form on `{b.Result.Type}`, and no pass makes it"),
                }, 0, Side(b.Result.Type, b.A), Side(b.Result.Type, b.B)));
                return true;
            }
            case MatchLanes m:
                Give(m.Result, Pack(Held(m.A.Type), PackedOp.Matches, 0, One(m.A), One(m.B)));
                return true;
            case BlendLanes b:
                Give(b.Result, Pack(Held(b.Result.Type), PackedOp.Blend, 0, One(b.Mask), One(b.A), One(b.B)));
                return true;
            case GatherLanes g: {
                var d = g.How == Gather.Sum ? made.NewPacked(Kind.U64) : made.New(g.Result.Type.Kind);
                Add(new Operation(Code.Packed, [d], [One(g.A)]) { PackedOp = g.How switch { Gather.Sum => PackedOp.Sums, Gather.Bits => PackedOp.Bits, _ => PackedOp.Least }, Kind = Held(g.A.Type) });
                Give(g.Result, Operand.Reg(d));
                return true;
            }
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
            case Ternary t:
                Give(t.Result, Pack(Held(t.Result.Type), PackedOp.Table, t.Table, Side(t.Result.Type, t.A), Side(t.Result.Type, t.B), Side(t.Result.Type, t.C)));
                return true;
            case Unary { Op: UnaryOp.Not } u when Packed(u.A.Type):
                Give(u.Result, Pack(Held(u.A.Type), PackedOp.Not, 0, One(u.A)));
                return true;
            case Unary { A.Type: { Kind: Kind.U64, Lanes: 4 } } u: {
                var x = Scalars(u.A);
                ByLane(u.Result, k => new(Code.Unary, [made.New(Kind.U64)], [x[k]]) { UnaryOp = u.Op, Kind = Kind.U64 });
                return true;
            }
            case Unary { Op: UnaryOp.Bswap } u when Packed(u.A.Type):
                // pshufb reverses the bytes of each lane under a constant mask.
                Give(u.Result, Pack(Kind.U32, PackedOp.SwapBytes, 0, One(u.A), Lanes(Kind.U32, [0x00010203, 0x04050607, 0x08090A0B, 0x0C0D0E0F])));
                return true;
            case Select s when Packed(s.Result.Type):
                Give(s.Result, Pack(Held(s.Result.Type), PackedOp.Select, 0, One(s.Cond), One(s.A), One(s.B)));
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
                    lanes = x;  // Integer widening is a no-op because values are already extended to 64 bits.
                } else if (Packed(c.Result.Type) && to.Kind == Kind.U32 && c.Op is ConvertOp.Wrap or ConvertOp.Raw && c.A.Type.Kind is Kind.I32 or Kind.U32 or Kind.I64 or Kind.U64) {
                    lanes = x;  // `pinsrd` takes the low 32 bits of each lane, which are the wrapped value.
                }
                values[c.Result.Name] = Packed(c.Result.Type) ? [Pack(to.Kind, PackedOp.Build, 0, [.. lanes])] : [.. lanes];
                return true;
            }
            case Construct c when Packed(c.Result.Type) && !loose.Contains(c.Result.Name):
                Give(c.Result, ShuffleOf(c) is not { } how ? Pack(c.Result.Type.Kind, PackedOp.Build, 0, [.. c.Parts.Select(One)])
                    : how is (PackedOp.Shuffle, 0b11_10_01_00, _, _) ? One(how.A) : Pack(c.Result.Type.Kind, how.Op, how.Immediate, how.B is null ? [One(how.A)] : [One(how.A), One(how.B)]));
                return true;
            case Extract e when Packed(e.Vector.Type) && !loose.Contains(e.Vector.Name):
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
                Give(l.Result, Pack(Held(l.Result.Type), PackedOp.Load, 0, Memory(At(l.Address), l.Offset)));
                return true;
            case Pir.Store s when Packed(s.Stored.Type):
                Add(new Operation(Code.Packed, [], Memory(At(s.Address), s.Offset, One(s.Stored))) { PackedOp = PackedOp.Store, Kind = Held(s.Stored.Type) });
                return true;
            case Sha256Step h:
                Give(h.Result, Pack(Kind.U32, h.Op switch { Sha256Op.Rnds2 => PackedOp.Rnds2, Sha256Op.Msg1 => PackedOp.Msg1, Sha256Op.Msg2 => PackedOp.Msg2 }, 0, [.. h.Words.Select(One)]));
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
    /// <summary>The register of a vector that the form takes or gives only in a register (<see cref="Vectoring"/>).</summary>
    Xmm Vector(int register) => Home(register) is { InRegister: true } h ? (Xmm)h.Number
        : throw new InvalidOperationException($"{f.Name} op {doing} ({now.PackedOp}): v{register} has no register, though its form takes it only in one");
    Xmm Vector(Operand o) => Vector(o.Register);
    void Into(Xmm d, Operand o) => ParallelMove.Emit(a, [(Spot.Of(d), SpotOf(o))]);

    /// <summary>Emits an operation on 32 bytes, using YMM registers for whole vectors and XMM halves for assembly and extraction.</summary>
    void PackedWords(Operation o) {
        var u = o.Uses;
        switch (o.PackedOp) {
            case PackedOp.Store:
                a.Op("movupd", 32, At(u[0]), Vector(u[1]));
                return;
            case PackedOp.Lane: {
                var (d, x) = (Word(o.Defines[0]), Vector(u[0]));
                if (o.Number > 1) {
                    var upper = Fresh(X14);
                    a.UpperHalf(upper, x);
                    x = upper;
                }
                if ((o.Number & 1) == 0) {
                    a.MoveWord(d, x);
                } else {
                    a.HighWord(d, x);
                }
                return;
            }
            case PackedOp.Bits:
                a.Op("pmovmskb", 32, Word(o.Defines[0]), Vector(u[0]));
                return;
            case PackedOp.Least when o.Kind == Kind.U64: {
                // No least of words below AVX-512: each lane goes to a register, and `cmova` keeps the lesser.
                var (d, x, half, lane) = (Word(o.Defines[0]), Vector(u[0]), Fresh(X14), Fresh(Rax));
                a.UpperHalf(half, x);
                a.MoveWord(d, x);
                a.HighWord(lane, x);
                Keep();
                a.MoveWord(lane, half);
                Keep();
                a.HighWord(lane, half);
                Keep();
                return;
                void Keep() {
                    a.Arith(Alu.Cmp, d, lane);
                    a.Select(Cc.Above, d, lane);
                }
            }
            case PackedOp.Least: {
                // The lesser of the two halves, and `vphminposuw` takes the least of eight numbers of 16 bits: of each two bytes the lesser one goes there.
                var (d, x, half, next) = (Word(o.Defines[0]), Vector(u[0]), Fresh(X14), Fresh(X15));
                a.UpperHalf(half, x);
                a.Op("pminu" + Letter(o.Kind.Size), 16, half, half, x);
                if (o.Kind == Kind.I32) {
                    foreach (var lanes in new[] { 0b01_00_11_10, 0b10_11_00_01 }) {
                        a.Op("pshufd", 16, next, half, lanes);
                        a.Op("pminu" + Letter(4), 16, half, half, next);
                    }
                    a.Move(d, half);
                    return;
                }
                if (o.Kind == Kind.U8) {
                    a.Op("psrlw", 16, next, half, 8);
                    a.Op("pminu" + Letter(1), 16, half, half, next);
                }
                a.Op("phminposuw", 16, half, half);
                a.Move(d, half);
                a.Extend(d, d, o.Kind.Size, signed: false);
                return;
            }
        }
        var to = Vector(o.Defines[0]);
        switch (o.PackedOp) {
            case PackedOp.Load: a.Op("movupd", 32, to, At(u[0])); break;
            case PackedOp.Constant when u.Length == 0: a.Op("pxor", 32, to, to, to); break;
            case PackedOp.Constant: a.Op("movupd", 32, to, At(u[0])); break;
            case PackedOp.Broadcast:
                a.MoveWord(to, Read(u[0], Rax));
                a.Op("pbroadcast" + Letter(o.Kind.Size), 32, to, to);
                break;
            case PackedOp.Build: {
                var high = Fresh(X15);
                a.MoveWord(to, Read(u[0], Rax));
                a.Op("pinsrq", 8, to, Read(u[1], Rax), 1);
                a.MoveWord(high, Read(u[2], Rax));
                a.Op("pinsrq", 8, high, Read(u[3], Rax), 1);
                a.Join(to, to, high);
                break;
            }
            case PackedOp.Shuffle: {
                // Within each half `vpshufd` does it, if both halves take the same.
                var (n, x, y) = (o.Number, o.Number & 3, o.Number >> 2 & 3);
                if ((x | y) < 2 && n >> 4 == (n & 15 | 0b1010)) a.Op("pshufd", 32, to, Vector(u[0]), (x == 0 ? 0b0100 : 0b1110) | (y == 0 ? 0b0100 : 0b1110) << 4);
                else a.Op("permq", 32, to, Vector(u[0]), n);
                break;
            }
            case PackedOp.ShiftLeft or PackedOp.ShiftRight: a.Op((o.PackedOp == PackedOp.ShiftLeft ? "psll" : "psrl") + Letter(o.Kind.Size), 32, to, Vector(u[0]), o.Number); break;
            case PackedOp.Not: {
                var ones = Fresh(X15);
                a.Op("pcmpeqd", 32, ones, ones, ones);
                a.Op("pxor", 32, to, Vector(u[0]), ones);
                break;
            }
            case PackedOp.Table: Table(o, to); break;
            case PackedOp.Add: Each("padd"); break;
            case PackedOp.Sub: Each("psub"); break;
            case PackedOp.AddHeld: Each("paddus"); break;
            case PackedOp.SubHeld: Each("psubus"); break;
            case PackedOp.Min or PackedOp.Max when o.Kind == Kind.U64: Unsigned(to, Vector(u[0]), Vector(u[1]), o.PackedOp == PackedOp.Max); break;
            case PackedOp.Min: Each("pminu"); break;
            case PackedOp.Max: Each("pmaxu"); break;
            case PackedOp.Matches: Each("pcmpeq"); break;
            case PackedOp.Blend: a.Op("pblendvb", 32, to, Vector(u[2]), Vector(u[1]), (int)Vector(u[0]) << 4); break;
            case PackedOp.Sums when o.Kind == Kind.U64: a.Op("por", 32, to, Vector(u[0]), Vector(u[0])); break;
            case PackedOp.Sums when o.Kind == Kind.U8: {
                var zero = Fresh(X15);
                a.Op("pxor", 32, zero, zero, zero);
                a.Op("psadbw", 32, to, Vector(u[0]), zero);
                break;
            }
            case PackedOp.Sums: {
                // Each two neighbours are added in twice their width, until 64 bits hold each sum.
                var (x, zero, high) = (Vector(u[0]), Fresh(X15), Fresh(X14));
                a.Op("pxor", 32, zero, zero, zero);
                for (var size = o.Kind.Size; size < 8; size *= 2, x = to) {
                    a.Op("psrl" + Letter(2 * size), 32, high, x, 8 * size);
                    a.Op(size == 2 ? "pblendw" : "pblendd", 32, to, zero, x, 0x55);
                    a.Op(size == 2 ? "paddd" : "paddq", 32, to, to, high);
                }
                break;
            }
            case PackedOp.And: Whole("pand"); break;
            case PackedOp.Or: Whole("por"); break;
            case PackedOp.Xor: Whole("pxor"); break;
            // `vpmuludq` multiplies the low halves: selection packs a product of words only where both are proved below 2^32 (IsHalves).
            case PackedOp.Mul: Whole(o.Kind switch { Kind.U16 => "pmullw", Kind.I32 => "pmulld", _ => "pmuludq" }); break;
            case PackedOp.Constant or PackedOp.SwapBytes or PackedOp.Insert or PackedOp.Align or PackedOp.Halves
                or PackedOp.Select or PackedOp.Rnds2 or PackedOp.Msg1 or PackedOp.Msg2 or PackedOp.CpuId or PackedOp.CpuLane or PackedOp.Store or PackedOp.Lane or PackedOp.Bits or PackedOp.Least:
                throw new UnreachableException($"`{o.PackedOp}` has no form of 32 bytes here");
            default:
                throw new UnreachableException($"`{o.PackedOp}` names no packed operation");
        }
        void Whole(string name) => a.Op(name, 32, to, Vector(u[0]), Vector(u[1]));
        void Each(string name) => Whole(name + Letter(o.Kind.Size));
    }

    /// <summary>The last letter of the instructions on lanes of <paramref name="size"/> bytes.</summary>
    static char Letter(int size) => "bwdq"[BitOperations.Log2((uint)size)];

    /// <summary>
    /// The lesser or the greater of each two lanes of 64 bits, which have no instruction below AVX-512: with the top bit flipped `vpcmpgtq` says which
    /// is greater, and `vpblendvb` takes it.
    /// </summary>
    void Unsigned(Xmm to, Xmm x, Xmm y, bool greatest) {
        var (top, more) = (Fresh(X15), Fresh(X14));
        a.Op("pcmpeqd", 32, top, top, top);
        a.Op("psll" + Letter(8), 32, top, top, 63);
        a.Op("pxor", 32, more, x, top);
        a.Op("pxor", 32, top, y, top);
        a.Op("pcmpgtq", 32, more, more, top);
        if (greatest) {
            a.Op("pblendvb", 32, to, y, x, (int)more << 4);
        } else {
            a.Op("pblendvb", 32, to, x, y, (int)more << 4);
        }
    }

    /// <summary>Emits packed operations, handling selects for both widths and delegating other operations of 32 bytes to <see cref="PackedWords"/>.</summary>
    void Packed(Operation o) {
        var u = o.Uses;
        if (Selector.Full(o.Kind) && o.PackedOp != PackedOp.Select) {
            PackedWords(o);
            return;
        }
        switch (o.PackedOp) {
            case PackedOp.Store:
                a.Op("movups", 16, At(u[0]), Vector(u[1]));
                return;
            case PackedOp.CpuLane: {
                var lane = Fresh(X14);
                a.Op("pshufd", 16, lane, Vector(u[0]), o.Number);
                a.Move(Word(o.Defines[0]), lane);
                return;
            }
            case PackedOp.Lane:
                if (o.Number == 0) a.Move(Word(o.Defines[0]), Vector(u[0]));
                else a.Op("pextrd", 4, Word(o.Defines[0]), Vector(u[0]), o.Number);
                return;
        }
        var to = Vector(o.Defines[0]);
        switch (o.PackedOp) {
            case PackedOp.Load: a.Op("movups", 16, to, At(u[0])); break;
            case PackedOp.Shuffle: a.Op("pshufd", 16, to, Vector(u[0]), o.Number); break;
            case PackedOp.Constant when u.Length == 0: a.Zero(to); break;
            case PackedOp.Constant: a.Op("movups", 16, to, At(u[0])); break;
            case PackedOp.Broadcast:
                a.Move(to, Read(u[0], Rax));
                a.Op("pshufd", 16, to, to, 0);
                break;
            case PackedOp.Build: {
                // With at most two distinct lane values, insert once each and shuffle to fill all four lanes.
                var first = u.Distinct().ToArray();
                var lanes = first.Length < 3 ? first : u;
                a.Move(to, Read(lanes[0], Rax));
                for (var k = 1; k < lanes.Length; k++) {
                    a.Op("pinsrd", 4, to, Read(lanes[k], Rax), k);
                }
                if (lanes.Length < 4) {
                    a.Op("pshufd", 16, to, to, Enumerable.Range(0, 4).Sum(k => Array.IndexOf(first, u[k]) << 2 * k));
                }
                break;
            }
            case PackedOp.Rnds2:
                // sha256rnds2 implicitly reads its third operand from xmm0, which Emitter.Demands holds.
                Into(Xmm.X0, u[2]);
                Into(to, u[0]);
                a.Op("sha256rnds2", 16, to, Vector(u[1]));
                break;
            case PackedOp.CpuId:
                // cpuid's registers are held by Emitter.Demands (rbx saved by the function). It clears the upper half of each, so its words join
                // in pairs there; the two pairs join with SSE2 (VEX in wide mode).
                ParallelMove.Emit(a, [(Spot.Of(Rax), SpotOf(u[0])), (Spot.Of(Gpr.Rcx), SpotOf(u[1]))]);
                a.Op("cpuid", 4);
                a.Shifted(Shift.Left, Gpr.Rbx, 32);
                a.Arith(Alu.Or, Rax, Gpr.Rbx);
                a.Shifted(Shift.Left, Rdx, 32);
                a.Arith(Alu.Or, Gpr.Rcx, Rdx);
                var upper = Fresh(X15);
                a.MoveWord(to, Rax);
                a.MoveWord(upper, Gpr.Rcx);
                a.Op("punpcklqdq", 16, to, upper); // punpcklqdq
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
            case PackedOp.Table: Table(o, to); break;
            case PackedOp.Add or PackedOp.Sub or PackedOp.Mul or PackedOp.And or PackedOp.Or or PackedOp.Xor or PackedOp.Min or PackedOp.Max or PackedOp.ShiftLeft
                or PackedOp.ShiftRight or PackedOp.Not or PackedOp.SwapBytes or PackedOp.Insert or PackedOp.Msg1 or PackedOp.Msg2 or PackedOp.Align or PackedOp.Halves:
                InPlace(o, to);
                break;
            case PackedOp.Store or PackedOp.Lane or PackedOp.CpuLane or PackedOp.AddHeld or PackedOp.SubHeld or PackedOp.Matches or PackedOp.Blend
                or PackedOp.Sums or PackedOp.Bits or PackedOp.Least:
                throw new UnreachableException($"`{o.PackedOp}` is no form of `u32x4`, or is emitted above");
            default:
                throw new UnreachableException($"`{o.PackedOp}` names no packed operation");
        }
    }

    /// <summary>Emits a <c>vpternlog</c>, which overwrites its first input. An input that is in the result's register already is exchanged with the first, and the table with it.</summary>
    void Table(Operation o, Xmm to) {
        var (x, y, z, table) = (Vector(o.Uses[0]), Vector(o.Uses[1]), Vector(o.Uses[2]), (byte)o.Number);
        if (x != to && (y == to || z == to)) {
            var third = y != to;
            (x, y, z) = third ? (z, y, x) : (y, x, z);
            table = Pir.Ternary.Exchanged(table, third);
        }
        a.Move(to, x);
        a.Op(o.Kind == Kind.U64 ? "pternlogq" : "pternlogd", o.Kind == Kind.U32 ? 16 : 32, to, y, z, table);
    }

    /// <summary>Emits an in-place packed operation. A commutative one whose second operand is in the result's register runs over that one.</summary>
    void InPlace(Operation o, Xmm to) {
        var u = o.Uses;
        // `palignr` puts the upper source operand first.
        var (x, y) = o.PackedOp == PackedOp.Align ? (u[1], u[0]) : (u[0], u.Length > 1 ? u[1] : default);
        if (u.Length > 1 && o.PackedOp != PackedOp.Insert && In(y, to) && !In(x, to)) {
            (x, y) = (y, x);
        }
        Into(to, x);
        switch (o.PackedOp) {
            case PackedOp.ShiftLeft: a.Op("pslld", 16, to, o.Number); break;
            case PackedOp.ShiftRight: a.Op("psrld", 16, to, o.Number); break;
            case PackedOp.Not: {
                var ones = Fresh(X15);
                a.Op("pcmpeqd", 16, ones, ones);  // pcmpeqd yields all ones for bitwise NOT.
                a.Op("pxor", 16, to, ones);
                break;
            }
            case PackedOp.SwapBytes: a.Op("pshufb", 16, to, Vector(y)); break;
            case PackedOp.Insert: a.Op("pinsrd", 4, to, Read(u[1], Rax), o.Number); break;
            case PackedOp.Msg1: a.Op("sha256msg1", 16, to, Vector(y)); break;
            case PackedOp.Msg2: a.Op("sha256msg2", 16, to, Vector(y)); break;
            case PackedOp.Align: a.Op("palignr", 16, to, Vector(y), o.Number); break;
            case PackedOp.Halves: a.Op("shufps", 16, to, Vector(y), o.Number); break;
            case PackedOp.Add: a.Op("paddd", 16, to, Vector(y)); break;
            case PackedOp.Sub: a.Op("psubd", 16, to, Vector(y)); break;
            case PackedOp.Mul: a.Op("pmulld", 16, to, Vector(y)); break;
            case PackedOp.And: a.Op("pand", 16, to, Vector(y)); break;
            case PackedOp.Or: a.Op("por", 16, to, Vector(y)); break;
            case PackedOp.Xor: a.Op("pxor", 16, to, Vector(y)); break;
            case PackedOp.Min: a.Op("pminud", 16, to, Vector(y)); break;
            case PackedOp.Max: a.Op("pmaxud", 16, to, Vector(y)); break;
            default:
                throw new UnreachableException($"`{o.PackedOp}` is not emitted in place");
        }
    }
}
