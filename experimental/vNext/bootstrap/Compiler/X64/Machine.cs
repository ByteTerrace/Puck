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
    const int Plain = -1, InFrame = -2, ToSymbol = -3, Loaded = -4, Lookup = -5, None = 255;
    public static Operand Reg(int r) => new(r, 0);
    public static Operand Const(ulong v) => new(Plain, v);
    /// <summary>The address some bytes into the n-th of <see cref="MachineFunction.Buffers"/>, or past the n-th of its symbols.</summary>
    public static Operand Buffer(int number, int past = 0) => new(InFrame, (ulong)number << 32 | (uint)past);
    public static Operand Of(int symbol, int past = 0) => new(ToSymbol, (ulong)symbol << 32 | (uint)past);
    /// <summary>The memory at <c>uses[from] + uses[index] × scale + past</c>.</summary>
    public static Operand Memory(int from, int? index, int scale, int past, bool lookup = false) => new(lookup ? Lookup : Loaded, (ulong)(uint)past | (ulong)scale << 32 | (ulong)from << 40 | (ulong)(index ?? None) << 48);

    public bool IsRegister => Register >= 0;
    public bool IsConstant => Register == Plain;
    public bool IsBuffer => Register == InFrame;
    public bool IsSymbol => Register == ToSymbol;
    public bool IsMemory => Register is Loaded or Lookup;
    /// <summary>Only PIR lookup proves that the entire read is inside a table (PIR13).</summary>
    public bool IsLookup => Register == Lookup;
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
    Arith, Unary, Compare, Select, Convert, Load, Store, Update, Atomic, Address, AddressOf, Buffer, Divide, MultiplyWide, MultiplyCarryless, Checksum, Carry, Packed, Xcr0, Fault, Accumulate,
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
    public (int Size, bool Signed) Takes => (Code is Code.Convert or Code.Select ? From : Kind) is var k && Selector.Wide(k) ? (8, false) : (k.Size, Selector.Signed(k));
    public Arith Arith { get; init; }
    public Mode Mode { get; init; }
    public enum FixedFit { Check, Result, Product, PositiveDivisor }
    public FixedFit Fits { get; init; }
    public UnaryOp UnaryOp { get; init; }
    public Cmp Cmp { get; init; }
    public ConvertOp ConvertOp { get; init; }
    public AtomicOp AtomicOp { get; init; }
    public PackedOp PackedOp { get; init; }
    /// <summary>A <see cref="Code.Carry"/> whose carry in is the flag an earlier one left (<see cref="Flags"/>).</summary>
    public bool ByFlag { get; init; }
    public bool KeepCarry { get; set; }
    /// <summary>A label that a loop with no other inside it jumps back to.</summary>
    public bool Loops { get; init; }
    /// <summary>A jump that a program's own question decides, so that the processor may guess it wrong.</summary>
    public bool Guessed { get; init; }
    /// <summary>A label after which stands what seldom runs.</summary>
    public bool Seldom { get; init; }
    /// <summary>How often a loop runs what follows its label, at most.</summary>
    public ulong Turns { get; init; }
    /// <summary>Where in the source the statement starts that this is part of; 0 where that is not known.</summary>
    public int At { get; set; }
    /// <summary>A load or store of the bytes in the other order (movbe).</summary>
    public bool Swapped { get; init; }
    /// <summary>A label's number, a buffer's, an instruction's immediate, or a bit for each result of a <see cref="Code.Divide"/> that nothing reads. The emitter sends a jump on to where the jump it would come to goes.</summary>
    public int Number { get; set; }
    public Symbol Symbol { get; init; }
    public CallShape? Call { get; init; }

    /// <summary>The same operation on other uses, its condition turned or made a test of bits of this kind.</summary>
    public Operation With(Operand[] uses, Cmp? cmp = null, Kind? tests = null, Arith? arith = null) => new(Code, Defines, uses) {
        Kind = Code == Code.Select ? Kind : tests ?? Kind, From = Code == Code.Select ? tests ?? From : From, Arith = arith ?? Arith, Mode = Mode, Fits = Fits, UnaryOp = UnaryOp, Cmp = cmp ?? Cmp, ConvertOp = ConvertOp,
        AtomicOp = AtomicOp, PackedOp = PackedOp, ByFlag = ByFlag, Swapped = Swapped, Number = Number, Symbol = Symbol, Call = Call, Tests = Tests || tests is not null, Guessed = Guessed,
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

    static readonly Gpr[] Given = [Gpr.Rax, Gpr.Rdx, Gpr.Rcx, Gpr.Rsi, Gpr.Rdi, Gpr.R8, Gpr.R9];

    public static Place[] Arguments(Convention c, IReadOnlyList<Kind> args) => [.. Abi.Locate(c, args, null).Args.Select(Parse)];

    static Place Parse(string s) => s[0] switch {
        'x' => new(PlaceKind.Xmm, int.Parse(s[3..])),
        '[' => new(PlaceKind.Stack, int.Parse(s[5..^1]) / 8 - 1),
        _ => new(PlaceKind.Gpr, Array.IndexOf(Names, s)),
    };

    /// <summary>
    /// Results: as many as there are registers that a call need not keep (spec/abi.md §1). The rest lie above the stack arguments, in slots that the caller made.
    /// </summary>
    public static Place[] Results(IReadOnlyList<Kind> results, int stackArguments) {
        var places = new Place[results.Count];
        var (ints, floats, stack) = (0, 0, stackArguments);
        for (var i = 0; i < places.Length; i++) {
            places[i] = results[i] == Kind.Float32
                ? floats < 8 ? new(PlaceKind.Xmm, floats++) : new(PlaceKind.Stack, stack++)
                : ints < Given.Length ? new(PlaceKind.Gpr, (int)Given[ints++]) : new(PlaceKind.Stack, stack++);
        }
        return places;
    }

    public static int Stacked(IEnumerable<Place> places) => places.Where(p => p.Kind == PlaceKind.Stack).Select(p => p.Number + 1).DefaultIfEmpty(0).Max();
}

