using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>An operand before registers are chosen: a virtual register, or a constant's bits extended to 64.</summary>
public readonly record struct Operand(int Register, ulong Constant) {
    public static Operand Reg(int r) => new(r, 0);
    public static Operand Const(ulong v) => new(-1, v);
    public bool IsConstant => Register < 0;
}

public enum Code : byte {
    Label, Jump, JumpUnless, Moves, Parameters, Return, Call,
    Arith, Unary, Compare, Select, Convert, Load, Store, Atomic, Advance, Table, AddressOf, Buffer, MultiplyWide, Carry, Packed,
}

/// <summary>
/// One machine operation on virtual registers. The emitter gives each its instructions once registers are chosen, so
/// an operation may name any mix of registers, frame slots and constants.
/// </summary>
public sealed class Operation(Code code, int[] defines, Operand[] uses) {
    public Code Code { get; } = code;
    public int[] Defines { get; } = defines;
    public Operand[] Uses { get; } = uses;
    /// <summary>The kind it works on; for a conversion, the result's.</summary>
    public Kind Kind { get; init; }
    public Kind From { get; init; }
    public Arith Arith { get; init; }
    public Mode Mode { get; init; }
    public UnaryOp UnaryOp { get; init; }
    public Cmp Cmp { get; init; }
    public ConvertOp ConvertOp { get; init; }
    public AtomicOp AtomicOp { get; init; }
    public PackedOp PackedOp { get; init; }
    /// <summary>A <see cref="Code.Carry"/> whose carry in is the flag an earlier one left (<see cref="Flags"/>).</summary>
    public bool ByFlag { get; init; }
    /// <summary>A load or store of the bytes in the other order (movbe).</summary>
    public bool Swapped { get; init; }
    /// <summary>A byte offset, a stride, a label's number or a buffer's place.</summary>
    public int Number { get; init; }
    public Symbol Symbol { get; init; }
    public CallShape? Call { get; init; }
}

/// <summary>Where a call's arguments and results go, and what it reaches: a symbol, or the address in the last use.</summary>
public sealed record CallShape(Symbol? Target, bool ThroughSlot, Symbol? Thunk, Place[] Arguments, Place[] Results);

public enum PlaceKind : byte { Gpr, Xmm, Stack }
/// <summary>Where the ABI puts a value: a register, or the n-th 8-byte stack slot.</summary>
public readonly record struct Place(PlaceKind Kind, int Number);

/// <summary>The ABI's argument and result places, read from the one table the spec's vectors check (<see cref="Abi.Locate"/>).</summary>
public static class Places {
    static readonly string[] Names = ["rax", "rcx", "rdx", "rbx", "rsp", "rbp", "rsi", "rdi", "r8", "r9", "r10", "r11", "r12", "r13", "r14", "r15"];

    public static Place[] Arguments(Convention c, IReadOnlyList<AbiType> args) => [.. Abi.Locate(c, args, null).Args.Select(Parse)];

    static Place Parse(string s) => s[0] switch {
        'x' => new(PlaceKind.Xmm, int.Parse(s[3..])),
        '[' => new(PlaceKind.Stack, int.Parse(s[5..^1]) / 8 - 1),
        _ => new(PlaceKind.Gpr, Array.IndexOf(Names, s)),
    };

    /// <summary>
    /// Results: two integers in rax and rdx, two floats in xmm0 and xmm1 (spec/abi.md §1). A function inside its
    /// module may give more: the rest lie above its stack arguments, in slots its caller made.
    /// </summary>
    public static Place[] Results(IReadOnlyList<AbiType> results, int stackArguments) {
        var places = new Place[results.Count];
        var (ints, floats, stack) = (0, 0, stackArguments);
        for (var i = 0; i < places.Length; i++) {
            places[i] = results[i] == AbiType.F32
                ? floats < 2 ? new(PlaceKind.Xmm, floats++) : new(PlaceKind.Stack, stack++)
                : ints < 2 ? new(PlaceKind.Gpr, ints++ == 0 ? (int)Gpr.Rax : (int)Gpr.Rdx) : new(PlaceKind.Stack, stack++);
        }
        return places;
    }

