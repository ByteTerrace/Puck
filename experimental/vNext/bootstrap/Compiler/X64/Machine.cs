using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler.X64;

/// <summary>
/// Pre-allocation operand: a virtual register, a 64-bit constant, a rematerializable stack buffer or symbol address
/// (Briggs, Cooper, and Torczon, 1992), or a memory reference whose base/index operands are appended to the same operation's uses.
/// </summary>
public readonly record struct Operand(int Register, ulong Constant) {
    const int Plain = -1, InFrame = -2, ToSymbol = -3, Loaded = -4, Lookup = -5, None = 255;
    public static Operand Reg(int r) => new(r, 0);
    public static Operand Const(ulong v) => new(Plain, v);
    /// <summary>Address <paramref name="past"/> bytes into stack buffer <paramref name="number"/> (<see cref="MachineFunction.Buffers"/>).</summary>
    public static Operand Buffer(int number, int past = 0) => new(InFrame, (ulong)number << 32 | (uint)past);
    /// <summary>Address <paramref name="past"/> bytes past symbol <paramref name="symbol"/> (<see cref="MachineFunction.Symbols"/>).</summary>
    public static Operand Of(int symbol, int past = 0) => new(ToSymbol, (ulong)symbol << 32 | (uint)past);
    /// <summary>Memory operand addressing <c>uses[from] + uses[index] × scale + past</c>.</summary>
    public static Operand Memory(int from, int? index, int scale, int past, bool lookup = false) => new(lookup ? Lookup : Loaded, (ulong)(uint)past | (ulong)scale << 32 | (ulong)from << 40 | (ulong)(index ?? None) << 48);

    public bool IsRegister => Register >= 0;
    public bool IsConstant => Register == Plain;
    public bool IsBuffer => Register == InFrame;
    public bool IsSymbol => Register == ToSymbol;
    public bool IsMemory => Register is Loaded or Lookup;
    /// <summary>True when produced by a PIR <c>lookup</c>, proving the read stays inside an immutable table (PIR13).</summary>
    public bool IsLookup => Register == Lookup;
    /// <summary>Index into <see cref="MachineFunction.Buffers"/> or <see cref="MachineFunction.Symbols"/>.</summary>
    public int Number => (int)(Constant >> 32);
    public int Past => (int)(uint)Constant;
    public int Scale => (int)(Constant >> 32 & 255);
    public int From => (int)(Constant >> 40 & 255);
    public int? Index => (int)(Constant >> 48 & 255) is var i && i == None ? null : i;

    /// <summary>Returns this buffer or symbol operand with its byte offset replaced by <paramref name="past"/>.</summary>
    public Operand At(int past) => new(Register, Constant & ~(ulong)uint.MaxValue | (uint)past);
}

public enum Code : byte {
    Label, Jump, JumpUnless, Turn, Moves, Parameters, Return, Call,
    Arith, Unary, Compare, Select, Convert, Load, Store, Update, Atomic, Address, AddressOf, Buffer, Divide, MultiplyWide, MultiplyCarryless, Checksum, Deposit, Extract, Carry, Packed, Xcr0, Fault, Accumulate,
}

/// <summary>
/// Machine-level IR operation over virtual registers, lowered to x86-64 instructions after register allocation.
/// </summary>
public sealed class Operation(Code code, int[] defines, Operand[] uses) {
    public Code Code { get; } = code;
    public int[] Defines { get; } = defines;
    public Operand[] Uses { get; } = uses;
    /// <summary>Primary operand/result type; for conversions and selects, the result type while <see cref="From"/> holds the source or compared type.</summary>
    public Kind Kind { get; init; }
    public Kind From { get; init; }
    /// <summary>Kind of the compared operands. A 128-bit comparison uses four words, low word first in each pair.</summary>
    public Kind Compares => Code == Code.Select ? From : Kind;
    /// <summary>True when the condition tests bitwise overlap (<c>test</c>) instead of ordering/equality (<c>cmp</c>).</summary>
    public bool Tests { get; init; }
    /// <summary>
    /// Size in bytes and signedness of a folded load. A 128-bit operand uses two unsigned 8-byte loads; an operation without a kind (a label,
    /// a jump, a move) folds none.
    /// </summary>
    public (int Size, bool Signed) Takes => (Code is Code.Convert or Code.Select ? From : Kind) is var k && k == default ? (0, false)
        : Selector.Wide(k) ? (8, false) : (k.Size, Selector.Signed(k));
    public Arith Arith { get; init; }
    public Mode Mode { get; init; }
    public enum FixedFit { Check, Result, Product, PositiveDivisor }
    public FixedFit Fits { get; init; }
    public UnaryOp UnaryOp { get; init; }
    public Cmp Cmp { get; init; }
    public ConvertOp ConvertOp { get; init; }
    public AtomicOp AtomicOp { get; init; }
    public PackedOp PackedOp { get; init; }
    /// <summary>True when a <see cref="Code.Carry"/> consumes the CPU carry flag left by the preceding <see cref="Code.Carry"/> (<see cref="Flags"/>).</summary>
    public bool ByFlag { get; init; }
    public bool KeepCarry { get; set; }
    /// <summary>True on labels targeted by an innermost loop back edge.</summary>
    public bool Loops { get; init; }
    /// <summary>Whether the program's own data decides this branch, so that the processor may mispredict it.</summary>
    public bool Guessed { get; init; }
    /// <summary>Whether the code after this label seldom runs.</summary>
    public bool Seldom { get; init; }
    /// <summary>Loop iteration limit, <c>ulong.MaxValue</c> for unbounded loops and zero for other labels.</summary>
    public ulong Turns { get; init; }
    /// <summary>For a loop label: the average iteration count from a `workload` block. For a jump: the share of runs that take it, and for a comparison: that it holds in. Only timing estimation reads them.</summary>
    public double? Usual { get; init; }
    public double? Taken { get; init; }
    /// <summary>For a division: the bits of its quotient on average, from the cases of a `workload` block (<see cref="Pir.Binary.Bits"/>). Only the estimate reads it.</summary>
    public int? Bits { get; init; }
    /// <summary>Statement start in UTF-16 code units, or zero if unknown.</summary>
    public int At { get; set; }
    /// <summary>The PIR operation that it was made of, or null where the back end added it. Nothing but <see cref="Work"/> reads it.</summary>
    public Instr? By { get; set; }
    /// <summary>True for byte-swapped loads and stores (<c>movbe</c>).</summary>
    public bool Swapped { get; init; }
    /// <summary>
    /// Whether a spilled value this operation compares or tests against an immediate is read in its slot (<c>cmp [slot],imm</c>) rather than
    /// reloaded first. Zen 2 forwards a store to a folded load as it does to a <c>mov</c>. Zen 4 renames only the <c>mov</c>, and there a folded
    /// load soon after the store costs about 6 cycles more; over whole ticks the estimate finds no difference, so both targets fold. Never set for a
    /// vector, which ptest reads only in a register.
    /// </summary>
    public bool Folds { get; set; }
    /// <summary>
    /// Context-dependent integer tag: label ID (redirected through jump chains by the emitter), stack buffer index, immediate count,
    /// unread-result bitmask for <see cref="Code.Divide"/>/<see cref="Code.MultiplyCarryless"/>, bit index (negated to invert) for
    /// <c>Joins.Round</c>/<c>RoundWord</c>, or <c>1</c> to mark <c>andn</c> in <c>Joins.Without</c>.
    /// </summary>
    public int Number { get; set; }
    public Symbol Symbol { get; init; }
    public CallShape? Call { get; init; }

    /// <summary>Rebuilds the operation with new uses and optional comparison, test or arithmetic changes. Drops source, loop and carry-preservation metadata.</summary>
    public Operation With(Operand[] uses, Cmp? cmp = null, Kind? tests = null, Arith? arith = null) => new(Code, Defines, uses) {
        Kind = Code == Code.Select ? Kind : tests ?? Kind, From = Code == Code.Select ? tests ?? From : From, Arith = arith ?? Arith, Mode = Mode, Fits = Fits, UnaryOp = UnaryOp, Cmp = cmp ?? Cmp, ConvertOp = ConvertOp,
        AtomicOp = AtomicOp, PackedOp = PackedOp, ByFlag = ByFlag, Swapped = Swapped, Number = Number, Symbol = Symbol, Call = Call, Tests = Tests || tests is not null, Guessed = Guessed, Taken = Taken, Bits = Bits,
    };
}

/// <summary>Call target and ABI locations. Calls through a function pointer take it as the final operand. Import slots are named by symbol.</summary>
public sealed record CallShape(Symbol? Target, bool ThroughSlot, Symbol? Thunk, Place[] Arguments, Place[] Results);

public enum PlaceKind : byte { Gpr, Xmm, Stack }
/// <summary>ABI argument or return location: a register or an 8-byte stack slot index.</summary>
public readonly record struct Place(PlaceKind Kind, int Number);

