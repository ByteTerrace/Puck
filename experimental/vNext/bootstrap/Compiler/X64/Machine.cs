using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>
/// An operand before registers are chosen: a virtual register, or what takes none: a constant's bits extended to 64, the address of
/// a frame buffer or of a symbol (made by a <c>lea</c> wherever a register must hold it: rematerialization, Briggs, Cooper and
/// Torczon 1992), or memory, whose base and index are further uses of the same operation, so that they are seen to live.
/// </summary>
public readonly record struct Operand(int Register, ulong Constant) {
    const int Plain = -1, InFrame = -2, ToSymbol = -3, Loaded = -4, None = 255;
    public static Operand Reg(int r) => new(r, 0);
    public static Operand Const(ulong v) => new(Plain, v);
    /// <summary>The address some bytes into the n-th of <see cref="MachineFunction.Buffers"/>, or past the n-th of its symbols.</summary>
    public static Operand Buffer(int number, int past = 0) => new(InFrame, (ulong)number << 32 | (uint)past);
    public static Operand Of(int symbol, int past = 0) => new(ToSymbol, (ulong)symbol << 32 | (uint)past);
    /// <summary>The memory at <c>uses[from] + uses[index] × scale + past</c>.</summary>
    public static Operand Memory(int from, int? index, int scale, int past) => new(Loaded, (ulong)(uint)past | (ulong)scale << 32 | (ulong)from << 40 | (ulong)(index ?? None) << 48);

    public bool IsRegister => Register >= 0;
    public bool IsConstant => Register == Plain;
    public bool IsBuffer => Register == InFrame;
    public bool IsSymbol => Register == ToSymbol;
    public bool IsMemory => Register == Loaded;
    /// <summary>A buffer's or a symbol's number.</summary>
    public int Number => (int)(Constant >> 32);
    public int Past => (int)(uint)Constant;
    public int Scale => (int)(Constant >> 32 & 255);
    public int From => (int)(Constant >> 40 & 255);
    public int? Index => (int)(Constant >> 48 & 255) is var i && i == None ? null : i;

    /// <summary>The same buffer's or symbol's address, another number of bytes past its start.</summary>
    public Operand At(int past) => new(Register, Constant & ~(ulong)uint.MaxValue | (uint)past);
}

public enum Code : byte {
    Label, Jump, JumpUnless, Turn, Moves, Parameters, Return, Call,
    Arith, Unary, Compare, Select, Convert, Load, Store, Update, Atomic, Address, AddressOf, Buffer, MultiplyWide, Carry, Packed,
}

/// <summary>
/// One machine operation on virtual registers. The emitter gives each its instructions once registers are chosen, so
/// an operation may name any mix of registers, frame slots and constants.
/// </summary>
public sealed class Operation(Code code, int[] defines, Operand[] uses) {
    public Code Code { get; } = code;
    public int[] Defines { get; } = defines;
    public Operand[] Uses { get; } = uses;
    /// <summary>The kind it works on; for a conversion or a choice, the result's, and <see cref="From"/> is what is converted or compared.</summary>
    public Kind Kind { get; init; }
    public Kind From { get; init; }
    /// <summary>The kind its condition compares: every condition is of the first two uses, by <see cref="Cmp"/>.</summary>
    public Kind Compares => Code == Code.Select ? From : Kind;
    /// <summary>Whether the condition is of the bits the two uses share, against none, and not of the one against the other.</summary>
    public bool Tests { get; init; }
    /// <summary>The size and the sign of a word this operation takes from memory where it might take a register; a 128-bit one takes it by words.</summary>
    public (int Size, bool Signed) Takes => (Code is Code.Convert or Code.Select ? From : Kind) is var k && Selector.Wide(k) ? (8, false) : (Selector.Size(k), Selector.Signed(k));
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
    /// <summary>A label's number, a buffer's, or an instruction's immediate.</summary>
    public int Number { get; init; }
    public Symbol Symbol { get; init; }
    public CallShape? Call { get; init; }