    public static int Stacked(IEnumerable<Place> places) => places.Where(p => p.Kind == PlaceKind.Stack).Select(p => p.Number + 1).DefaultIfEmpty(0).Max();
}

/// <summary>A function as machine operations, before and after allocation.</summary>
public sealed class MachineFunction(string name) {
    public string Name { get; } = name;
    public List<Operation> Operations { get; } = [];
    /// <summary>Whether each virtual register holds an f32 or four u32 (an xmm) or anything else (a general register).</summary>
    public List<bool> IsFloat { get; } = [];
    /// <summary>Whether it holds four u32, which a frame keeps in two slots.</summary>
    public List<bool> IsPacked { get; } = [];
    /// <summary>The whole 16s each buffer takes, which the frame reserves and the fill writes; <see cref="Operation.Number"/> indexes it.</summary>
    public List<int> Buffers { get; } = [];
    /// <summary>The 8-byte slots the calls it makes need below the frame.</summary>
    public int OutgoingSlots { get; set; }
    public bool MakesCalls { get; set; }
    public int Labels { get; set; }

    public int New(Kind k) {
        IsFloat.Add(k == Kind.F32);
        IsPacked.Add(false);
        return IsFloat.Count - 1;
    }

    public int NewPacked() {
        IsFloat.Add(true);
        IsPacked.Add(true);
        return IsFloat.Count - 1;
    }
}

/// <summary>
/// Instruction selection: PIR's CPU subset to machine operations, one scalar at a time (a vector is its lanes). A
/// compare whose one use is a branch becomes the branch. Structured control gives each merge its own registers, which
/// the arms move into (SSA destruction by parallel copies, Sreedhar et al. 1999).
/// </summary>
public sealed partial class Selector {
    readonly Module module;
    readonly bool executable;
    readonly Convention platform;
    readonly MachineFunction made;
    readonly Dictionary<string, Operand[]> values = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> useCounts = new(StringComparer.Ordinal);
    readonly Dictionary<string, Compare> deferred = new(StringComparer.Ordinal);
    readonly Function function;
    /// <summary>The value the newest load or unary operation made, and how many operations there were then: what a movbe is made of.</summary>
    (string Name, int Count) last;

    Selector(Module module, Function f, bool executable, Convention platform) {
        (this.module, this.executable, this.platform, function) = (module, executable, platform, f);
        made = new MachineFunction(f.Name);
        wide = new WideSelector(made);
        CountUses(f.Body);
        FindShuffles(f.Body);
    }

    /// <summary>The slot an image calls a <c>c</c> signature's platform thunk through (spec/image.md §2, kind 3).</summary>
    public static Symbol PlatformSlot(Signature c) => new(SymbolKind.Import, c.Text);

    /// <summary>
    /// Selects one function. An executable is for one platform, whose convention <paramref name="platform"/> gives a
    /// <c>c</c> call; an image serves both, and calls a <c>c</c> signature's platform thunk through its slot.
    /// </summary>
    public static MachineFunction Select(Module module, Function f, bool executable, Convention platform) {
        var s = new Selector(module, f, executable, platform);
        s.Parameters();
        s.Region(f.Body);
        Flags.Thread(s.made);
        return s.made;
    }

    void CountUses(Region r) {
        foreach (var i in r.Body) {
            foreach (var u in i.Uses) {
                useCounts[u.Name] = useCounts.GetValueOrDefault(u.Name) + 1;
            }
            foreach (var n in i.Regions) {
                CountUses(n);
            }
        }
    }

    // ---- helpers

    void Add(Operation o) => made.Operations.Add(o);
    Operand[] Of(Value v) => values[v.Name];
    Operand One(Value v) => values[v.Name][0];

    /// <summary>A bool the machine needs as a value, though its compare was held back for a branch.</summary>
    Operand[] Define(Value v) {
        if (Packed(v.Type)) {
            return values[v.Name] = [Operand.Reg(made.NewPacked())];
        }
        var regs = Enumerable.Range(0, v.Type.Lanes * Parts(v.Type.Kind)).Select(_ => Operand.Reg(made.New(Part(v.Type.Kind)))).ToArray();
        values[v.Name] = regs;
        return regs;
    }