/// <summary>A function as machine operations, before and after allocation.</summary>
public sealed class MachineFunction(string name) {
    public string Name { get; } = name;
    public List<Operation> Operations { get; } = [];
    /// <summary>Whether each virtual register holds a float32 or a packed vector (an xmm or a ymm) or anything else (a general register).</summary>
    public List<bool> IsFloat { get; } = [];
    /// <summary>The slots a frame keeps it in: two for four u32, four for four u64, and one for all else.</summary>
    public List<int> Slots { get; } = [];
    /// <summary>The whole 16s each buffer takes, which the frame reserves and the fill writes; <see cref="Operation.Number"/> indexes it.</summary>
    public List<int> Buffers { get; } = [];
    /// <summary>What <see cref="Operand.Of"/> names, and how many bytes it has.</summary>
    public List<(Symbol Symbol, int Bytes)> Symbols { get; } = [];
    /// <summary>The 8-byte slots the calls it makes need below the frame.</summary>
    public int OutgoingSlots { get; set; }
    public bool MakesCalls { get; set; }
    /// <summary>Whether other threads may see in which order it reads memory: node code.</summary>
    public bool Ordered { get; init; }
    public int Labels { get; set; }

    public int New(Kind k) {
        IsFloat.Add(k == Kind.Float32);
        Slots.Add(1);
        return IsFloat.Count - 1;
    }