    /// <summary>The same operation on other uses, its condition turned or made a test of bits of this kind.</summary>
    public Operation With(Operand[] uses, Cmp? cmp = null, Kind? tests = null) => new(Code, Defines, uses) {
        Kind = Code == Code.Select ? Kind : tests ?? Kind, From = Code == Code.Select ? tests ?? From : From, Arith = Arith, Mode = Mode, UnaryOp = UnaryOp, Cmp = cmp ?? Cmp, ConvertOp = ConvertOp,
        AtomicOp = AtomicOp, PackedOp = PackedOp, ByFlag = ByFlag, Swapped = Swapped, Number = Number, Symbol = Symbol, Call = Call, Tests = Tests || tests is not null,
    };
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
    /// <summary>What <see cref="Operand.Of"/> names, and how many bytes it has.</summary>
    public List<(Symbol Symbol, int Bytes)> Symbols { get; } = [];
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
/// compare whose one use is a branch becomes the branch, and an address only memory is read or written at becomes those
/// instructions' operand. Structured control gives each merge its own registers, which
/// the arms move into (SSA destruction by parallel copies, Sreedhar et al. 1999).
/// </summary>
public sealed partial class Selector {
    readonly Module module;
    readonly bool executable;
    readonly Convention platform;
    readonly MachineFunction made;
    readonly Dictionary<string, Operand[]> values = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> useCounts = new(StringComparer.Ordinal);
    /// <summary>Conditions that only a jump or a choice takes, which are its flags and never a value.</summary>
    readonly Dictionary<string, Instr> deferred = new(StringComparer.Ordinal);
    readonly HashSet<string> conditions = new(StringComparer.Ordinal);
    readonly Function function;
    /// <summary>The value the newest load or unary operation made, and how many operations there were then: what a movbe is made of.</summary>
    (string Name, int Count) last;

    /// <summary>An address as one instruction takes it.</summary>
    readonly record struct Address(Operand From, Operand? Index, int Scale, int Past);
    /// <summary>Addresses no register holds, by the value's name.</summary>
    readonly Dictionary<string, Address> addresses = new(StringComparer.Ordinal);
    /// <summary>How many of an address's uses take it apart: a load's, a store's, and those of an address some bytes on.</summary>
    readonly Dictionary<string, int> reached = new(StringComparer.Ordinal);

    Selector(Module module, Function f, bool executable, Convention platform) {
        (this.module, this.executable, this.platform, function) = (module, executable, platform, f);
        made = new MachineFunction(f.Name);
        wide = new WideSelector(made);
        CountUses(f.Body);
        FindConditions(f.Body);
        FindShuffles(f.Body);
    }

    /// <summary>The slot an image calls a <c>c</c> signature's platform thunk through (spec/image.md §2, kind 3).</summary>
    public static Symbol PlatformSlot(Signature c) => new(SymbolKind.Import, c.Text);

    /// <summary>
    /// Selects one function. An executable is for one platform, whose convention <paramref name="platform"/> gives a
    /// <c>c</c> call; an image serves both, and calls a <c>c</c> signature's platform thunk through its slot.
    /// </summary>
    public static MachineFunction Select(Module module, Function f, bool executable, Convention platform) {
        f = Values.Run(module, f);
        var s = new Selector(module, f, executable, platform);
        s.Parameters();
        s.Region(f.Body);
        Joins.Run(s.made, f.Effect == Effect.Node);
        Flags.Thread(s.made);
        return s.made;
    }