    /// <summary>A 128-bit integer is two registers, its low word first; everything else is one for each lane.</summary>
    internal static bool Wide(Kind k) => k is Kind.I128 or Kind.U128;
    static int Parts(Kind k) => Wide(k) ? 2 : 1;
    static Kind Part(Kind k) => Wide(k) ? Kind.U64 : k;

    readonly WideSelector wide;
    Operand[] WideLane(Value v, int k) => Of(v) is { Length: 2 } one ? one : Of(v)[(2 * k)..(2 * k + 2)];
    void PerWide(Value result, Func<int, Operand[]> lane) => values[result.Name] = [.. Enumerable.Range(0, result.Type.Lanes).SelectMany(lane)];

    int Label() => made.Labels++;
    void Mark(int label) => Add(new Operation(Code.Label, [], []) { Number = label });
    void Jump(int label) => Add(new Operation(Code.Jump, [], []) { Number = label });

    void Moves(IEnumerable<Operand> to, IEnumerable<Operand> from) {
        var pairs = to.Zip(from).Where(p => p.First != p.Second).ToList();
        if (pairs.Count > 0) {
            Add(new Operation(Code.Moves, [.. pairs.Select(p => p.First.Register)], [.. pairs.Select(p => p.Second)]));
        }
    }

    /// <summary>Jumps unless a bool holds, by its compare when that was held back.</summary>
    void JumpUnless(Value condition, int label) {
        if (deferred.TryGetValue(condition.Name, out var c)) {
            Add(new Operation(Code.JumpUnless, [], [.. Of(c.A), .. Of(c.B)]) { Cmp = c.Op, Kind = c.A.Type.Kind, Number = label });
        } else {
            Add(new Operation(Code.JumpUnless, [], [One(condition), Operand.Const(0)]) { Cmp = Cmp.Ne, Kind = Kind.Bool, Number = label });
        }
    }

    static AbiType Abi(PType t) => Checker.AbiOf(PType.Of(Part(t.Kind))) ?? throw new Refusal("PIR04", $"the x86-64 back end has no {t.Kind.ToString().ToLowerInvariant()} yet; use f32, or convert on the GPU");
    static AbiType[] Flat(IEnumerable<PType> types) => [.. types.SelectMany(t => Enumerable.Repeat(Abi(t), t.Lanes * Parts(t.Kind)))];

    void Parameters() {
        var types = Flat(function.Params.Select(p => p.Type));
        var (defines, packed) = Arriving(function.Params);
        if (defines.Length > 0) {
            Add(new Operation(Code.Parameters, defines, []) { Call = new CallShape(null, false, null, Places.Arguments(Convention.Puck, types), []) });
        }
        packed();
    }

    /// <summary>Registers for values that arrive one scalar at a time, from a caller or a callee, and what then packs them.</summary>
    (int[] Defines, Action Packed) Arriving(Seq<Value> given) {
        var packs = new List<Action>();
        var defines = given.SelectMany(v => {
            if (!Packed(v.Type)) {
                return Define(v);
            }
            var lanes = Enumerable.Range(0, 4).Select(_ => Operand.Reg(made.New(Kind.U32))).ToArray();
            packs.Add(() => values[v.Name] = [Pack(PackedOp.Build, 0, lanes)]);
            return lanes;
        }).Select(o => o.Register).ToArray();
        return (defines, () => packs.ForEach(p => p()));
    }

    /// <summary>A constant's bits as its register holds it: extended to 64 by its type (spec/abi.md §1).</summary>
    static ulong Extended(PType t, UInt128 bits) => t.IsFloat ? (ulong)bits : (ulong)(Literals.Value(t, bits) & ulong.MaxValue);

    // ---- instructions

    void Region(Region r) {
        foreach (var i in r.Body) {
            if (!i.IsTerminator) {
                Instruction(i);
            } else if (i is Return ret) {
                var shape = Flat(function.Results);
                var stack = Places.Stacked(Places.Arguments(Convention.Puck, Flat(function.Params.Select(p => p.Type))));
                Add(new Operation(Code.Return, [], [.. ret.Values.SelectMany(Scalars)]) { Call = new CallShape(null, false, null, [], Places.Results(shape, stack)) });
            }
        }
    }