/// <summary>Reads ABI registers and stack slots from <see cref="Abi.Locate"/>, which <c>spec/vectors/abi</c> checks.</summary>
public static class Places {
    static readonly string[] Names = ["rax", "rcx", "rdx", "rbx", "rsp", "rbp", "rsi", "rdi", "r8", "r9", "r10", "r11", "r12", "r13", "r14", "r15"];

    public static Place[] Arguments(Convention c, IReadOnlyList<Kind> args) => [.. Abi.Locate(c, args, []).Args.Select(Parse)];
    /// <summary>Returns the result locations of a Puck call with <paramref name="args"/>, which decide where results on the stack begin.</summary>
    public static Place[] Results(IReadOnlyList<Kind> args, IReadOnlyList<Kind> results) => [.. Abi.Locate(Convention.Puck, args, results).Results.Select(Parse)];
    public static Gpr Register(string name) => (Gpr)Array.IndexOf(Names, name);

    static Place Parse(string s) => s[0] switch {
        'x' => new(PlaceKind.Xmm, int.Parse(s[3..])),
        '[' => new(PlaceKind.Stack, int.Parse(s[5..^1]) / 8 - 1),
        _ => new(PlaceKind.Gpr, (int)Register(s)),
    };

    public static int Stacked(IEnumerable<Place> places) => places.Where(p => p.Kind == PlaceKind.Stack).Select(p => p.Number + 1).DefaultIfEmpty(0).Max();
}

/// <summary>Holds a function's machine operations, virtual-register metadata, stack buffers, and call-frame requirements.</summary>
public sealed class MachineFunction(string name) {
    public string Name { get; } = name;
    /// <summary>The function that it was made of, after the passes.</summary>
    public Function? Of { get; init; }
    public List<Operation> Operations { get; } = [];
    /// <summary>True for virtual registers holding <c>float32</c> or packed vectors (XMM/YMM); false for GPRs.</summary>
    public List<bool> IsFloat { get; } = [];
    /// <summary>Spill size in 8-byte stack slots: 2 for <c>u32x4</c>, 4 for <c>u64x4</c>, and 1 otherwise.</summary>
    public List<int> Slots { get; } = [];
    /// <summary>16-byte-aligned sizes of stack buffers indexed by <see cref="Operation.Number"/>.</summary>
    public List<int> Buffers { get; } = [];
    /// <summary>Referenced symbols and their byte sizes, indexed by <see cref="Operand.Number"/>.</summary>
    public List<(Symbol Symbol, int Bytes)> Symbols { get; } = [];
    /// <summary>Vector constants the function reads from read-only data, by table name (<see cref="Selector.Pooled"/>); the linker lays out one of each.</summary>
    public Dictionary<string, byte[]> Constants { get; } = new(StringComparer.Ordinal);
    /// <summary>Maximum 8-byte stack slots required for outgoing calls.</summary>
    public int OutgoingSlots { get; set; }
    public bool MakesCalls { get; set; }
    /// <summary>True for node functions where other threads may observe memory-read order.</summary>
    public bool Ordered { get; init; }
    public int Labels { get; set; }

    public int New(Kind k) {
        IsFloat.Add(k == Kind.Float32);
        Slots.Add(1);
        return IsFloat.Count - 1;
    }

    public int NewPacked(Kind k) {
        IsFloat.Add(true);
        Slots.Add(Selector.Full(k) ? 4 : 2);
        return IsFloat.Count - 1;
    }

    /// <summary>A function with lists of its own, for a pass that reorders or adds to them. The operations are shared, so the pass must not change one.</summary>
    public MachineFunction Copy() {
        var c = new MachineFunction(Name) { Of = Of, OutgoingSlots = OutgoingSlots, MakesCalls = MakesCalls, Ordered = Ordered, Labels = Labels };
        c.Operations.AddRange(Operations);
        c.IsFloat.AddRange(IsFloat);
        c.Slots.AddRange(Slots);
        c.Buffers.AddRange(Buffers);
        c.Symbols.AddRange(Symbols);
        foreach (var (name, bytes) in Constants) {
            c.Constants.Add(name, bytes);
        }
        return c;
    }
}

/// <summary>
/// Selects machine operations for PIR's CPU subset, scalarizing vectors other than <c>u32x4</c>/<c>u64x4</c>.
/// </summary>
/// <remarks>
/// Single-use comparisons fold directly into branches or conditional moves, and address-only expressions fold into memory operands.
/// Structured control flow allocates merge registers and performs SSA destruction via parallel copies (Sreedhar et al., 1999).
/// </remarks>
public sealed partial class Selector {
    readonly Module module;
    readonly bool executable;
    readonly Convention platform;
    readonly MachineFunction made;
    readonly Dictionary<string, Operand[]> values = new(StringComparer.Ordinal);
    readonly Dictionary<string, int> useCounts = new(StringComparer.Ordinal);
    /// <summary>Conditions deferred to a branch or one or more selects instead of stored as booleans.</summary>
    readonly Dictionary<string, Instr> deferred = new(StringComparer.Ordinal);
    readonly HashSet<string> conditions = new(StringComparer.Ordinal);
    readonly Dictionary<string, Value> squares = new(StringComparer.Ordinal);
    /// <summary>Single-use right shifts (2..=63) of <c>i128</c> fused into their narrowing conversion to <c>i64</c>.</summary>
    readonly Dictionary<string, Binary> cuts = new(StringComparer.Ordinal);
    /// <summary>Operations of which only the low bits are read, by one conversion: 32 of 64 or 128 bits, or 64 of 128. It does them in as many, and what lies above is never made.</summary>
    readonly Dictionary<string, Binary> lows = new(StringComparer.Ordinal);
    readonly Dictionary<string, Range> ranges = new(StringComparer.Ordinal);
    readonly Dictionary<string, BigInteger[]> constants = new(StringComparer.Ordinal);
    readonly Function function;
    /// <summary>Most recent single-register load or unary definition and operation count, for <c>movbe</c> fusion.</summary>
    (string Name, int Count) last;

    /// <summary>Address expression encodable directly in a memory operand.</summary>
    readonly record struct Address(Operand From, Operand? Index, int Scale, int Past, bool Lookup = false);
    /// <summary>Addresses kept folded rather than materialized in a register.</summary>
    readonly Dictionary<string, Address> addresses = new(StringComparer.Ordinal);
    /// <summary>Count of each address value's uses that consume it as a memory operand or offset base.</summary>
    readonly Dictionary<string, int> reached = new(StringComparer.Ordinal);

    Selector(Module module, Function f, bool executable, Convention platform) {
        (this.module, this.executable, this.platform, function) = (module, executable, platform, f);
        made = new MachineFunction(f.Name) { Of = f, Ordered = f.Effect == Effect.Node };
        wide = new WideSelector(made);
        CountUses(f.Body);
        FindConditions(f.Body);
        FindShuffles(f.Body);
    }

    /// <summary>Returns the import slot symbol for a PKM image's <c>c</c> platform thunk (spec/image.md §2, kind 3).</summary>
    public static Symbol PlatformSlot(Signature c) => new(SymbolKind.Import, c.Text);

    const string SplitSlot = "split ";
    /// <summary>The function whose ranges a call through the <c>split</c> slot runs (spec/image.md §2, kind 4), or <see langword="null"/> for any other symbol.</summary>
    public static string? SplitBody(Symbol s) => s.Kind == SymbolKind.Import && s.Name.StartsWith(SplitSlot, StringComparison.Ordinal) ? s.Name[SplitSlot.Length..] : null;

    /// <summary>PIR passes that <see cref="Passed"/> runs over each function, in this order. Each result is PIR that the interpreter can run.</summary>
    public static readonly (string Name, Func<Module, Function, Asking, Function> Run)[] Passes = [
        ("Carried", (_, f, _) => Carried.Run(f)), ("Unroll", (_, f, _) => Unroll.Fully(f)), ("Abreast", (m, f, _) => Abreast.Run(m, f)),
        ("Twice", (_, f, _) => Unroll.ByTwo(f)), ("Exits", (_, f, _) => Exits.Run(f)), ("Choices", (_, f, _) => Choices.Run(f)), ("Deposits", (_, f, tier) => Deposits.Run(f, tier)),
        ("Values", (m, f, _) => Values.Run(m, f)), ("Height", (_, f, _) => Height.Run(f)), ("Lanes", (_, f, _) => Compiler.Lanes.Run(f)),
        ("Tables", (_, f, tier) => Compiler.Tables.Run(f, tier)),
    ];

    /// <summary>Runs lane carrying, unrolling, byte lanes, jump threading, choices without a branch, value numbering, regrouping, lane windows and tables of vector logic on <paramref name="f"/>. Only here may code come to depend on the target.</summary>
    public static Function Passed(Module module, Function f, Asking tier) => Passes.Aggregate(f, (made, pass) => pass.Run(module, made, tier));

    /// <summary>Runs <see cref="Passed"/> for a target, and then <see cref="Chosen"/>.</summary>
    /// <param name="tier">The target, or null for <see cref="Tier.Low"/>.</param>
    public static MachineFunction Select(Module module, Function f, bool executable, Convention platform, Tier? tier = null) => Chosen(module, Passed(module, f, new(tier ?? Tier.Low)), executable, platform);