    void CountUses(Region r) {
        foreach (var i in r.Body) {
            foreach (var u in i.Uses) {
                useCounts[u.Name] = useCounts.GetValueOrDefault(u.Name) + 1;
            }
            if (i switch { Load l => l.Address, Pir.Store s => s.Address, Atomic a => a.Address, Offset o => o.Address, _ => null } is { } at) {
                reached[at.Name] = reached.GetValueOrDefault(at.Name) + 1;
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

    internal static Cmp Mirrored(Cmp c) => c switch { Cmp.Lt => Cmp.Gt, Cmp.Le => Cmp.Ge, Cmp.Gt => Cmp.Lt, Cmp.Ge => Cmp.Le, _ => c };
    static Cmp Inverse(Cmp c) => c switch { Cmp.Eq => Cmp.Ne, Cmp.Ne => Cmp.Eq, Cmp.Lt => Cmp.Ge, Cmp.Le => Cmp.Gt, Cmp.Gt => Cmp.Le, _ => Cmp.Lt };

    /// <summary>A compare's operands and what holds of them, a constant on the right where there is one.</summary>
    (Operand[] Uses, Cmp Cmp) Compared(Compare c) {
        var (x, y) = (Of(c.A), Of(c.B));
        return x[0].IsConstant && x.Length == 1 && c.A.Type.Kind != Kind.F32 ? ([.. y, .. x], Mirrored(c.Op)) : ([.. x, .. y], c.Op);
    }

    /// <summary>
    /// Jumps where a condition is as given. A compare held back for this is the jump's own flags, and what joins conditions is a jump for
    /// each, so the second is only asked where the first leaves it open.
    /// </summary>
    void Branch(Value condition, bool when, int label) {
        switch (deferred.GetValueOrDefault(condition.Name)) {
            case Compare c when when && c.A.Type.Kind == Kind.F32: {
                // Its inverse is another compare where one of them is no number.
                var past = Label();
                Branch(condition, false, past);
                Jump(label);
                Mark(past);
                break;
            }
            case Compare c: {
                var (uses, cmp) = Compared(c);
                Add(new Operation(Code.JumpUnless, [], uses) { Cmp = when ? Inverse(cmp) : cmp, Kind = c.A.Type.Kind, Number = label });
                break;
            }
            case Unary n:
                Branch(n.A, !when, label);
                break;
            case Binary b when b.Op == Arith.Or == when:
                Branch(b.A, when, label);
                Branch(b.B, when, label);
                break;
            case Binary b: {
                var past = Label();
                Branch(b.A, !when, past);
                Branch(b.B, when, label);
                Mark(past);
                break;
            }
            default:
                Add(new Operation(Code.JumpUnless, [], [One(condition), Operand.Const(0)]) { Cmp = when ? Cmp.Eq : Cmp.Ne, Kind = Kind.Bool, Number = label });
                break;
        }
    }

    /// <summary>A bool as a number, 1 or 0, is the bool's own register.</summary>
    static bool IsBit(Select s, Func<Value, UInt128?> constant) => s.Result.Type is { IsInt: true, IsVector: false } && constant(s.A) == UInt128.One && constant(s.B) == UInt128.Zero;

    /// <summary>Whether a choice is one move by the flags of its condition.</summary>
    static bool IsMove(Select s) => !Packed(s.Result.Type) && s.Result.Type.Lanes * Parts(s.Result.Type.Kind) == 1;

    /// <summary>What is used once, by a jump or a choice; and what joins such conditions, with each that only it uses.</summary>
    void FindConditions(Region body) {
        var (made, constants) = (new Dictionary<string, Instr>(StringComparer.Ordinal), new Dictionary<string, UInt128>(StringComparer.Ordinal));
        var jumps = new Stack<string>();
        foreach (var i in Rewrite.All(body)) {
            switch (i) {
                case Const { Result.Type.IsVector: false } c: constants[c.Result.Name] = c.Lanes[0]; break;
                case Compare c: made[c.Result.Name] = c; break;
                case Binary { Result.Type: { Kind: Kind.Bool, IsVector: false }, Op: Arith.And or Arith.Or } b: made[b.Result.Name] = b; break;
                case Unary { Result.Type: { Kind: Kind.Bool, IsVector: false }, Op: UnaryOp.Not } n: made[n.Result.Name] = n; break;
                case If x: jumps.Push(x.Cond.Name); break;
                case Select s when IsMove(s) && !IsBit(s, v => constants.TryGetValue(v.Name, out var c) ? c : null) && made.GetValueOrDefault(s.Cond.Name) is Compare { A.Type.Kind: not (Kind.F32 or Kind.I128 or Kind.U128) } && useCounts[s.Cond.Name] == 1:
                    conditions.Add(s.Cond.Name);
                    break;
                case Loop l when ((Next)l.Body.Body[^1]).While is { } w: jumps.Push(w.Name); break;
            }
        }
        while (jumps.TryPop(out var name)) {
            if (useCounts[name] == 1 && made.TryGetValue(name, out var i) && conditions.Add(name) && i is not Compare) {
                foreach (var u in i.Uses) {
                    jumps.Push(u.Name);
                }
            }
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

    // ---- addresses

    /// <summary>A buffer's or a symbol's address some bytes on, where that needs no register: near the buffer, and inside what the symbol names.</summary>
    Operand? Moved(Operand from, long by) => from.IsBuffer && from.Past + by is >= -(1 << 20) and <= 1 << 20 || from.IsSymbol && from.Past + by is >= 0 and var past && past < made.Symbols[from.Number].Bytes
        ? from.At((int)(from.Past + by)) : null;

    Address At(Value address) => addresses.TryGetValue(address.Name, out var p) ? p : new(One(address), null, 1, 0);

    /// <summary>An address, as the operand of what reads and writes there; in a register too where anything wants it as a value.</summary>
    void Reach(Value result, Address p) {
        if (p.Index is null && Moved(p.From, p.Past) is { } near) {
            values[result.Name] = [near];
        } else if (useCounts.GetValueOrDefault(result.Name) == reached.GetValueOrDefault(result.Name)) {
            addresses[result.Name] = p;
        } else {
            Add(new Operation(Code.Address, [Define(result)[0].Register], Memory(p, 0)));
        }
    }

    /// <summary>The uses of an operation on memory: the memory, the operands given, and the registers the address is made of.</summary>
    Operand[] Memory(Address p, long past, params ReadOnlySpan<Operand> others) {
        past += p.Past;
        if (p.Index is { IsConstant: true } n && (long)n.Constant * p.Scale + past is >= int.MinValue and <= int.MaxValue and var whole && (long)n.Constant is >= int.MinValue and <= int.MaxValue) {
            (p, past) = (p with { Index = null }, whole);
        }
        if (Moved(p.From, past) is { } near) {
            (p, past) = (p with { From = near }, 0);
        } else if (past is < int.MinValue or > int.MaxValue) {
            var at = Operand.Reg(made.New(Kind.Ptr));
            Add(new Operation(Code.Address, [at.Register], Memory(p with { Past = 0 }, p.Past)));
            (p, past) = (new(at, null, 1, 0), past - p.Past);
        }
        var from = 1 + others.Length;
        var memory = Operand.Memory(from, p.Index is null ? null : from + 1, p.Scale, (int)past);
        return p.Index is { } index ? [memory, .. others, p.From, index] : [memory, .. others, p.From];
    }

    static Operand Lane(Operand[] v, int k) => v[v.Length == 1 ? 0 : k];

    void Instruction(Instr instr) {
        if (instr is Compare or Binary or Unary && conditions.Contains(instr.Defines.First().Name)) {
            deferred.Add(instr.Defines.First().Name, instr);
            return;
        }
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
                    Add(new Operation(Code.Select, [d[k].Register], [c, Operand.Const(0), x[k], y[k]]) { Cmp = Cmp.Ne, From = Kind.Bool, Kind = Kind.U64 });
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
                Add(new Operation(Code.Carry, [Define(c.Result)[0].Register, Define(c.Out)[0].Register], uses) { Arith = c.Borrow ? Arith.Sub : Arith.Add, Kind = Kind.U64 });
                break;
            }
            case Binary b: {
                var (x, y, d) = (Of(b.A), Of(b.B), Define(b.Result));
                Lanes(b.Result, k => new Operation(Code.Arith, [d[k].Register], [Lane(x, k), Lane(y, k)]) { Arith = b.Op, Mode = b.Mode, Kind = b.Result.Type.Kind });
                break;
            }
            case Unary { Op: UnaryOp.Bswap } u when u.A.Type.Kind != Kind.U16 && useCounts[u.A.Name] == 1 && last == (u.A.Name, made.Operations.Count) && made.Operations[^1] is { Code: Code.Load } l:
                // Nothing else reads the word as it lay, and nothing came between: one load takes it turned.
                made.Operations[^1] = new Operation(Code.Load, [Define(u.Result)[0].Register], l.Uses) { Kind = l.Kind, Swapped = true };
                break;
            case Unary u: {
                var (x, d) = (Of(u.A), Define(u.Result));
                last = (u.Result.Name, made.Operations.Count + 1);
                Lanes(u.Result, k => new Operation(Code.Unary, [d[k].Register], [x[k]]) { UnaryOp = u.Op, Kind = u.Result.Type.Kind });
                break;
            }
            case Compare c: {
                var (uses, cmp) = Compared(c);
                Add(new Operation(Code.Compare, [Define(c.Result)[0].Register], uses) { Cmp = cmp, Kind = c.A.Type.Kind });
                break;
            }
            case Select s when IsBit(s, v => Of(v) is [{ IsConstant: true } c] ? c.Constant : null):
                values[s.Result.Name] = Of(s.Cond);
                break;
            case Select s when IsMove(s): {
                var (uses, cmp, kind) = deferred.GetValueOrDefault(s.Cond.Name) is Compare c && Compared(c) is var held ? (held.Uses, held.Cmp, c.A.Type.Kind) : ([One(s.Cond), Operand.Const(0)], Cmp.Ne, Kind.Bool);
                Add(new Operation(Code.Select, [Define(s.Result)[0].Register], [.. uses, One(s.A), One(s.B)]) { Cmp = cmp, From = kind, Kind = s.Result.Type.Kind });
                break;
            }
            case Select s: {
                var (c, x, y, d) = (One(s.Cond), Of(s.A), Of(s.B), Define(s.Result));
                Lanes(s.Result, k => new Operation(Code.Select, [d[k].Register], [c, Operand.Const(0), x[k], y[k]]) { Cmp = Cmp.Ne, From = Kind.Bool, Kind = s.Result.Type.Kind });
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
                var (at, d, kind) = (At(l.Address), Define(l.Result), Part(l.Result.Type.Kind));
                for (var k = 0; k < d.Length; k++) {
                    Add(new Operation(Code.Load, [d[k].Register], Memory(at, l.Offset + (long)k * Size(kind))) { Kind = kind });
                }
                last = (l.Result.Name, d.Length == 1 ? made.Operations.Count : -1);
                break;
            }
            case Pir.Store s: {
                var (at, v, kind) = (At(s.Address), Of(s.Stored), Part(s.Stored.Type.Kind));
                if (s.Stored.Type.Kind is Kind.U32 or Kind.U64 && useCounts[s.Stored.Name] == 1 && last == (s.Stored.Name, made.Operations.Count) && made.Operations[^1] is { Code: Code.Unary, UnaryOp: UnaryOp.Bswap } turn) {
                    made.Operations.RemoveAt(made.Operations.Count - 1);
                    Add(new Operation(Code.Store, [], Memory(at, s.Offset, turn.Uses[0])) { Kind = kind, Swapped = true });
                    break;
                }
                for (var k = 0; k < v.Length; k++) {
                    Add(new Operation(Code.Store, [], Memory(at, s.Offset + (long)k * Size(kind), v[k])) { Kind = kind });
                }
                break;
            }
            case Atomic x: {
                Operand[] others = x.Expected is { } expected ? [One(expected), One(x.Operand)] : [One(x.Operand)];
                var uses = Memory(At(x.Address), x.Offset, others);
                Add(new Operation(Code.Atomic, [Define(x.Result)[0].Register], uses) { AtomicOp = x.Op, Kind = x.Result.Type.Kind });
                break;
            }
            case Offset o: {
                var p = At(o.Address);
                if ((long)p.Past + o.Bytes is < int.MinValue or > int.MaxValue) {
                    var from = Operand.Reg(made.New(Kind.Ptr));
                    Add(new Operation(Code.Address, [from.Register], Memory(p, 0)));
                    p = new(from, null, 1, 0);
                }
                Reach(o.Result, p with { Past = p.Past + o.Bytes });
                break;
            }
            case Indexed x: {
                var (count, scale) = (One(x.Count), x.Stride);
                if (scale is not (1 or 2 or 4 or 8)) {
                    (count, scale) = (wide.Word(Arith.Mul, Kind.U64, count, Operand.Const((ulong)scale)), 1);
                }
                Reach(x.Result, new(One(x.Address), count, scale, 0));
                break;
            }
            case Lookup l: {
                var (at, d, kind) = (One(l.Index), Define(l.Result), Part(l.Result.Type.Kind));
                if (d.Length == 2) {
                    at = wide.Word(Arith.Shl, Kind.U64, at, Operand.Const(1));  // an address scales by 8 at most
                }
                for (var k = 0; k < d.Length; k++) {
                    Add(new Operation(Code.Load, [d[k].Register], Memory(new(Named(new(SymbolKind.Table, l.Table)), at, Size(kind), 0), 8 * k)) { Kind = kind });
                }
                break;
            }
            case AddressOf a: {
                var kind = module.Cells.Contains(a.Symbol) ? SymbolKind.Cell : module.Tables.Any(t => t.Name == a.Symbol) ? SymbolKind.Table : SymbolKind.Function;
                var foreign = kind == SymbolKind.Function && module.Functions.First(f => f.Name == a.Symbol).Inbound != Convention.Puck;
                var symbol = foreign ? Thunks.Inbound(a.Symbol) : new Symbol(kind, a.Symbol);
                if (kind == SymbolKind.Cell && !executable) {
                    Add(new Operation(Code.AddressOf, [Define(a.Result)[0].Register], []) { Symbol = symbol });
                } else {
                    values[a.Result.Name] = [Named(symbol)];
                }
                break;
            }
            case Pir.Stack s:
                made.Buffers.Add((s.Bytes + 15) / 16 * 16);
                Add(new Operation(Code.Buffer, [], []) { Number = made.Buffers.Count - 1 });
                values[s.Result.Name] = [Operand.Buffer(made.Buffers.Count - 1)];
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

    /// <summary>A symbol's address, where the code itself knows it: an image's cell is the stub's, and its slot says where.</summary>
    Operand Named(Symbol symbol) {
        var at = made.Symbols.FindIndex(s => s.Symbol == symbol);
        if (at < 0) {
            at = made.Symbols.Count;
            made.Symbols.Add((symbol, symbol.Kind switch { SymbolKind.Cell => 64, SymbolKind.Table => module.Tables.First(t => t.Name == symbol.Name) is var t ? t.Values.Count * Size(t.Element.Kind) : 0, _ => 1 }));
        }
        return Operand.Of(at);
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
        Branch(i.Cond, false, otherwise);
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

    /// <summary>
    /// The body runs, then runs again while its condition holds and the count is below the bound (spec/pir.md §3.1), so it is tested where
    /// it ends and jumps back once a turn. A count nothing reads runs down to zero, where the subtraction's own flags end it.
    /// </summary>
    void Loop(Loop l) {
        var counter = Operand.Reg(made.New(Kind.U64));
        var ps = l.Body.Params;
        var counted = l.Index && useCounts.GetValueOrDefault(ps[0].Name) > 0;
        var carried = new List<Operand>();
        for (var k = 0; k < ps.Count; k++) {
            if (l.Index && k == 0) {
                values[ps[0].Name] = [counter];
            } else {
                carried.AddRange(Define(ps[k]));
            }
        }
        var once = l.Bound == 1;
        Moves([.. once && !counted ? Array.Empty<Operand>() : [counter], .. carried], [.. once && !counted ? Array.Empty<Operand>() : [Operand.Const(counted ? 0 : (ulong)l.Bound)], .. l.Inits.SelectMany(Of)]);
        var (head, exit, end) = (Label(), Label(), Label());
        if (!once) {
            Mark(head);
        }
        Region(l.Body);
        var next = (Next)l.Body.Body[^1];
        var given = next.Values.SelectMany(Of).ToList();
        var results = l.Results.SelectMany(Define).ToList();
        if (once) {
            Moves(results, given);
            return;
        }
        if (next.While is { } w) {
            Branch(w, false, exit);
        }
        Moves(carried, given);
        Add(new Operation(Code.Turn, [counter.Register], counted ? [counter, Operand.Const((ulong)l.Bound)] : [counter]) { Number = head });
        // What the last turn gave is in the registers it was carried in, and only where the loop is left before that still in its own.
        Moves(results, carried);
        if (next.While is not null) {
            if (results.Count > 0) {
                Jump(end);
            }
            Mark(exit);
            Moves(results, given);
            Mark(end);
        }
    }
}