    void Lanes(Value result, Func<int, Operation> make) {
        for (var k = 0; k < result.Type.Lanes; k++) {
            Add(make(k));
        }
    }

    static Operand Lane(Operand[] v, int k) => v[v.Length == 1 ? 0 : k];

    void Instruction(Instr instr) {
        if (SelectPacked(instr)) {
            return;
        }
        switch (instr) {
            case Const c:
                values[c.Result.Name] = Wide(c.Result.Type.Kind) ? [.. c.Lanes.SelectMany(WideSelector.Constant)] : [.. c.Lanes.Select(l => Operand.Const(Extended(c.Result.Type.Element, l)))];
                break;
            case Prove p:
                values[p.Result.Name] = Of(p.A);
                break;
            case Binary b when Wide(b.Result.Type.Kind):
                PerWide(b.Result, k => wide.Arithmetic(b.Op, b.Mode, b.Result.Type.Kind, WideLane(b.A, k), WideLane(b.B, k)));
                break;
            case Unary u when Wide(u.Result.Type.Kind):
                PerWide(u.Result, k => wide.Unary(u.Op, WideLane(u.A, k)));
                break;
            case Select s when Wide(s.Result.Type.Kind): {
                var (c, x, y, d) = (One(s.Cond), Of(s.A), Of(s.B), Define(s.Result));
                for (var k = 0; k < d.Length; k++) {
                    Add(new Operation(Code.Select, [d[k].Register], [c, x[k], y[k]]) { Kind = Kind.U64 });
                }
                break;
            }
            case Clamp c when Wide(c.Result.Type.Kind): {
                var kind = c.Result.Type.Kind;
                PerWide(c.Result, k => wide.Arithmetic(Arith.Min, Mode.Proved, kind, wide.Arithmetic(Arith.Max, Mode.Proved, kind, WideLane(c.X, k), WideLane(c.Lo, k)), WideLane(c.Hi, k)));
                break;
            }
            case Conversion c when Wide(c.A.Type.Kind) || Wide(c.Result.Type.Kind):
                PerWide(c.Result, k => wide.Convert(c.Op, c.A.Type.Kind, c.Result.Type.Kind, Wide(c.A.Type.Kind) ? WideLane(c.A, k) : [Of(c.A)[k]]));
                break;
            case MultiplyWide m: {
                var d = Define(m.Result);
                Add(new Operation(Code.MultiplyWide, [d[0].Register, d[1].Register], [One(m.A), One(m.B)]) { Kind = m.A.Type.Kind });
                break;
            }
            case Carry c: {
                var uses = new[] { One(c.A), One(c.B), One(c.In) };
                Add(new Operation(Code.Carry, [Define(c.Result)[0].Register, Define(c.Out)[0].Register], uses) { Arith = c.Borrow ? Arith.Sub : Arith.Add });
                break;
            }
            case Binary b: {
                var (x, y, d) = (Of(b.A), Of(b.B), Define(b.Result));
                Lanes(b.Result, k => new Operation(Code.Arith, [d[k].Register], [Lane(x, k), Lane(y, k)]) { Arith = b.Op, Mode = b.Mode, Kind = b.Result.Type.Kind });
                break;
            }
            case Unary { Op: UnaryOp.Bswap } u when u.A.Type.Kind != Kind.U16 && useCounts[u.A.Name] == 1 && last == (u.A.Name, made.Operations.Count) && made.Operations[^1] is { Code: Code.Load } l:
                // Nothing else reads the word as it lay, and nothing came between: one load takes it turned.
                made.Operations[^1] = new Operation(Code.Load, [Define(u.Result)[0].Register], l.Uses) { Number = l.Number, Kind = l.Kind, Swapped = true };
                break;
            case Unary u: {
                var (x, d) = (Of(u.A), Define(u.Result));
                last = (u.Result.Name, made.Operations.Count + 1);
                Lanes(u.Result, k => new Operation(Code.Unary, [d[k].Register], [x[k]]) { UnaryOp = u.Op, Kind = u.Result.Type.Kind });
                break;
            }
            case Compare c:
                if (useCounts.GetValueOrDefault(c.Result.Name) == 1 && UsedByBranch(c.Result.Name)) {
                    deferred.Add(c.Result.Name, c);
                } else {
                    Operand[] operands = [.. Of(c.A), .. Of(c.B)];
                    Add(new Operation(Code.Compare, [Define(c.Result)[0].Register], operands) { Cmp = c.Op, Kind = c.A.Type.Kind });
                }
                break;
            case Select s: {
                var (c, x, y, d) = (One(s.Cond), Of(s.A), Of(s.B), Define(s.Result));
                Lanes(s.Result, k => new Operation(Code.Select, [d[k].Register], [c, x[k], y[k]]) { Kind = s.Result.Type.Kind });
                break;
            }
            case Clamp c: {
                var (x, lo, hi, d) = (Of(c.X), Of(c.Lo), Of(c.Hi), Define(c.Result));
                for (var k = 0; k < d.Length; k++) {
                    var raised = Operand.Reg(made.New(c.Result.Type.Kind));
                    Add(new Operation(Code.Arith, [raised.Register], [x[k], lo[k]]) { Arith = Arith.Max, Kind = c.Result.Type.Kind });
                    Add(new Operation(Code.Arith, [d[k].Register], [raised, hi[k]]) { Arith = Arith.Min, Kind = c.Result.Type.Kind });
                }
                break;
            }
            case Conversion c:
                Conversion(c);
                break;
            case Construct c:
                values[c.Result.Name] = [.. c.Parts.SelectMany(Of)];
                break;
            case Extract e:
                values[e.Result.Name] = Wide(e.Result.Type.Kind) ? WideLane(e.Vector, e.Lane) : [Of(e.Vector)[e.Lane]];
                break;
            case Insert x: {
                var lanes = (Operand[])Of(x.Vector).Clone();
                Of(x.Part).CopyTo(lanes, x.Lane * Parts(x.Part.Type.Kind));
                values[x.Result.Name] = lanes;
                break;
            }
            case Load l: {
                var (at, d, kind) = (One(l.Address), Define(l.Result), Part(l.Result.Type.Kind));
                for (var k = 0; k < d.Length; k++) {
                    Add(new Operation(Code.Load, [d[k].Register], [at]) { Number = l.Offset + k * Size(kind), Kind = kind });
                }
                last = (l.Result.Name, d.Length == 1 ? made.Operations.Count : -1);
                break;
            }
            case Pir.Store s: {
                var (at, v, kind) = (One(s.Address), Of(s.Stored), Part(s.Stored.Type.Kind));
                if (s.Stored.Type.Kind is Kind.U32 or Kind.U64 && useCounts[s.Stored.Name] == 1 && last == (s.Stored.Name, made.Operations.Count) && made.Operations[^1] is { Code: Code.Unary, UnaryOp: UnaryOp.Bswap } turn) {
                    made.Operations[^1] = new Operation(Code.Store, [], [at, turn.Uses[0]]) { Number = s.Offset, Kind = kind, Swapped = true };
                    break;
                }
                for (var k = 0; k < v.Length; k++) {
                    Add(new Operation(Code.Store, [], [at, v[k]]) { Number = s.Offset + k * Size(kind), Kind = kind });
                }
                break;
            }
            case Atomic x: {
                var uses = x.Uses.Select(One).ToArray();
                Add(new Operation(Code.Atomic, [Define(x.Result)[0].Register], uses) { AtomicOp = x.Op, Number = x.Offset, Kind = x.Result.Type.Kind });
                break;
            }
            case Offset o: {
                var at = One(o.Address);
                Add(new Operation(Code.Advance, [Define(o.Result)[0].Register], [at, Operand.Const((ulong)(long)o.Bytes)]) { Number = 1 });
                break;
            }
            case Indexed x: {
                var uses = new[] { One(x.Address), One(x.Count) };
                Add(new Operation(Code.Advance, [Define(x.Result)[0].Register], uses) { Number = x.Stride });
                break;
            }
            case Lookup l: {
                var (at, d, kind) = (One(l.Index), Define(l.Result), Part(l.Result.Type.Kind));
                if (d.Length == 2) {
                    at = wide.Word(Arith.Shl, Kind.U64, at, Operand.Const(1));  // an address scales by 8 at most
                }
                for (var k = 0; k < d.Length; k++) {
                    Add(new Operation(Code.Table, [d[k].Register], [at]) { Symbol = new(SymbolKind.Table, l.Table), Kind = kind, Number = 8 * k });
                }
                break;
            }
            case AddressOf a: {
                var kind = module.Cells.Contains(a.Symbol) ? SymbolKind.Cell : module.Tables.Any(t => t.Name == a.Symbol) ? SymbolKind.Table : SymbolKind.Function;
                var foreign = kind == SymbolKind.Function && module.Functions.First(f => f.Name == a.Symbol).Inbound != Convention.Puck;
                var symbol = foreign ? Thunks.Inbound(a.Symbol) : new Symbol(kind, a.Symbol);
                Add(new Operation(Code.AddressOf, [Define(a.Result)[0].Register], []) { Symbol = symbol, Number = kind == SymbolKind.Cell && !executable ? 1 : 0 });
                break;
            }
            case Pir.Stack s:
                made.Buffers.Add((s.Bytes + 15) / 16 * 16);
                Add(new Operation(Code.Buffer, [Define(s.Result)[0].Register], []) { Number = made.Buffers.Count - 1 });
                break;
            case Pir.Call c:
                Call(c);
                break;
            case CallPointer c: {
                var types = Flat(c.Args.Select(a => a.Type));
                var signature = new Signature(c.Convention, types, c.Results.Count == 0 ? null : Abi(c.Results[0].Type), c.Variadic);
                if (c.Convention == Convention.C && !executable) {
                    CallThrough(c.Results, c.Args, types, PlatformSlot(signature), true, null, One(c.Target));
                } else {
                    CallThrough(c.Results, c.Args, types, null, false, c.Convention == Convention.Puck ? null : Thunks.Outbound(signature.On(platform)), One(c.Target));
                }
                break;
            }
            case If i:
                If(i);
                break;
            case Loop l:
                Loop(l);
                break;
            default:
                throw new Refusal("PIR08", $"the x86-64 back end was given {instr.GetType().Name.ToLowerInvariant()}, which is GPU code; compile the function's CPU form");
        }
    }