    /// <summary>
    /// Runs instruction selection, peephole folding, and carry-flag threading on a function that <see cref="Passed"/> made.
    /// </summary>
    /// <param name="executable">Executables use the <paramref name="platform"/> ABI for <c>c</c> calls. Images dispatch <c>c</c> function pointers through platform slots.</param>
    public static MachineFunction Chosen(Module module, Function f, bool executable, Convention platform) {
        var s = new Selector(module, f, executable, platform);
        s.Parameters();
        s.Region(f.Body);
        while (s.faults.TryDequeue(out var fault)) {
            fault();
        }
        foreach (var p in s.preheaders) {
            var at = s.made.Operations.IndexOf(p.Marker);
            s.made.Operations.RemoveAt(at);
            s.made.Operations.InsertRange(at, p.Made);
        }
        Shortcuts.Run(s.made);
        Joins.Run(s.made, f.Effect == Effect.Node);
        Flags.Thread(s.made);
        for (var k = 0; k < s.made.Operations.Count; k++) {
            s.made.Operations[k] = ByCarry(s.made.Operations[k]);
        }
        // A vector's test against zero (ptest) reads it only in a register, so it never folds.
        foreach (var o in s.made.Operations) {
            o.Folds = !(o.Uses is [{ IsRegister: true } x, ..] && s.made.IsFloat[x.Register]);
        }
        return s.made;
    }

    /// <summary>
    /// Rewrites unsigned <c>&gt;</c>/<c>&lt;=</c> selects to single-flag CF tests (<c>cmovb</c>/<c>cmovae</c>),
    /// avoiding 2-cycle compound-flag <c>cmova</c>/<c>cmovbe</c> on Zen 2 (single-flag takes 1 cycle).
    /// </summary>
    static Operation ByCarry(Operation o) {
        if (o.Code != Code.Select || o.Cmp is not (Cmp.Gt or Cmp.Le) || o.Tests || o.Compares == Kind.Float32 || Wide(o.Compares) || Signed(o.Compares) || o.Uses[0].IsMemory) {
            return o;
        }
        var (x, y) = (o.Uses[0], o.Uses[1]);
        var by = !y.IsConstant ? o.With([y, x, .. o.Uses[2..]], cmp: o.Cmp == Cmp.Gt ? Cmp.Lt : Cmp.Ge)
            : y.Constant == ulong.MaxValue >> 64 - 8 * o.Compares.Size ? o
            : o.With([x, Operand.Const(y.Constant + 1), .. o.Uses[2..]], cmp: o.Cmp == Cmp.Gt ? Cmp.Ge : Cmp.Lt);
        by.At = o.At;
        return by;
    }

    void CountUses(Region r) {
        foreach (var i in r.Body) {
            foreach (var u in i.Uses) {
                useCounts[u.Name] = useCounts.GetValueOrDefault(u.Name) + 1;
            }
            if (i switch { Load l => l.Address, Pir.Store s => s.Address, Atomic a => a.Address, Offset o => o.Address, _ => null } is { } at) {
                reached[at.Name] = reached.GetValueOrDefault(at.Name) + 1;
            }
            if (i is Const { Result.Type.IsFloat: false } c) {
                constants[c.Result.Name] = [.. c.Lanes.Select(l => Literals.Value(c.Result.Type.Element, l))];
            }
            foreach (var n in i.Regions) {
                CountUses(n);
            }
        }
    }

    Range RangeOf(Value v) => constants.TryGetValue(v.Name, out var lanes) ? new(lanes.Min(), lanes.Max())
        : ranges.TryGetValue(v.Name, out var range) ? range : Range.Of(v.Type);

    /// <summary>Classifies whether a fixed-point binary operation fits without overflow checking based on operand ranges.</summary>
    public static Operation.FixedFit Fits(Binary b, Func<Value, Range> of) {
        if (!b.Result.Type.IsFixed || b.Op is not (Arith.Add or Arith.Sub or Arith.Mul)) {
            return Operation.FixedFit.Check;
        }
        var raw = Range.Arith(b.Op, of(b.A), of(b.B));
        var limit = (BigInteger)Fixed.Max(b.Result.Type.Kind);
        var least = (BigInteger)Fixed.Least(b.Result.Type.Kind);
        if (b.Op == Arith.Mul) {
            // MAX is odd, so exactly half a unit past it already rounds out of range.
            var scale = Fixed.Scale(Types.Mixed(b.A.Type, b.B.Type) ? Kind.Unit64 : b.Result.Type.Kind);
            limit = limit * scale + scale / 2 - 1;
            least = least * scale - scale / 2 + (least.IsEven ? 0 : 1);
            if (scale == Fixed.One && b.Result.Type.Kind == Kind.Fixed64 && raw.Low >= long.MinValue && raw.High <= long.MaxValue - Fixed.One / 2) {
                return Operation.FixedFit.Product;
            }
        }
        return raw.Low >= least && raw.High <= limit ? Operation.FixedFit.Result : Operation.FixedFit.Check;
    }

    // ---- helpers

    /// <summary>Start of the most recently marked statement in UTF-16 code units, or zero before the first mark.</summary>
    int statement;
    /// <summary>The operation being selected.</summary>
    Instr? by;
    void Add(Operation o) {
        (o.At, o.By) = (statement, by);
        made.Operations.Add(o);
    }
    Operand[] Of(Value v) => values[v.Name];
    Operand One(Value v) => values[v.Name][0];

    /// <summary>Allocates virtual registers for <paramref name="v"/> (one per lane, two per 128-bit lane, or one for packed vectors).</summary>
    Operand[] Define(Value v) {
        if (Packed(v.Type)) {
            return values[v.Name] = [Operand.Reg(made.NewPacked(Held(v.Type)))];
        }
        var regs = Enumerable.Range(0, v.Type.Lanes * Parts(v.Type.Kind)).Select(_ => Operand.Reg(made.New(Part(v.Type.Kind)))).ToArray();
        values[v.Name] = regs;
        return regs;
    }

    /// <summary>Returns whether <paramref name="k"/> is a 128-bit integer represented as two 64-bit registers (low word first).</summary>
    internal static bool Wide(Kind k) => k is Kind.I128 or Kind.U128;
    static int Parts(Kind k) => Wide(k) ? 2 : 1;
    static Kind Part(Kind k) => Wide(k) ? Kind.U64 : k;

    readonly WideSelector wide;
    Operand[] WideLane(Value v, int k) => Of(v) is { Length: 2 } one ? one : Of(v)[(2 * k)..(2 * k + 2)];
    void PerWide(Value result, Func<int, Operand[]> lane) => values[result.Name] = [.. Enumerable.Range(0, result.Type.Lanes).SelectMany(lane)];

    int Label() => made.Labels++;
    void Mark(int label, bool seldom = false) => Add(new Operation(Code.Label, [], []) { Number = label, Seldom = seldom });
    void Jump(int label) => Add(new Operation(Code.Jump, [], []) { Number = label });

    void Moves(IEnumerable<Operand> to, IEnumerable<Operand> from) {
        var pairs = to.Zip(from).Where(p => p.First != p.Second).ToList();
        if (pairs.Count > 0) {
            Add(new Operation(Code.Moves, [.. pairs.Select(p => p.First.Register)], [.. pairs.Select(p => p.Second)]));
        }
    }

    /// <summary>Uses unsigned comparisons of the same width for nonnegative signed words, allowing a carry-only test. Keeps other kinds unchanged.</summary>
    Kind Unsigned(Value a, Value b) => a.Type.Kind is var kind && !Wide(kind) && kind != Kind.Float32 && Signed(kind) && Bound(a).Low >= 0 && Bound(b).Low >= 0
        ? kind.Size switch { 1 => Kind.U8, 2 => Kind.U16, 4 => Kind.U32, _ => Kind.U64 } : kind;

    /// <summary>Normalizes comparison operands (constants on the right) and narrows 128-bit comparisons when ranges or word-aligned constants allow.</summary>
    (Operand[] Uses, Cmp Cmp, Kind Kind) Compared(Compare c) {
        if (tested.TryGetValue(c.Result.Name, out var packed)) {
            return ([One(packed), Operand.Const(0)], c.Op, packed.Type.Kind);
        }
        var (x, y) = (Of(c.A), Of(c.B));
        var kind = c.A.Type.Kind;
        if (Wide(kind)) {
            // Narrow to 64 bits when both operands fit in u64 or i64.
            var (p, q) = (Bound(c.A), Bound(c.B));
            if ((p.Low >= 0 && q.Low >= 0 && p.High <= ulong.MaxValue && q.High <= ulong.MaxValue ? Kind.U64 : p.Within(SignedWord) && q.Within(SignedWord) ? Kind.I64 : kind) is var word && word != kind) {
                return x[0].IsConstant ? ([y[0], x[0]], c.Op.Mirrored, word) : ([x[0], y[0]], c.Op, word);
            }
            var op = c.Op;
            if (x[0].IsConstant && x[1].IsConstant) {
                (x, y, op) = (y, x, op.Mirrored);
            }
            if (op is not (Cmp.Eq or Cmp.Ne) && y[0].IsConstant && y[1].IsConstant) {
                if (op is Cmp.Gt or Cmp.Le && !(y[0].Constant == ulong.MaxValue && y[1].Constant == (Signed(kind) ? long.MaxValue : ulong.MaxValue))) {
                    (y, op) = (WideSelector.Constant(new UInt128(y[1].Constant, y[0].Constant) + 1), op == Cmp.Gt ? Cmp.Ge : Cmp.Lt);
                }
                if (y[0].Constant == 0 && op is Cmp.Lt or Cmp.Ge) {
                    return ([x[1], y[1]], op, Signed(kind) ? Kind.I64 : Kind.U64);
                }
            }
            return ([.. x, .. y], op, kind);
        }
        return x[0].IsConstant && x.Length == 1 && kind != Kind.Float32 ? ([.. y, .. x], c.Op.Mirrored, kind) : ([.. x, .. y], c.Op, kind);
    }