    public int NewPacked(Kind k) {
        IsFloat.Add(true);
        Slots.Add(k == Kind.U64 ? 4 : 2);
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
    readonly Dictionary<string, Value> squares = new(StringComparer.Ordinal);
    /// <summary>Pairs shifted right by 2 to 63, each used once, by the conversion that holds the rest in a word: it does both.</summary>
    readonly Dictionary<string, Binary> cuts = new(StringComparer.Ordinal);
    readonly Dictionary<string, Range> ranges = new(StringComparer.Ordinal);
    readonly Dictionary<string, BigInteger[]> constants = new(StringComparer.Ordinal);
    readonly Function function;
    /// <summary>The value the newest load or unary operation made, and how many operations there were then: what a movbe is made of.</summary>
    (string Name, int Count) last;

    /// <summary>An address as one instruction takes it.</summary>
    readonly record struct Address(Operand From, Operand? Index, int Scale, int Past, bool Lookup = false);
    /// <summary>Addresses no register holds, by the value's name.</summary>
    readonly Dictionary<string, Address> addresses = new(StringComparer.Ordinal);
    /// <summary>How many of an address's uses take it apart: a load's, a store's, and those of an address some bytes on.</summary>
    readonly Dictionary<string, int> reached = new(StringComparer.Ordinal);

    Selector(Module module, Function f, bool executable, Convention platform) {
        (this.module, this.executable, this.platform, function) = (module, executable, platform, f);
        made = new MachineFunction(f.Name) { Ordered = f.Effect == Effect.Node };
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
        f = Values.Run(module, Exits.Run(Unroll.Run(f)));
        var s = new Selector(module, f, executable, platform);
        s.Parameters();
        s.Region(f.Body);
        while (s.faults.TryDequeue(out var fault)) {
            fault();
        }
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

    /// <summary>What is known of a fixed sum or product before it runs, which decides its code.</summary>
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

    /// <summary>Where the statement starts that is being made into operations.</summary>
    int statement;
    void Add(Operation o) {
        o.At = statement;
        made.Operations.Add(o);
    }
    Operand[] Of(Value v) => values[v.Name];
    Operand One(Value v) => values[v.Name][0];

    /// <summary>New registers for a value: one for each lane, two for each of 128 bits, or one for a packed vector.</summary>
    Operand[] Define(Value v) {
        if (Packed(v.Type)) {
            return values[v.Name] = [Operand.Reg(made.NewPacked(v.Type.Kind))];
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
    void Mark(int label, bool seldom = false) => Add(new Operation(Code.Label, [], []) { Number = label, Seldom = seldom });
    void Jump(int label) => Add(new Operation(Code.Jump, [], []) { Number = label });

    void Moves(IEnumerable<Operand> to, IEnumerable<Operand> from) {
        var pairs = to.Zip(from).Where(p => p.First != p.Second).ToList();
        if (pairs.Count > 0) {
            Add(new Operation(Code.Moves, [.. pairs.Select(p => p.First.Register)], [.. pairs.Select(p => p.Second)]));
        }
    }

    internal static Cmp Mirrored(Cmp c) => c switch { Cmp.Lt => Cmp.Gt, Cmp.Le => Cmp.Ge, Cmp.Gt => Cmp.Lt, Cmp.Ge => Cmp.Le, _ => c };
    internal static Cmp Inverse(Cmp c) => c switch { Cmp.Eq => Cmp.Ne, Cmp.Ne => Cmp.Eq, Cmp.Lt => Cmp.Ge, Cmp.Le => Cmp.Gt, Cmp.Gt => Cmp.Le, _ => Cmp.Lt };

    /// <summary>The kind that two numbers are compared as: where neither is below zero, the one of their size without a sign, whose order the carry alone says.</summary>
    Kind Unsigned(Value a, Value b) => a.Type.Kind is var kind && !Wide(kind) && kind != Kind.Float32 && Signed(kind) && Bound(a).Low >= 0 && Bound(b).Low >= 0
        ? kind.Size switch { 1 => Kind.U8, 2 => Kind.U16, 4 => Kind.U32, _ => Kind.U64 } : kind;

    /// <summary>A compare's operands, what holds of them and their kind, a constant on the right where there is one. Where a 128-bit constant ends at a whole word the upper words alone decide.</summary>
    (Operand[] Uses, Cmp Cmp, Kind Kind) Compared(Compare c) {
        if (tested.TryGetValue(c.Result.Name, out var packed)) {
            return ([One(packed), Operand.Const(0)], c.Op, packed.Type.Kind);
        }
        var (x, y) = (Of(c.A), Of(c.B));
        var kind = c.A.Type.Kind;
        if (Wide(kind)) {
            // Two numbers that each fit a word are compared as words.
            var (p, q) = (Bound(c.A), Bound(c.B));
            if ((p.Low >= 0 && q.Low >= 0 && p.High <= ulong.MaxValue && q.High <= ulong.MaxValue ? Kind.U64 : p.Within(SignedWord) && q.Within(SignedWord) ? Kind.I64 : kind) is var word && word != kind) {
                return x[0].IsConstant ? ([y[0], x[0]], Mirrored(c.Op), word) : ([x[0], y[0]], c.Op, word);
            }
            var op = c.Op;
            if (x[0].IsConstant && x[1].IsConstant) {
                (x, y, op) = (y, x, Mirrored(op));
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
        return x[0].IsConstant && x.Length == 1 && kind != Kind.Float32 ? ([.. y, .. x], Mirrored(c.Op), kind) : ([.. x, .. y], c.Op, kind);
    }

    /// <summary>
    /// Jumps where a condition is as given. A compare held back for this is the jump's own flags, and what joins conditions is a jump for
    /// each, so the second is only asked where the first leaves it open.
    /// </summary>
    /// <param name="guessed">Whether a program's own question decides it (<see cref="Operation.Guessed"/>): one question is one guess, so only its last jump is said to be.</param>
    void Branch(Value condition, bool when, int label, bool guessed = false) {
        switch (deferred.GetValueOrDefault(condition.Name)) {
            case Compare c when when && c.A.Type.Kind == Kind.Float32: {
                // Its inverse is another compare where one of them is no number.
                var past = Label();
                Branch(condition, false, past, guessed);
                Jump(label);
                Mark(past);
                break;
            }
            case Compare c: {
                var (uses, cmp, kind) = Compared(c);
                Add(new Operation(Code.JumpUnless, [], uses) { Cmp = when ? Inverse(cmp) : cmp, Kind = kind, Number = label, Guessed = guessed });
                break;
            }
            case Unary n:
                Branch(n.A, !when, label, guessed);
                break;
            case Binary b when b.Op == Arith.Or == when:
                Branch(b.A, when, label);
                Branch(b.B, when, label, guessed);
                break;
            case Binary b: {
                var past = Label();
                Branch(b.A, !when, past);
                Branch(b.B, when, label, guessed);
                Mark(past);
                break;
            }
            default:
                Add(new Operation(Code.JumpUnless, [], [One(condition), Operand.Const(0)]) { Cmp = when ? Cmp.Eq : Cmp.Ne, Kind = Kind.Bool, Number = label, Guessed = guessed });
                break;
        }
    }

    /// <summary>A bool as a number, 1 or 0, is the bool's own register.</summary>
    bool IsBit(Select s) => s.Result.Type is { IsInt: true, IsVector: false } && Constant(s.A) == 1 && Constant(s.B) == 0 && !Wide(s.Result.Type.Kind);
    BigInteger? Constant(Value v) => constants.GetValueOrDefault(v.Name) is [var one] ? one : null;


    /// <summary>What is used once, by a jump, or by choices alone; and what joins such conditions, with each that only it uses.</summary>
    void FindConditions(Region body) {
        var made = new Dictionary<string, Instr>(StringComparer.Ordinal);
        var shifts = new Dictionary<string, Binary>(StringComparer.Ordinal);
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
                case Conversion { Op: ConvertOp.Narrow, Result.Type.Kind: Kind.I64 } c when shifts.TryGetValue(c.A.Name, out var shift):
                    cuts[c.A.Name] = shift;
                    break;
                case Compare c: made[c.Result.Name] = c; break;
                case Binary { Result.Type: { Kind: Kind.Bool, IsVector: false }, Op: Arith.And or Arith.Or } b: made[b.Result.Name] = b; break;
                case Unary { Result.Type: { Kind: Kind.Bool, IsVector: false }, Op: UnaryOp.Not } n: made[n.Result.Name] = n; break;
                case If x: jumps.Push(x.Cond.Name); break;
                case Select s when !Packed(s.Result.Type) && !IsBit(s) && made.GetValueOrDefault(s.Cond.Name) is Compare { A.Type.Kind: not Kind.Float32 and var kind }:
                    // Choices that follow each other take one comparison. To compare a word again costs what asking a bool does, and the bool
                    // is never made; a pair is compared once.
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

    static Kind Abi(PType t) => Checker.AbiOf(PType.Of(Part(t.Kind))) ?? throw new Refusal("PIR04", $"the x86-64 back end has no {t.Kind.ToString().ToLowerInvariant()} yet; use float32, or convert on the GPU");
    static Kind[] Flat(IEnumerable<PType> types) => [.. types.SelectMany(t => Enumerable.Repeat(Abi(t), t.Lanes * Parts(t.Kind)))];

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
            var lanes = Enumerable.Range(0, 4).Select(_ => Operand.Reg(made.New(v.Type.Kind))).ToArray();
            packs.Add(() => values[v.Name] = [Pack(v.Type.Kind, PackedOp.Build, 0, lanes)]);
            return lanes;
        }).Select(o => o.Register).ToArray();
        return (defines, () => packs.ForEach(p => p()));
    }

    /// <summary>A constant's bits as its register holds it: extended to 64 by its type (spec/abi.md §1).</summary>
    static ulong Extended(PType t, UInt128 bits) => t.IsFloat ? (ulong)bits : (ulong)(Literals.Value(t, bits) & ulong.MaxValue);

    // ---- instructions

    void Region(Region r) {
        var known = (divided.Count, spread.Count);
        foreach (var i in r.Body) {
            if (!i.IsTerminator) {
                Instruction(i);
            } else if (i is Return ret) {
                var shape = Flat(function.Results);
                var stack = Places.Stacked(Places.Arguments(Convention.Puck, Flat(function.Params.Select(p => p.Type))));
                Add(new Operation(Code.Return, [], [.. ret.Values.SelectMany(Scalars)]) { Call = new CallShape(null, false, null, [], Places.Results(shape, stack)) });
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

    /// <summary>A buffer's or a symbol's address some bytes on, where that needs no register: near the buffer, and inside what the symbol names.</summary>
    Operand? Moved(Operand from, long by) => from.IsBuffer && from.Past + by is >= -(1 << 20) and <= 1 << 20 || from.IsSymbol && from.Past + by is >= 0 and var past && past < made.Symbols[from.Number].Bytes
        ? from.At((int)(from.Past + by)) : null;

    Address At(Value address) => addresses.TryGetValue(address.Name, out var p) ? p : new(One(address), null, 1, 0);

    /// <summary>An address, as the operand of what reads and writes there; in a register too where anything wants it as a value.</summary>
    void Reach(Value result, Address p) {
        addresses.Remove(result.Name);  // what follows an if is selected for each arm, and the other's address is not this one's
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
        if (Moved(p.From, past) is null && (p.From.IsSymbol && p.Index is null || p.From.IsBuffer && past is < -(1 << 30) or > 1 << 30)) {
            // To the processor each is a place and a displacement already, so a far step from one would be two in one field: it starts from a register.
            var held = Operand.Reg(made.New(Kind.Ptr));
            Add(new Operation(Code.Address, [held.Register], [Operand.Memory(1, null, 1, 0), p.From]));
            p = p with { From = held };
        }
        if (Moved(p.From, past) is { } near) {
            (p, past) = (p with { From = near }, 0);
        } else if (past is < int.MinValue or > int.MaxValue) {
            // A later word of a vector or a pair may be past 2^31 even without p.Past.
            // Leave one displacement for this instruction and form the rest in a register.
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

    // For positive r, a rounded length is below r iff n < (r - 1/2)²,
    // i.e. n <= r(r-1) in whole steps. Holding at MAX preserves this test.
    bool RootComparison(Compare c) {
        var (op, radius) = (c.Op, c.B);
        if (!squares.TryGetValue(c.A.Name, out var n)) {
            if (!squares.TryGetValue(c.B.Name, out n)) return false;
            (op, radius) = (Mirrored(op), c.A);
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
        statement = instr.Mark.At > 0 ? instr.Mark.At : statement;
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
            case Prove p:
                ranges[p.Result.Name] = new(p.Low, p.High);
                values[p.Result.Name] = Of(p.A);
                break;
            case Binary { Op: Arith.Div or Arith.Rem, Result.Type.IsInt: true } b:
                values[b.Result.Name] = Divide(b);
                break;
            case Binary { Op: Arith.Min or Arith.Max, Result.Type.IsVector: false } b when Wide(b.Result.Type.Kind) && Bound(b.A) is { Low.Sign: >= 0 } p && Bound(b.B) is { Low.Sign: >= 0 } q && p.High <= ulong.MaxValue && q.High <= ulong.MaxValue:
                // Of two numbers that each fit a word, as words.
                values[b.Result.Name] = [wide.Word(b.Op, Kind.U64, Of(b.A)[0], Of(b.B)[0]), Operand.Const(0)];
                break;
            case Binary { Op: Arith.Add or Arith.Sub, Result.Type: { Kind: Kind.I128, IsVector: false } } b when Bound(b.Result).Within(SignedWord):
                values[b.Result.Name] = wide.Extended(wide.Word(b.Op, Kind.I64, Of(b.A)[0], Of(b.B)[0]));
                break;
            case Binary b when cuts.ContainsKey(b.Result.Name):
                break;  // its conversion shifts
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
                var (uses, cmp, kind) = Compared(c);
                Add(new Operation(Code.Compare, [Define(c.Result)[0].Register], uses) { Cmp = cmp, Kind = kind });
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
                    at = wide.Word(Arith.Shl, Kind.U64, at, Operand.Const(1));  // an address scales by 8 at most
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
            made.Symbols.Add((symbol, symbol.Kind switch { SymbolKind.Cell => 64, SymbolKind.Table => module.Tables.First(t => t.Name == symbol.Name) is var t ? t.Values.Count * t.Element.Kind.Size : 0, _ => 1 }));
        }
        return Operand.Of(at);
    }

    internal static bool Signed(Kind k) => k.IsSigned || k.IsFixed || k == Kind.Snorm16;

    /// <summary>A widening keeps its register, and so does a number that the other type has too: every value is already extended to 64 bits.</summary>
    void Conversion(Conversion c) {
        var (from, to, x) = (c.A.Type.Kind, c.Result.Type.Kind, Of(c.A));
        var same = c.Op == ConvertOp.Raw && (to != Kind.Fixed64 || Bound(c.A).Low > long.MinValue) || c.Op == ConvertOp.Convert && ((c.A.Type.IsInt && c.Result.Type.IsInt) || (from, to) is (Kind.Fixed32, Kind.Fixed64) or (Kind.Ptr, Kind.U64) or (Kind.U64, Kind.Ptr))
            || c.Op == ConvertOp.Wrap && c is { A.Type.IsInt: true, Result.Type: { IsInt: true, IsVector: false } }
                && (to.Size == 8 || RangeOf(c.A).Within(Range.Of(c.Result.Type)));
        if (same) {
            values[c.Result.Name] = x;
            return;
        }
        var d = Define(c.Result);
        // A fixed64 that a unit64 holds, or a number that the half may be added to before it is cut.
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

    /// <summary>The arms that end the program, which stand after the function, so that what goes on jumps over nothing.</summary>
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
        Branch(i.Cond, false, otherwise, i.Answers == Answers.Guessed);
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
        var inits = l.Inits.SelectMany(Of).ToList();
        // A value the loop steps by a constant from a constant counts the turns itself, and the count is it.
        var ends = l.Ends && !counted;
        var (stepped, last) = counted || once || ends ? default : Counted(l);
        var own = counted || !once && !ends && stepped is null;
        Moves([.. own ? [counter] : Array.Empty<Operand>(), .. carried], [.. own ? [Operand.Const(counted ? 0 : (ulong)l.Bound)] : Array.Empty<Operand>(), .. inits]);
        var (head, turn, end) = (Label(), Label(), Label());
        var results = l.Results.SelectMany(Define).ToList();
        var leaving = new Queue<Action>();
        var turns = new List<(int At, List<Operand> Given)>();
        if (!once) {
            Add(new Operation(Code.Label, [], []) { Number = head, Loops = !Rewrite.All(l.Body).Any(i => i is Loop), Turns = l.Bound == 0 ? ulong.MaxValue : (ulong)l.Bound });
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
        // What begins as a constant and is that again on every way round is not carried: it is the constant, here and after.
        var moving = Enumerable.Range(0, carried.Count).Where(k => !inits[k].IsConstant || turns.Exists(t => t.Given[k] != inits[k])).ToList();
        foreach (var (at, given) in turns) {
            var moved = moving.Where(k => carried[k] != given[k]).ToList();
            made.Operations[at] = new Operation(Code.Moves, [.. moved.Select(k => carried[k].Register)], [.. moved.Select(k => given[k])]);
        }
        if (!once && !ends) {
            Mark(turn);
            if (stepped is not null) {
                Add(new Operation(Code.JumpUnless, [], [One(stepped), Operand.Const(last)]) { Cmp = Cmp.Eq, Kind = stepped.Type.Kind, Number = head });
            } else {
                Add(new Operation(Code.Turn, [counter.Register], counted ? [counter, Operand.Const((ulong)l.Bound)] : [counter]) { Number = head });
            }
            // What the last turn gave is in the registers it was carried in; what left before that brings its own.
            Moves(results, carried.Select((c, k) => moving.Contains(k) ? c : inits[k]));
            if (leaving.Count > 0) {
                Jump(end);
            }
        }
        while (leaving.TryDequeue(out var leave)) {
            leave();
        }
        Mark(end);
    }

    /// <summary>
    /// A value the loop carries whose next is its own sum with a constant, from a constant, and what it is after the last turn: it is that
    /// after no other, since the sum was proved not to wrap (linear function test replacement, Cocke and Kennedy 1977).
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

    /// <summary>What the numbers known on one way through a region decide: whether the loop goes on, or null where they do not.</summary>
    delegate bool? Outcome(Func<Value, BigInteger[]?> known);

    Outcome Deciding(Value? goesOn) => known => goesOn is not null && known(goesOn) is [var truth] ? truth != 0 : null;

    /// <summary>The <c>if</c> a region ends with, but for a few expressions, and where it stands.</summary>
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

    /// <summary>The outcome after one arm of the <c>if</c> a region ends with: its results are the arm's values, and what follows is computed from them.</summary>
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

    /// <summary>The outcome on each way through a region.</summary>
    IEnumerable<bool?> Outcomes(Region r, Outcome outcome) => Last(r) is var (at, x)
        ? Outcomes(x.Then, After(r, at, x, x.Then, outcome)).Concat(Outcomes(x.Else!, After(r, at, x, x.Else!, outcome))) : [outcome(v => constants.GetValueOrDefault(v.Name))];

    /// <summary>The <c>if</c> whose arms each end the region themselves: some way through them is decided, or they give the very answer.</summary>
    (int At, If If)? Split(Region r, Value? goesOn, Outcome outcome) =>
        goesOn is not null && Last(r) is var (at, x) && Outcomes(r, outcome).ToList() is { Count: <= 8 } all && (all.Exists(o => o is not null) || x.Results.Contains(goesOn)) ? (at, x) : null;

    /// <summary>The value of an arm that stands for the answer, where the <c>if</c> gives it as it is.</summary>
    static Value? Answer(If x, Region arm, Value? goesOn) => x.Results.Zip(arm.Body[^1].Uses).Where(p => p.First == goesOn).Select(p => p.Second).FirstOrDefault();

    /// <summary>Marks the conditions each arm of a loop's end gives as the answer: none is made a value.</summary>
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

    /// <summary>What a condition is, where the operands it is made of are constants, or null.</summary>
    bool? Known(Value condition) {
        switch (deferred.GetValueOrDefault(condition.Name)) {
            case Compare c when c.A.Type.Kind != Kind.Float32 && !tested.ContainsKey(c.Result.Name) && Of(c.A) is [{ IsConstant: true } x] && Of(c.B) is [{ IsConstant: true } y]: {
                var order = Signed(c.A.Type.Kind) ? ((long)x.Constant).CompareTo((long)y.Constant) : x.Constant.CompareTo(y.Constant);
                return c.Op switch { Cmp.Eq => order == 0, Cmp.Ne => order != 0, Cmp.Lt => order < 0, Cmp.Le => order <= 0, Cmp.Gt => order > 0, _ => order >= 0 };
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
    /// Selects a loop's body, or an arm it ends with, and then what its end means. Where the body ends with an <c>if</c> whose arms decide
    /// whether the loop goes on (<paramref name="goesOn"/>), each arm has its own end: the one that leaves jumps out, and no number says so
    /// to a test at the bottom. An arm that always leaves stands after the loop, so that what stays runs straight through.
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
        // One arm, then what stands between it and the end, with the arm's own values for the results.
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
        Branch(x.Cond, turned, away, x.Answers == Answers.Guessed);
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