    readonly HashSet<string> branches = new(StringComparer.Ordinal);
    bool branchesFound;

    bool UsedByBranch(string name) {
        if (!branchesFound) {
            branchesFound = true;
            void Find(Region r) {
                foreach (var i in r.Body) {
                    if (i is If x) {
                        branches.Add(x.Cond.Name);
                    } else if (i is Next { While: { } w }) {
                        branches.Add(w.Name);
                    }
                    foreach (var n in i.Regions) {
                        Find(n);
                    }
                }
            }
            Find(function.Body);
        }
        return branches.Contains(name);
    }

    internal static int Size(Kind k) => k switch {
        Kind.Bool or Kind.I8 or Kind.U8 => 1, Kind.I16 or Kind.U16 or Kind.Snorm16 or Kind.F16 => 2,
        Kind.I32 or Kind.U32 or Kind.Fixed32 or Kind.F32 => 4, Kind.I128 or Kind.U128 => 16, _ => 8,
    };

    internal static bool Signed(Kind k) => k is >= Kind.I8 and <= Kind.I128 or Kind.Fixed or Kind.Fixed32 or Kind.Snorm16;

    /// <summary>A widening keeps its register: every value is already extended to 64 bits.</summary>
    void Conversion(Conversion c) {
        var (from, to, x) = (c.A.Type.Kind, c.Result.Type.Kind, Of(c.A));
        var same = c.Op == ConvertOp.Convert && ((c.A.Type.IsInt && c.Result.Type.IsInt) || (from, to) is (Kind.Fixed32, Kind.Fixed) or (Kind.Ptr, Kind.U64) or (Kind.U64, Kind.Ptr));
        if (same) {
            values[c.Result.Name] = x;
            return;
        }
        var d = Define(c.Result);
        Lanes(c.Result, k => new Operation(Code.Convert, [d[k].Register], [x[k]]) { ConvertOp = c.Op, From = from, Kind = to });
    }