    /// <summary>
    /// Emits short-circuit conditional branches to <paramref name="label"/> when <paramref name="condition"/> equals <paramref name="when"/>,
    /// consuming deferred comparisons directly from flags.
    /// </summary>
    /// <param name="guessed">Whether program data decides this branch condition (<see cref="Operation.Guessed"/>); only the last jump of a compound condition is marked.</param>
    /// <param name="holds">The share of runs in which <paramref name="condition"/> holds, when supplied by a `workload` block.</param>
    void Branch(Value condition, bool when, int label, bool guessed = false, double? holds = null) {
        // A jump is taken where the condition equals `when`. Compound `and`/`or` conditions that expand to multiple jumps omit a share.
        var taken = holds is { } h ? when ? h : 1 - h : (double?)null;
        switch (deferred.GetValueOrDefault(condition.Name)) {
            case Compare c when when && c.A.Type.Kind == Kind.Float32: {
                // With NaN, opposite ordered relations can both be false. Reverse the branch on the original comparison.
                var past = Label();
                Branch(condition, false, past, guessed);
                Jump(label);
                Mark(past);
                break;
            }
            case Compare c: {
                var (uses, cmp, kind) = Compared(c);
                // A sub-condition split by `and` or `or` carries its own probability.
                var own = taken ?? (c.Holds is { } ch ? when ? ch : 1 - ch : null);
                Add(new Operation(Code.JumpUnless, [], uses) { Cmp = when ? cmp.Inverse : cmp, Kind = kind, Number = label, Guessed = guessed, Taken = own });
                break;
            }
            case Unary n:
                Branch(n.A, !when, label, guessed, 1 - holds);
                break;
            // When the whole condition is always taken or never taken, each operand inherits the corresponding probability.
            case Binary b when b.Op == Arith.Or == when: {
                var part = taken == 0 ? (when ? 0.0 : 1.0) : (double?)null;
                Branch(b.A, when, label, false, part);
                Branch(b.B, when, label, guessed, part);
                break;
            }
            case Binary b: {
                var past = Label();
                var part = taken == 1 ? (when ? 1.0 : 0.0) : (double?)null;
                Branch(b.A, !when, past, false, part);
                Branch(b.B, when, label, guessed, part);
                Mark(past);
                break;
            }
            default:
                Add(new Operation(Code.JumpUnless, [], [One(condition), Operand.Const(0)]) { Cmp = when ? Cmp.Eq : Cmp.Ne, Kind = Kind.Bool, Number = label, Guessed = guessed, Taken = taken });
                break;
        }
    }

    /// <summary>Tests whether a select maps true to 1 and false to 0 in a single integer register, so the boolean register suffices.</summary>
    bool IsBit(Select s) => s.Result.Type is { IsInt: true, IsVector: false } && Constant(s.A) == 1 && Constant(s.B) == 0 && !Wide(s.Result.Type.Kind);
    BigInteger? Constant(Value v) => constants.GetValueOrDefault(v.Name) is [var one] ? one : null;