    void Call(Pir.Call c) {
        var types = Flat(c.Args.Select(a => a.Type));
        if (module.Externals.FirstOrDefault(e => e.Name == c.Callee) is { } e) {
            if (e.Convention == Convention.Puck) {
                CallThrough(c.Results, c.Args, types, executable ? new(SymbolKind.Function, e.Name) : new(SymbolKind.Import, e.Name), !executable, null, null);
            } else {
                var signature = new Signature(e.Convention, types, e.Results.Count == 0 ? null : Abi(e.Results[0]), e.Variadic).On(platform);
                CallThrough(c.Results, c.Args, types, new(SymbolKind.Import, e.Name), true, Thunks.Outbound(signature), null);
            }
        } else {
            CallThrough(c.Results, c.Args, types, new(SymbolKind.Function, c.Callee), false, null, null);
        }
    }

    void CallThrough(Seq<Value> results, Seq<Value> args, AbiType[] types, Symbol? target, bool throughSlot, Symbol? thunk, Operand? address) {
        var at = Places.Arguments(Convention.Puck, types);
        var stack = Places.Stacked(at);
        var to = Places.Results(Flat(results.Select(r => r.Type)), stack);
        made.MakesCalls = true;
        made.OutgoingSlots = Math.Max(made.OutgoingSlots, Math.Max(stack, Places.Stacked(to)));
        var uses = args.SelectMany(Scalars).ToList();
        if (address is { } a) {
            uses.Add(a);
        }
        var (defines, packed) = Arriving(results);
        Add(new Operation(Code.Call, defines, [.. uses]) { Call = new CallShape(target, throughSlot, thunk, at, to) });
        packed();
    }