    /// <summary>Finds conditions used only by branches or selects, plus root-square and <c>i128</c>-shift fusion candidates.</summary>
    void FindConditions(Region body) {
        var made = new Dictionary<string, Instr>(StringComparer.Ordinal);
        var shifts = new Dictionary<string, Binary>(StringComparer.Ordinal);
        var words = new Dictionary<string, Binary>(StringComparer.Ordinal);
        var jumps = new Stack<string>();
        var moves = new Dictionary<string, int>(StringComparer.Ordinal);
        string? chosen = null;
        foreach (var i in Rewrite.All(body)) {
            chosen = i is Pir.Select or Const ? chosen : null;
            switch (i) {
                case Unary { Op: UnaryOp.Sqrt, A.Type.Kind: Kind.U128 } u when useCounts.GetValueOrDefault(u.Result.Name) == 1:
                    squares[u.Result.Name] = u.A;
                    break;
                case Conversion { Op: ConvertOp.Raw, Result.Type.Kind: Kind.Fixed64 or Kind.Unit64 } c
                    when squares.TryGetValue(c.A.Name, out var n) && useCounts.GetValueOrDefault(c.Result.Name) == 1:
                    squares[c.Result.Name] = n;
                    break;
                case Binary { Op: Arith.Shr, Result.Type: { Kind: Kind.I128, IsVector: false } } b when useCounts.GetValueOrDefault(b.Result.Name) == 1 && Constant(b.B) is { } by && by > 1 && by < 64:
                    shifts[b.Result.Name] = b;
                    break;
                case Binary { Op: Arith.Add or Arith.Sub or Arith.Mul or Arith.And or Arith.Or or Arith.Xor, Mode: Mode.Proved or Mode.Wrap,
                    Result.Type: { Kind: Kind.U64 or Kind.I64 or Kind.U128 or Kind.I128, IsVector: false } } b when useCounts.GetValueOrDefault(b.Result.Name) == 1:
                    words[b.Result.Name] = b;
                    break;
                // A wide number proved to fit is still made wide unless its reader is seen through the proof.
                case Prove p when Wide(p.Result.Type.Kind) && words.TryGetValue(p.A.Name, out var proved) && useCounts.GetValueOrDefault(p.Result.Name) == 1:
                    words[p.Result.Name] = proved;
                    break;
                case Conversion { Op: ConvertOp.Wrap, Result.Type: { Kind: Kind.U32 or Kind.U64 or Kind.I64, IsVector: false } } c
                    when words.TryGetValue(c.A.Name, out var word) && c.Result.Type.Width < c.A.Type.Width:
                    lows[c.A.Name] = lows[word.Result.Name] = word;
                    break;
                case Conversion { Op: ConvertOp.Narrow, Result.Type.Kind: Kind.I64 } c when shifts.TryGetValue(c.A.Name, out var shift):
                    cuts[c.A.Name] = shift;
                    break;
                case Compare c: made[c.Result.Name] = c; break;
                case Binary { Result.Type: { Kind: Kind.Bool, IsVector: false }, Op: Arith.And or Arith.Or } b: made[b.Result.Name] = b; break;
                case Unary { Result.Type: { Kind: Kind.Bool, IsVector: false }, Op: UnaryOp.Not } n: made[n.Result.Name] = n; break;
                case If x: jumps.Push(x.Cond.Name); break;
                case Select s when !Packed(s.Result.Type) && !IsBit(s) && made.GetValueOrDefault(s.Cond.Name) is Compare { A.Type.Kind: not Kind.Float32 and var kind }:
                    // Defer wide comparisons only for grouped selects that can share flags. Repeating a scalar compare costs about as much as testing a bool.
                    moves[s.Cond.Name] = Wide(kind) && moves.ContainsKey(s.Cond.Name) && chosen != s.Cond.Name ? int.MinValue : moves.GetValueOrDefault(s.Cond.Name) + 1;
                    chosen = s.Cond.Name;
                    if (moves[s.Cond.Name] == useCounts[s.Cond.Name]) {
                        conditions.Add(s.Cond.Name);
                    }
                    break;
                case Loop l when ((Next)l.Body.Body[^1]).While is { } w:
                    jumps.Push(w.Name);
                    FindAnswers(l.Body, w, Deciding(w), jumps);
                    break;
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

    static Kind Abi(PType t) => Checker.AbiOf(PType.Of(Part(t.Kind))) ?? throw new Refusal("PIR04", $"The x86-64 back end does not support `{t.Kind.ToString().ToLowerInvariant()}`; use `float32` or convert on the GPU");
    static Kind[] Flat(IEnumerable<PType> types) => [.. types.SelectMany(t => Enumerable.Repeat(Abi(t), t.Lanes * Parts(t.Kind)))];

    void Parameters() {
        var types = Flat(function.Params.Select(p => p.Type));
        var (defines, packed) = Arriving(function.Params);
        if (defines.Length > 0) {
            Add(new Operation(Code.Parameters, defines, []) { Call = new CallShape(null, false, null, Places.Arguments(Convention.Puck, types), []) });
        }
        packed();
    }

    /// <summary>Allocates scalar registers for incoming call parameters or results and returns an action to pack any vectors.</summary>
    (int[] Defines, Action Packed) Arriving(Seq<Value> given) {
        var packs = new List<Action>();
        var defines = given.SelectMany(v => {
            if (!Packed(v.Type)) {
                return Define(v);
            }
            var lanes = Enumerable.Range(0, 4).Select(_ => Operand.Reg(made.New(v.Type.Kind))).ToArray();
            packs.Add(() => values[v.Name] = loose.Contains(v.Name) ? lanes : [Pack(v.Type.Kind, PackedOp.Build, 0, lanes)]);
            return lanes;
        }).Select(o => o.Register).ToArray();
        return (defines, () => packs.ForEach(p => p()));
    }

    /// <summary>Returns constant <paramref name="bits"/> extended to 64 bits according to <paramref name="t"/> (spec/abi.md §1).</summary>
    static ulong Extended(PType t, UInt128 bits) => t.IsFloat ? (ulong)bits : (ulong)(Literals.Value(t, bits) & ulong.MaxValue);

    // ---- instructions

    void Region(Region r) {
        var known = (divided.Count, spread.Count);
        foreach (var i in r.Body) {
            if (!i.IsTerminator) {
                Instruction(i);
            } else if (i is Return ret) {
                var to = Places.Results(Flat(function.Params.Select(p => p.Type)), Flat(function.Results));
                Add(new Operation(Code.Return, [], [.. ret.Values.SelectMany(Scalars)]) { Call = new CallShape(null, false, null, [], to) });
            }
        }
        Forget(known);
    }

    void Lanes(Value result, Func<int, Operation> make) {
        for (var k = 0; k < result.Type.Lanes; k++) {
            Add(make(k));
        }
    }

    // ---- addresses

    /// <summary>Returns <paramref name="from"/> offset by <paramref name="by"/> bytes if encodable without a register (within ±1 MiB of a buffer or inside a symbol).</summary>
    Operand? Moved(Operand from, long by) => from.IsBuffer && from.Past + by is >= -(1 << 20) and <= 1 << 20 || from.IsSymbol && from.Past + by is >= 0 and var past && past < made.Symbols[from.Number].Bytes
        ? from.At((int)(from.Past + by)) : null;

    Address At(Value address) => addresses.TryGetValue(address.Name, out var p) ? p : new(One(address), null, 1, 0);

    /// <summary>Records <paramref name="p"/> as a folded address when only memory ops consume it, or materializes it via <c>lea</c>.</summary>
    void Reach(Value result, Address p) {
        addresses.Remove(result.Name);  // Clear stale address from a sibling branch when reusing loop-tail continuations.
        if (p.Index is null && Moved(p.From, p.Past) is { } near) {
            values[result.Name] = [near];
        } else if (useCounts.GetValueOrDefault(result.Name) == reached.GetValueOrDefault(result.Name)) {
            addresses[result.Name] = p;
        } else {
            Add(new Operation(Code.Address, [Define(result)[0].Register], Memory(p, 0)));
        }
    }

    /// <summary>Builds the operand array for a memory operation, appending base and index registers so liveness tracks them.</summary>
    Operand[] Memory(Address p, long past, params ReadOnlySpan<Operand> others) {
        past += p.Past;
        if (p.Index is { IsConstant: true } n && (long)n.Constant * p.Scale + past is >= int.MinValue and <= int.MaxValue and var whole && (long)n.Constant is >= int.MinValue and <= int.MaxValue) {
            (p, past) = (p with { Index = null }, whole);
        }
        if (Moved(p.From, past) is null && (p.From.IsSymbol && p.Index is null || p.From.IsBuffer && past is < -(1 << 30) or > 1 << 30)) {
            // Materialize into a register so the displacement does not overflow or combine two relocations.
            var held = Operand.Reg(made.New(Kind.Ptr));
            Add(new Operation(Code.Address, [held.Register], [Operand.Memory(1, null, 1, 0), p.From]));
            p = p with { From = held };
        }
        if (Moved(p.From, past) is { } near) {
            (p, past) = (p with { From = near }, 0);
        } else if (past is < int.MinValue or > int.MaxValue) {
            // Later words of a vector or pair can exceed signed 32-bit range; split out the excess into a base register.
            var last = Math.Clamp(past, int.MinValue, int.MaxValue);
            var at = Operand.Reg(made.New(Kind.Ptr));
            Add(new Operation(Code.Address, [at.Register], Memory(p with { Past = 0 }, past - last)));
            (p, past) = (new(at, null, 1, 0), last);
        }
        var from = 1 + others.Length;
        var memory = Operand.Memory(from, p.Index is null ? null : from + 1, p.Scale, (int)past, p.Lookup);
        return p.Index is { } index ? [memory, .. others, p.From, index] : [memory, .. others, p.From];
    }

    static Operand Lane(Operand[] v, int k) => v[v.Length == 1 ? 0 : k];

    // For positive r, rounded sqrt(n) < r iff n < (r - 1/2)^2, i.e., integer n <= r(r - 1). Saturating at MAX preserves this test.
    bool RootComparison(Compare c) {
        var (op, radius) = (c.Op, c.B);
        if (!squares.TryGetValue(c.A.Name, out var n)) {
            if (!squares.TryGetValue(c.B.Name, out n)) return false;
            (op, radius) = (op.Mirrored, c.A);
        }
        if (op is not (Cmp.Lt or Cmp.Ge)) return false;
        var below = op == Cmp.Lt;
        var r = One(radius);
        Operand[] edge;
        if (r.IsConstant) {
            if ((long)r.Constant <= 0) {
                values[c.Result.Name] = [Operand.Const(below ? 0UL : 1UL)];
                return true;
            }
            edge = WideSelector.Constant((UInt128)r.Constant * (r.Constant - 1));
        } else {
            var less = wide.Word(Arith.Sub, Kind.I64, r, Operand.Const(1));
            edge = New(2);
            Add(new Operation(Code.MultiplyWide, [edge[0].Register, edge[1].Register], [r, less]) { Kind = Kind.U64 });
        }
        var test = made.New(Kind.Bool);
        Add(new Operation(Code.Compare, [test], [.. Of(n), .. edge]) { Kind = Kind.U128, Cmp = below ? Cmp.Le : Cmp.Gt });
        if (RangeOf(radius).Low > 0) {
            values[c.Result.Name] = [Operand.Reg(test)];
        } else {
            var sign = made.New(Kind.Bool);
            Add(new Operation(Code.Compare, [sign], [r, Operand.Const(0)]) { Kind = Kind.I64, Cmp = below ? Cmp.Gt : Cmp.Le });
            values[c.Result.Name] = [wide.Word(below ? Arith.And : Arith.Or, Kind.Bool, Operand.Reg(test), Operand.Reg(sign))];
        }
        return true;
    }

    void Instruction(Instr instr) {
        (statement, by) = (instr.Mark.At > 0 ? instr.Mark.At : statement, instr);
        if (instr is Compare comparison && squares.Count != 0 && RootComparison(comparison)) return;
        if (instr is Compare or Binary or Unary && conditions.Contains(instr.Defines.First().Name)) {
            deferred[instr.Defines.First().Name] = instr;
            return;
        }
        if (SelectPacked(instr)) {
            return;
        }
        switch (instr) {
            case Const c:
                values[c.Result.Name] = Wide(c.Result.Type.Kind) ? [.. c.Lanes.SelectMany(WideSelector.Constant)] : [.. c.Lanes.Select(l => Operand.Const(Extended(c.Result.Type.Element, l)))];
                break;
            case Prove p when lows.ContainsKey(p.Result.Name):
                break;
            case Prove p:
                ranges[p.Result.Name] = new(p.Low, p.High);
                values[p.Result.Name] = Of(p.A);
                break;
            case Binary { Op: Arith.Div or Arith.Rem, Result.Type.IsInt: true } b:
                values[b.Result.Name] = Divide(b);
                break;
            case Binary { Op: Arith.Min or Arith.Max, Result.Type.IsVector: false } b when Wide(b.Result.Type.Kind) && Bound(b.A) is { Low.Sign: >= 0 } p && Bound(b.B) is { Low.Sign: >= 0 } q && p.High <= ulong.MaxValue && q.High <= ulong.MaxValue:
                // Both operands fit in u64; compare/select as 64-bit words.
                values[b.Result.Name] = [wide.Word(b.Op, Kind.U64, Of(b.A)[0], Of(b.B)[0]), Operand.Const(0)];
                break;
            case Binary { Op: Arith.Add or Arith.Sub, Result.Type: { Kind: Kind.I128, IsVector: false } } b when Bound(b.Result).Within(SignedWord):
                values[b.Result.Name] = wide.Extended(wide.Word(b.Op, Kind.I64, Of(b.A)[0], Of(b.B)[0]));
                break;
            case Binary b when cuts.ContainsKey(b.Result.Name) || lows.ContainsKey(b.Result.Name):
                break;  // Folded into its narrowing conversion.
            case Conversion c when lows.TryGetValue(c.A.Name, out var low): {
                var kind = c.Result.Type.Kind;
                Operand Low(Value v) => (Wide(v.Type.Kind) ? WideLane(v, 0)[0] : One(v)) is var word && word.IsConstant && kind == Kind.U32 ? Operand.Const((uint)word.Constant) : word;
                Add(new Operation(Code.Arith, [Define(c.Result)[0].Register], [Low(low.A), Low(low.B)]) { Arith = low.Op, Mode = Mode.Wrap, Kind = kind });
                break;
            }
            case Conversion c when cuts.TryGetValue(c.A.Name, out var cut):
                if (Bound(c.A).Within(SignedWord)) {
                    values[c.Result.Name] = [wide.Arithmetic(Arith.Shr, Mode.Proved, Kind.I128, WideLane(cut.A, 0), Of(cut.B))[0]];
                } else {
                    Add(new Operation(Code.Convert, [Define(c.Result)[0].Register], [.. WideLane(cut.A, 0), Of(cut.B)[0]]) { ConvertOp = c.Op, From = Kind.I128, Kind = Kind.I64 });
                }
                break;
            case Binary b when Wide(b.Result.Type.Kind):
                PerWide(b.Result, k => wide.Arithmetic(b.Op, b.Mode, b.Result.Type.Kind, WideLane(b.A, k), WideLane(b.B, k)));
                break;
            case Unary { Op: UnaryOp.Direction } u: {
                var lanes = u.A.Type.Lanes;
                var places = Direction.Places(lanes);
                made.MakesCalls = true;
                Add(new Operation(Code.Call, [.. Define(u.Result).Select(r => r.Register)], Of(u.A)) {
                    Call = new CallShape(Routines.Symbol(Direction.Name(lanes)), false, null, places, places),
                });
                break;
            }
            case Unary { Op: UnaryOp.Isqrt, A.Type.Kind: Kind.U64 } u when !u.A.Type.IsVector && Bound(u.A).High is { Sign: >= 0 } high && high <= uint.MaxValue:
                // PIR widens narrow roots to u64. Keep both bounds to elide the correction and final extension.
                ranges[u.Result.Name] = new(0, Int.Isqrt((uint)high));
                Add(new Operation(Code.Unary, [Define(u.Result)[0].Register], [One(u.A)]) {
                    UnaryOp = u.Op, Kind = Kind.U64, From = high <= ushort.MaxValue ? Kind.U16 : Kind.U32,
                });
                break;
            case Unary { Op: UnaryOp.Sqrt, A.Type.Kind: Kind.U128 } u: {
                var shortRoot = RangeOf(u.A).High <= long.MaxValue;
                Add(new Operation(Code.Unary, [Define(u.Result)[0].Register], shortRoot ? [One(u.A)] : Of(u.A)) {
                    UnaryOp = u.Op, Kind = Kind.I64, From = Kind.U128,
                });
                break;
            }
            case Unary u when Wide(u.Result.Type.Kind):
                PerWide(u.Result, k => wide.Unary(u.Op, WideLane(u.A, k)));
                break;
            case Clamp c when Wide(c.Result.Type.Kind): {
                var kind = c.Result.Type.Kind;
                PerWide(c.Result, k => wide.Arithmetic(Arith.Min, Mode.Proved, kind, wide.Arithmetic(Arith.Max, Mode.Proved, kind, WideLane(c.X, k), WideLane(c.Lo, k)), WideLane(c.Hi, k)));
                break;
            }
            case Conversion c when Wide(c.A.Type.Kind) || Wide(c.Result.Type.Kind):
                var range = Wide(c.A.Type.Kind) && !Wide(c.Result.Type.Kind) ? Bound(c.A) : (Range?)null;
                PerWide(c.Result, k => wide.Convert(c.Op, c.A.Type.Kind, c.Result.Type.Kind, Wide(c.A.Type.Kind) ? WideLane(c.A, k) : [Of(c.A)[k]], range));
                break;
            case Xcr0 x:
                Add(new Operation(Code.Xcr0, [Define(x.Result)[0].Register], []) { Kind = Kind.U64 });
                break;
            case MultiplyWide m: {
                var d = Define(m.Result);
                Add(new Operation(m.Carryless ? Code.MultiplyCarryless : Code.MultiplyWide, [d[0].Register, d[1].Register], [One(m.A), One(m.B)]) { Kind = m.A.Type.Kind });
                break;
            }
            case Deposit d:
                Add(new Operation(d.Extracts ? Code.Extract : Code.Deposit, [Define(d.Result)[0].Register], [One(d.Bits), One(d.Mask)]) { Kind = d.Result.Type.Kind });
                break;
            case Disjoint d: {
                // One stretch ends before the other begins, or the other way round. The addresses are plain numbers here.
                Operand Before(Value from, Value size, Value to) {
                    var (end, ends) = (Operand.Reg(made.New(Kind.U64)), Operand.Reg(made.New(Kind.Bool)));
                    Add(new Operation(Code.Arith, [end.Register], [One(from), One(size)]) { Arith = Arith.Add, Mode = Mode.Wrap, Kind = Kind.U64 });
                    Add(new Operation(Code.Compare, [ends.Register], [end, One(to)]) { Cmp = Cmp.Le, Kind = Kind.U64 });
                    return ends;
                }
                var (first, second) = (Before(d.A, d.SizeA, d.B), Before(d.B, d.SizeB, d.A));
                Add(new Operation(Code.Arith, [Define(d.Result)[0].Register], [first, second]) { Arith = Arith.Or, Mode = Mode.Proved, Kind = Kind.Bool });
                break;
            }
            case Checksum c:
                Add(new Operation(Code.Checksum, [Define(c.Result)[0].Register], [One(c.State), One(c.Word)]) { Kind = Kind.U64 });
                break;
            case Carry c: {
                var uses = new[] { One(c.A), One(c.B), One(c.In) };
                Add(new Operation(Code.Carry, [Define(c.Result)[0].Register, Define(c.Out)[0].Register], uses) { Arith = c.Borrow ? Arith.Sub : Arith.Add, Kind = Kind.U64 });
                break;
            }
            case Binary b: {
                var (x, y, d) = (Of(b.A), Of(b.B), Define(b.Result));
                var fits = Fits(b, RangeOf);
                if (b.Op == Arith.Div && b.Result.Type.IsFixed && Bound(b.B).Low >= 0) fits = Operation.FixedFit.PositiveDivisor;
                var kind = b.Op is Arith.Min or Arith.Max ? Unsigned(b.A, b.B) : b.Result.Type.Kind;
                Lanes(b.Result, k => new Operation(Code.Arith, [d[k].Register], [Lane(x, k), Lane(y, k)]) { Arith = b.Op, Mode = b.Mode, Fits = fits, From = Types.Mixed(b.A.Type, b.B.Type) ? Kind.Unit64 : b.Result.Type.Kind, Kind = kind });
                break;
            }
            case Unary { Op: UnaryOp.Bswap } u when u.A.Type.Kind != Kind.U16 && useCounts[u.A.Name] == 1 && last == (u.A.Name, made.Operations.Count) && made.Operations[^1] is { Code: Code.Load } l:
                // Single-use bswap right after load fuses into movbe.
                made.Operations[^1] = new Operation(Code.Load, [Define(u.Result)[0].Register], l.Uses) { Kind = l.Kind, Swapped = true };
                break;
            case Unary u: {
                var (x, d) = (Of(u.A), Define(u.Result));
                last = (u.Result.Name, made.Operations.Count + 1);
                Lanes(u.Result, k => new Operation(Code.Unary, [d[k].Register], [x[k]]) { UnaryOp = u.Op, Kind = u.Result.Type.Kind });
                break;
            }
            case Compare c: {
                var (uses, cmp, kind) = Compared(c);
                Add(new Operation(Code.Compare, [Define(c.Result)[0].Register], uses) { Cmp = cmp, Kind = kind, Taken = c.Holds });
                break;
            }
            case Select s when IsBit(s):
                values[s.Result.Name] = Of(s.Cond);
                break;
            case Select s: {
                var (x, y, d) = (Of(s.A), Of(s.B), Define(s.Result));
                var (uses, cmp, kind) = deferred.GetValueOrDefault(s.Cond.Name) is Compare c ? Compared(c) is var asked && asked.Kind == c.A.Type.Kind && !Wide(asked.Kind) ? asked with { Kind = Unsigned(c.A, c.B) } : asked : ([One(s.Cond), Operand.Const(0)], Cmp.Ne, Kind.Bool);
                for (var k = 0; k < d.Length; k++) {
                    Add(new Operation(Code.Select, [d[k].Register], [.. uses, x[k], y[k]]) { Cmp = cmp, From = kind, Kind = Part(s.Result.Type.Kind) });
                }
                break;
            }
            case Clamp c: {
                var (x, lo, hi, d) = (Of(c.X), Of(c.Lo), Of(c.Hi), Define(c.Result));
                for (var k = 0; k < d.Length; k++) {
                    var raised = Operand.Reg(made.New(c.Result.Type.Kind));
                    Add(new Operation(Code.Arith, [raised.Register], [x[k], lo[k]]) { Arith = Arith.Max, Kind = Unsigned(c.X, c.Lo) });
                    Add(new Operation(Code.Arith, [d[k].Register], [raised, hi[k]]) { Arith = Arith.Min, Kind = Unsigned(c.Lo, c.Hi) });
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
                    Add(new Operation(Code.Load, [d[k].Register], Memory(at, l.Offset + (long)k * kind.Size)) { Kind = kind });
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
                    Add(new Operation(Code.Store, [], Memory(at, s.Offset + (long)k * kind.Size, v[k])) { Kind = kind });
                }
                break;
            }
            case Pir.Fault x:
                Add(new Operation(Code.Fault, [], Memory(At(x.At), 0)));
                break;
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
                    at = wide.Word(Arith.Shl, Kind.U64, at, Operand.Const(1));  // Scale index because x86 addressing scales by at most 8.
                }
                for (var k = 0; k < d.Length; k++) {
                    Add(new Operation(Code.Load, [d[k].Register], Memory(new(Named(new(SymbolKind.Table, l.Table)), at, kind.Size, 0, Lookup: true), 8 * k)) { Kind = kind });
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
                made.Buffers.Add(Frame.Aligned(s.Bytes));
                Add(new Operation(Code.Buffer, [], s.Used is null ? [] : [One(s.Used)]) { Number = made.Buffers.Count - 1, Usual = s.Usual });
                values[s.Result.Name] = [Operand.Buffer(made.Buffers.Count - 1)];
                break;
            case Pir.Call c:
                Call(c);
                break;
            case Pir.Split s: {
                Kind[] types = [.. Formats.Abi.Split.Args];
                Operand[] uses = [One(s.Context), Operand.Const(0), One(s.Count), Operand.Const((ulong)s.Grain), Named(new(SymbolKind.Function, s.Body))];
                made.MakesCalls = true;
                Add(new Operation(Code.Call, [Define(s.Result)[0].Register], uses) {
                    Call = new CallShape(new(SymbolKind.Import, SplitSlot + s.Body), true, null, Places.Arguments(Convention.Puck, types), Places.Results(types, [Kind.U32])),
                });
                break;
            }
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
                throw new Refusal("PIR08", $"The x86-64 back end cannot compile GPU instruction `{instr.GetType().Name.ToLowerInvariant()}`; compile a CPU function");
        }
    }

    /// <summary>Returns a symbol operand, adding the symbol and its addressable size to <see cref="MachineFunction.Symbols"/> if absent.</summary>
    Operand Named(Symbol symbol) {
        var at = made.Symbols.FindIndex(s => s.Symbol == symbol);
        if (at < 0) {
            at = made.Symbols.Count;
            made.Symbols.Add((symbol, symbol.Kind switch {
                SymbolKind.Cell => 64,
                SymbolKind.Table => made.Constants.TryGetValue(symbol.Name, out var lanes) ? lanes.Length : module.Tables.First(t => t.Name == symbol.Name) is var t ? t.Values.Count * t.Element.Kind.Size : 0,
                SymbolKind.Function or SymbolKind.Import => 1,
            }));
        }
        return Operand.Of(at);
    }

    internal static bool Signed(Kind k) => k.IsSigned || k.IsFixed || k == Kind.Snorm16;

    /// <summary>Emits a conversion, eliding no-op widenings and in-range wraps because all integers are held extended to 64 bits.</summary>
    void Conversion(Conversion c) {
        var (from, to, x) = (c.A.Type.Kind, c.Result.Type.Kind, Of(c.A));
        var same = c.Op == ConvertOp.Raw && from != Kind.Float32 && (to != Kind.Fixed64 || Bound(c.A).Low > long.MinValue) || c.Op == ConvertOp.Convert && ((c.A.Type.IsInt && c.Result.Type.IsInt) || (from, to) is (Kind.Fixed32, Kind.Fixed64) or (Kind.Ptr, Kind.U64) or (Kind.U64, Kind.Ptr))
            || c.Op == ConvertOp.Wrap && c is { A.Type.IsInt: true, Result.Type: { IsInt: true, IsVector: false } }
                && (to.Size == 8 || RangeOf(c.A).Within(Range.Of(c.Result.Type)));
        if (same) {
            values[c.Result.Name] = x;
            return;
        }
        var d = Define(c.Result);
        // Skip saturation for fixed64 values within unit64 range, or overflow handling when the rounding bias fits.
        var exact = from == Kind.Fixed64 && to == Kind.Unit64 && RangeOf(c.A).Within(new Range(-131072, 131071))
            || c.Op == ConvertOp.Round && from.IsFixed && Bound(c.A).High <= long.MaxValue - (BigInteger.One << (Fixed.Bits(from) - 1));
        Lanes(c.Result, k => new Operation(Code.Convert, [d[k].Register], [x[k]]) { ConvertOp = c.Op, From = from, Kind = to, Fits = exact ? Operation.FixedFit.Result : Operation.FixedFit.Check });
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

    void CallThrough(Seq<Value> results, Seq<Value> args, Kind[] types, Symbol? target, bool throughSlot, Symbol? thunk, Operand? address) {
        var at = Places.Arguments(Convention.Puck, types);
        var to = Places.Results(types, Flat(results.Select(r => r.Type)));
        made.MakesCalls = true;
        made.OutgoingSlots = Math.Max(made.OutgoingSlots, Math.Max(Places.Stacked(at), Places.Stacked(to)));
        var uses = args.SelectMany(Scalars).ToList();
        if (address is { } a) {
            uses.Add(a);
        }
        var (defines, packed) = Arriving(results);
        Add(new Operation(Code.Call, defines, [.. uses]) { Call = new CallShape(target, throughSlot, thunk, at, to) });
        packed();
    }

    /// <summary>Deferred fault blocks emitted after the function body so normal execution never jumps over them.</summary>
    readonly Queue<Action> faults = new();

    void If(If i) {
        if (i is { Results.Count: 0, Else: null } && i.Then.Body.Any(x => x is Pir.Fault)) {
            var fault = Label();
            Branch(i.Cond, true, fault);
            faults.Enqueue(() => {
                Mark(fault);
                Region(i.Then);
            });
            return;
        }
        var (otherwise, end) = (Label(), Label());
        Branch(i.Cond, false, otherwise, i.Answers == Answers.Guessed, i.Holds);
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
        Mark(otherwise, i.Answers == Answers.Mostly);
        Arm(i.Else);
        Mark(end);
    }

    /// <summary>
    /// Lowers bottom-tested loops (spec/pir.md §3.1). Check the guard after the body and count iterations where required.
    /// A dedicated counter with no index users counts down so the subtraction flags control the back edge.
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
        // The outermost loop makes its vector constants once, before it begins.
        var outermost = preheader is null && !once;
        if (outermost) {
            preheaders.Add(preheader = new Preheader(new Operation(Code.Moves, [], [])));
            Add(preheader.Marker);
        }
        var inits = l.Inits.SelectMany(Of).ToList();
        // Linear function test replacement when a constant-stepped value counts the iterations directly.
        var ends = l.Ends && !counted;
        var (stepped, last) = counted || once || ends ? default : Counted(l);
        var own = counted || !once && !ends && stepped is null;
        Moves([.. own ? [counter] : Array.Empty<Operand>(), .. carried], [.. own ? [Operand.Const(counted ? 0 : (ulong)l.Bound)] : Array.Empty<Operand>(), .. inits]);
        var (head, turn, end) = (Label(), Label(), Label());
        var results = l.Results.SelectMany(Define).ToList();
        var leaving = new Queue<Action>();
        var turns = new List<(int At, List<Operand> Given)>();
        if (!once) {
            Add(new Operation(Code.Label, [], []) { Number = head, Loops = !Rewrite.All(l.Body).Any(i => i is Loop), Turns = l.Bound == 0 ? ulong.MaxValue : (ulong)l.Bound, Usual = l.Usual });
        }
        var goesOn = ((Next)l.Body.Body[^1]).While;
        Ending(l.Body, goesOn, Deciding(goesOn), leaving, last => {
            var next = (Next)last;
            var given = next.Values.SelectMany(Of).ToList();
            var goes = once ? false : next.While is null ? true : Known(next.While);
            if (goes == false) {
                Moves(results, given);
                Jump(end);
                return;
            }
            if (goes is null) {
                var exit = results.Count == 0 ? end : Label();
                Branch(next.While!, false, exit);
                if (exit != end) {
                    leaving.Enqueue(() => {
                        Mark(exit);
                        Moves(results, given);
                        Jump(end);
                    });
                }
            }
            turns.Add((made.Operations.Count, given));
            Add(new Operation(Code.Moves, [], []));
            Jump(ends ? head : turn);
        });
        // Skip back-edge copies for unchanged constants and use the constants directly at the counted exit.
        var moving = Enumerable.Range(0, carried.Count).Where(k => !inits[k].IsConstant || turns.Exists(t => t.Given[k] != inits[k])).ToList();
        foreach (var (at, given) in turns) {
            var moved = moving.Where(k => carried[k] != given[k]).ToList();
            made.Operations[at] = new Operation(Code.Moves, [.. moved.Select(k => carried[k].Register)], [.. moved.Select(k => given[k])]);
        }
        if (!once && !ends) {
            Mark(turn);
            if (stepped is not null) {
                Add(new Operation(Code.JumpUnless, [], [One(stepped), Operand.Const(last)]) { Cmp = Cmp.Eq, Kind = stepped.Type.Kind, Number = head });
            } else if (l.Ends) {
                // Only the condition ends this loop. Its limit may be 2^32 or none, which the 32-bit counter cannot be compared with.
                Add(new Operation(Code.Arith, [counter.Register], [counter, Operand.Const(1)]) { Arith = Arith.Add, Mode = Mode.Wrap, Kind = Kind.U32 });
                Jump(head);
            } else {
                Add(new Operation(Code.Turn, [counter.Register], counted ? [counter, Operand.Const((ulong)l.Bound)] : [counter]) { Number = head });
            }
            // A counted exit takes the last carried values. Guard exits can supply results directly or via deferred moves.
            Moves(results, carried.Select((c, k) => moving.Contains(k) ? c : inits[k]));
            if (leaving.Count > 0) {
                Jump(end);
            }
        }
        while (leaving.TryDequeue(out var leave)) {
            leave();
        }
        Mark(end);
        if (outermost) {
            preheader = null;
        }
    }

    /// <summary>
    /// Finds a constant-start induction variable with a proved nonzero step. The value after the full iteration limit
    /// uniquely identifies that iteration because addition cannot wrap (linear function test replacement, Cocke and Kennedy, 1977).
    /// </summary>
    (Value? Stepped, ulong Last) Counted(Loop l) {
        var next = (Next)l.Body.Body[^1];
        var first = l.Index ? 1 : 0;
        for (var k = 0; k < l.Inits.Count; k++) {
            var p = l.Body.Params[first + k];
            if (p.Type is { IsInt: true, IsVector: false, Width: 32 or 64 } && Constant(l.Inits[k]) is { } from
                && l.Body.Body.FirstOrDefault(i => i.Defines.Any(d => d.Name == next.Values[k].Name)) is Binary { Op: Arith.Add, Mode: Mode.Proved } b && b.A == p && Constant(b.B) is { IsZero: false } step
                && from + step * l.Bound is var last && BigInteger.Abs(last) <= int.MaxValue) {
                return (p, (ulong)(long)last);
            }
        }
        return default;
    }

    /// <summary>Evaluates whether the loop continues given known constants on one path, or returns <see langword="null"/> if indeterminate.</summary>
    delegate bool? Outcome(Func<Value, BigInteger[]?> known);

    Outcome Deciding(Value? goesOn) => known => goesOn is not null && known(goesOn) is [var truth] ? truth != 0 : null;

    /// <summary>Finds a trailing <c>if</c>/<c>else</c> separated from the terminator by at most five expressions.</summary>
    static (int At, If If)? Last(Region r) {
        for (var at = r.Body.Count - 2; at >= 0 && at > r.Body.Count - 8; at--) {
            if (r.Body[at] is If { Else: not null } x) {
                return (at, x);
            }
            if (!Values.IsExpression(r.Body[at])) {
                break;
            }
        }
        return null;
    }

    /// <summary>Composes <paramref name="outcome"/> with the yielded values of <paramref name="arm"/> and any trailing pure expressions.</summary>
    Outcome After(Region r, int at, If x, Region arm, Outcome outcome) => known => {
        var more = new Dictionary<string, BigInteger[]>(StringComparer.Ordinal);
        BigInteger[]? Now(Value v) => more.GetValueOrDefault(v.Name) ?? constants.GetValueOrDefault(v.Name);
        foreach (var (result, value) in x.Results.Zip(arm.Body[^1].Uses)) {
            if (known(value) is { } c) {
                more[result.Name] = c;
            }
        }
        foreach (var i in r.Body.Skip(at + 1)) {
            if (Exits.Folded(i, Now) is { } values) {
                more[i.Defines.First().Name] = values[0];
            }
        }
        return outcome(Now);
    };

    /// <summary>Returns a continuation outcome per path through the trailing branches recognized by <see cref="Last"/>.</summary>
    IEnumerable<bool?> Outcomes(Region r, Outcome outcome) => Last(r) is var (at, x)
        ? Outcomes(x.Then, After(r, at, x, x.Then, outcome)).Concat(Outcomes(x.Else!, After(r, at, x, x.Else!, outcome))) : [outcome(v => constants.GetValueOrDefault(v.Name))];

    /// <summary>Returns a trailing <c>if</c> eligible for exit specialization (&lt;= 8 paths, at least one decided or returning the guard directly).</summary>
    (int At, If If)? Split(Region r, Value? goesOn, Outcome outcome) =>
        goesOn is not null && Last(r) is var (at, x) && Outcomes(r, outcome).ToList() is { Count: <= 8 } all && (all.Exists(o => o is not null) || x.Results.Contains(goesOn)) ? (at, x) : null;

    /// <summary>Returns the value yielded by <paramref name="arm"/> for <paramref name="goesOn"/> if passed straight through.</summary>
    static Value? Answer(If x, Region arm, Value? goesOn) => x.Results.Zip(arm.Body[^1].Uses).Where(p => p.First == goesOn).Select(p => p.Second).FirstOrDefault();

    /// <summary>Marks single-use loop guards yielded by branches as candidates for deferred tests.</summary>
    void FindAnswers(Region r, Value? goesOn, Outcome outcome, Stack<string> jumps) {
        if (Split(r, goesOn, outcome) is var (at, x) && useCounts[goesOn!.Name] == 1) {
            foreach (var arm in x.Regions) {
                if (Answer(x, arm, goesOn) is { } answer) {
                    jumps.Push(answer.Name);
                    FindAnswers(arm, answer, After(r, at, x, arm, outcome), jumps);
                }
            }
        }
    }

    /// <summary>Tries to decide a condition from constants, including a decisive operand of AND or OR. Returns null if unknown.</summary>
    bool? Known(Value condition) {
        switch (deferred.GetValueOrDefault(condition.Name)) {
            case Compare c when c.A.Type.Kind != Kind.Float32 && !tested.ContainsKey(c.Result.Name) && Of(c.A) is [{ IsConstant: true } x] && Of(c.B) is [{ IsConstant: true } y]: {
                var order = Signed(c.A.Type.Kind) ? ((long)x.Constant).CompareTo((long)y.Constant) : x.Constant.CompareTo(y.Constant);
                return c.Op switch { Cmp.Eq => order == 0, Cmp.Ne => order != 0, Cmp.Lt => order < 0, Cmp.Le => order <= 0, Cmp.Gt => order > 0, Cmp.Ge => order >= 0 };
            }
            case Compare: return null;
            case Unary n: return !Known(n.A);
            case Binary b: return (Known(b.A), Known(b.B), b.Op == Arith.Or) switch {
                (true, _, true) or (_, true, true) => true, (false, _, false) or (_, false, false) => false, (null, _, _) or (_, null, _) => null, var (x, _, _) => x,
            };
            default: return Of(condition) is [{ IsConstant: true } bit] ? bit.Constant != 0 : null;
        }
    }

    /// <summary>
    /// Lowers a loop body with tail duplication for trailing <c>if</c> branches that determine continuation (<paramref name="goesOn"/>).
    /// Emits an arm known to exit after the loop when the other can continue, keeping the continuing path first.
    /// </summary>
    void Ending(Region r, Value? goesOn, Outcome outcome, Queue<Action> leaving, Action<Instr> end) {
        var known = (divided.Count, spread.Count);
        if (Split(r, goesOn, outcome) is not var (at, x)) {
            foreach (var i in r.Body.Take(r.Body.Count - 1)) {
                Instruction(i);
            }
            end(r.Body[^1]);
            Forget(known);
            return;
        }
        foreach (var i in r.Body.Take(at)) {
            Instruction(i);
        }
        // Select one branch followed by trailing ops, substituting its yielded values (including deferred flags).
        void Arm(Region arm) => Ending(arm, Answer(x, arm, goesOn) ?? goesOn, After(r, at, x, arm, outcome), leaving, given => {
            foreach (var (result, value) in x.Results.Zip(given.Uses)) {
                if (deferred.Remove(value.Name, out var condition)) {
                    deferred[result.Name] = condition;
                } else {
                    deferred.Remove(result.Name);
                    values[result.Name] = Of(value);
                }
            }
            foreach (var i in r.Body.Skip(at + 1).Take(r.Body.Count - at - 2)) {
                Instruction(i);
            }
            end(r.Body[^1]);
        });
        bool Leaves(Region arm) => Outcomes(arm, After(r, at, x, arm, outcome)).All(o => o == false);
        var away = Label();
        var turned = Leaves(x.Then) && !Leaves(x.Else!);
        var (first, second) = turned ? (x.Else!, x.Then) : (x.Then, x.Else!);
        Branch(x.Cond, turned, away, x.Answers == Answers.Guessed, x.Holds);
        Arm(first);
        void Other() {
            Mark(away, !turned && x.Answers == Answers.Mostly);
            Arm(second);
        }
        if (Leaves(second)) {
            leaving.Enqueue(Other);
        } else {
            Other();
        }
        Forget(known);
    }
}