    void If(If i) {
        var (otherwise, end) = (Label(), Label());
        JumpUnless(i.Cond, otherwise);
        var results = i.Results.Select(Define).ToList();
        void Arm(Region? r) {
            if (r is null) {
                return;
            }
            Region(r);
            Moves(results.SelectMany(x => x), ((Yield)r.Body[^1]).Values.SelectMany(Of));
        }
        Arm(i.Then);
        if (i.Else is null) {
            Mark(otherwise);
            return;
        }
        Jump(end);
        Mark(otherwise);
        Arm(i.Else);
        Mark(end);
    }

    /// <summary>The body runs, then runs again while its condition holds and the count is below the bound (spec/pir.md §3.1).</summary>
    void Loop(Loop l) {
        var counter = Operand.Reg(made.New(Kind.U64));
        var ps = l.Body.Params;
        var carried = new List<Operand>();
        for (var k = 0; k < ps.Count; k++) {
            if (l.Index && k == 0) {
                values[ps[0].Name] = [counter];
            } else {
                carried.AddRange(Define(ps[k]));
            }
        }
        var once = l.Bound == 1;
        Moves([counter, .. carried], [Operand.Const(0), .. l.Inits.SelectMany(Of)]);
        var (head, exit) = (Label(), Label());
        if (!once) {
            Mark(head);
        }
        Region(l.Body);
        var next = (Next)l.Body.Body[^1];
        var given = next.Values.SelectMany(Of).ToList();
        var results = l.Results.Select(Define).ToList();
        if (!once) {
            if (next.While is { } w) {
                JumpUnless(w, exit);
            }
            var up = Operand.Reg(made.New(Kind.U64));
            Add(new Operation(Code.Arith, [up.Register], [counter, Operand.Const(1)]) { Arith = Arith.Add, Mode = Mode.Wrap, Kind = Kind.U64 });
            Add(new Operation(Code.JumpUnless, [], [up, Operand.Const((ulong)l.Bound)]) { Cmp = Cmp.Lt, Kind = Kind.U64, Number = exit });
            Moves([counter, .. carried], [up, .. given]);
            Jump(head);
            Mark(exit);
        }
        Moves(results.SelectMany(x => x), given);
    }
}
