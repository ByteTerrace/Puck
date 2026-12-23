using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Identifies what a variable represents inside checked code; each maps to a set of PIR values at run time.</summary>
public enum VariableKind {
    Local, Parameter, State, Old, Input, Number,
    /// <summary>Value held at a memory location (<see cref="MemoryRead.Holds"/>) or in a snapshot (<see cref="Sampled.Holds"/>).</summary>
    Place,
}

public sealed class Variable(string name, Ty type, VariableKind kind, Span span, int index = 0) {
    public string Name { get; } = name;
    public Ty Type { get; } = type;
    public VariableKind Kind { get; } = kind;
    public Span Span { get; } = span;
    /// <summary>Zero-based index of the field, input, or parameter in its declaration list.</summary>
    public int Index { get; } = index;
    /// <summary>Gets whether statements after the declaration may reassign this variable.</summary>
    public bool Mutable { get; init; }
    /// <summary>Owner input for another instance’s state field, or the original number input when sampled by a shader.</summary>
    public Variable? Of { get; init; }
    public override string ToString() => Name;
}

/// <summary>
/// A slice of a variable covering <paramref name="Count"/> leaves starting at <paramref name="Leaf"/>, or one lane of a vector leaf.
/// </summary>
public readonly record struct Place(Variable Root, int Leaf, int Count, int Lane, Ty Type);

// ---- typed expressions with inferred range bounds

public abstract record Expr(Ty Type) {
    internal Formula? Exact { get; init; }
    internal Span? LongNumber { get; init; }
    public Range Range { get; init; } = Type.Domain;
    /// <summary>
    /// Gets whether this expression can be evaluated speculatively before its control-flow point.
    /// </summary>
    /// <remarks>
    /// Do not speculate loads, effects, or guarded operations. Even saturating operations can carry operand
    /// bounds valid only under the guard (<c>spec/pir.md §3.3</c>). Plain integer overflow is undefined (<c>spec/arithmetic.md §3</c>).
    /// </remarks>
    public virtual bool Eager => true;
}

/// <summary>A constant value stored as one <see cref="UInt128"/> bit pattern per lane, or as the <see cref="Literals.Words"/> of a long number.</summary>
public sealed record Literal(Ty Type, Seq<UInt128> Lanes) : Expr(Type) {
    /// <summary>The number of each lane.</summary>
    public IEnumerable<BigInteger> Numbers => Literals.Numbers(Type.Held!, Lanes);
}
public sealed record Read(Place Place) : Expr(Place.Type) {
    /// <summary>Source span of the identifier for reference tracking.</summary>
    public Span? At { get; init; }
}
/// <summary>Address of an enum variant's struct payload or of a member of a population, invalidated when another variant may be written or a member removed.</summary>
/// <remarks>Not eager: what is worked out after it can end it, so it is taken in its turn.</remarks>
public sealed record HeldPlace(Ty To, Expr Address, Ty Of, string Text, Span Span) : Expr(To) { public override bool Eager => false; }
/// <summary>Base address of an in-place state field in a tick block or either side of a migration.</summary>
public sealed record StateAddress(Variable Field) : Expr(Ty.Ptr);
/// <summary>Represents <c>&amp;state</c> passed from a tick to a helper function; scalar fields are spilled before the call and reloaded afterward.</summary>
public sealed record OwnState(Ty Type) : Expr(Type) { public override bool Eager => false; }
/// <summary>Draws the word at <paramref name="Index"/> from <paramref name="Source"/> (<c>spec/arithmetic.md §4</c>): a <c>u32</c> index, or a <c>u64</c> index for a timeless source.</summary>
public sealed record Draw(SourceSymbol Source, Expr Index, Span Span) : Expr(Ty.U32) { public override bool Eager => false; }
public sealed record Operate(Ty Type, Arith Op, Mode Mode, Expr A, Expr B) : Expr(Type) {
    public override bool Eager => A.Eager && B.Eager && Op is not (Arith.Div or Arith.Rem)
        && !(Type.Pir is { IsFixed: true } && Op is Arith.Add or Arith.Sub or Arith.Mul)
        && !(Type.Pir is { IsInt: true } && (Mode != Mode.Wrap && Op is Arith.Add or Arith.Sub or Arith.Mul || Op == Arith.Shl || Op == Arith.Shr && B is not Literal));  // A checked literal shift count stays in range even outside a guard.
}
public sealed record Apply(Ty Type, UnaryOp Op, Expr A) : Expr(Type) { public override bool Eager => A.Eager && Op != UnaryOp.Sqrt && !(Op == UnaryOp.Abs && Type.Pir is { IsInt: true }); }
public sealed record Comparison(Cmp Op, Expr A, Expr B) : Expr(Ty.Bool) { public override bool Eager => A.Eager && B.Eager; }
/// <summary>Compares vectors across all lanes (<paramref name="All"/> = true) or any lane. <paramref name="Each"/> joins the per-lane comparisons.</summary>
public sealed record Lanewise(bool All, Cmp Op, Expr A, Expr B, Expr Each) : Expr(Ty.Bool) { public override bool Eager => Each.Eager; }
/// <summary>Short-circuit <c>and</c> or <c>or</c>. Lowering may evaluate a safe right operand eagerly.</summary>
public sealed record Logic(bool And, Expr A, Expr B) : Expr(Ty.Bool) { public override bool Eager => A.Eager && B.Eager; }
public sealed record Choose(Ty Type, Expr Condition, Expr A, Expr B) : Expr(Type) { public override bool Eager => Condition.Eager && A.Eager && B.Eager; }
public sealed record Limit(Ty Type, Expr X, Expr Low, Expr High) : Expr(Type) { public override bool Eager => X.Eager && Low is Literal && High is Literal; }
public sealed record Cast(Ty Type, ConvertOp Op, Expr A) : Expr(Type) {
    public Mode ResultMode { get; init; }
    public override bool Eager => A.Eager && Op is not (ConvertOp.Round or ConvertOp.Floor) && !(Type.Pir?.Kind == Kind.Unit64 && A.Type.Pir?.Kind == Kind.Fixed64); }
/// <summary>Constructs a vector from scalar/vector parts or a struct from its members in declaration order.</summary>
public sealed record Build(Ty Type, Seq<Expr> Parts) : Expr(Type) { public override bool Eager => Parts.All(p => p.Eager); }
/// <summary>Constructs an enum value from a variant tag and optional payload (zero-filled when absent).</summary>
public sealed record Filled(Ty.Enum Enum, Ty.Value Name, Expr? Holds) : Expr(Enum) { public override bool Eager => Holds?.Eager ?? true; }
/// <summary>Extracts a variant payload from an enum value, or its tag number when <paramref name="Name"/> is null.</summary>
public sealed record Taken(Ty Type, Expr From, Ty.Value? Name) : Expr(Type) { public override bool Eager => From.Eager; }
/// <summary>Extracts leaves or a single lane from a non-variable expression.</summary>
public sealed record Pick(Ty Type, Expr From, int Leaf, int Count, int Lane) : Expr(Type) { public override bool Eager => From.Eager; }
public sealed record TableRead(Ty Type, string Table, Expr At) : Expr(Type) { public override bool Eager => false; }
/// <summary>
/// Reads memory at <paramref name="At"/> (for example, <c>load(u32, p)</c> or <c>w.seats[i].score</c>).
/// Assignments, <c>&amp;</c>, and <c>address</c> operate on the location itself.
/// </summary>
public sealed record MemoryRead(Ty Type, Expr At) : Expr(Type) { public override bool Eager => false;
    /// <summary>Gets whether the access path is read-only and cannot be assigned.</summary>
    public bool Only { get; init; }
    /// <summary>Gets whether the access goes through a view and therefore needs no raw memory effect.</summary>
    public bool Viewed { get; init; }
    /// <summary>Value-numbering symbol for this location when no external code can mutate it; matching symbols share values.</summary>
    public Variable? Holds { get; init; }
    /// <summary>The population in whose member this lies: a reference to it ends when a member is removed (<see cref="HeldPlaces"/>).</summary>
    public Ty.Population? Of { get; init; }
}
/// <summary>Attaches proofs of <c>A + Plus &lt;= B</c> to an address. Only proof checking (<see cref="Lowering.Believed"/>) emits tests.</summary>
public sealed record Vouched(Expr At, Seq<(Expr A, System.Numerics.BigInteger Plus, Expr B)> Facts) : Expr(At.Type) { public override bool Eager => At.Eager; }
/// <summary>Executes <paramref name="First"/> before evaluating <paramref name="Then"/> so repeated subexpressions run once.</summary>
public sealed record Sequence(Seq<Statement> First, Expr Then) : Expr(Then.Type) { public override bool Eager => false; }
/// <summary>Reinterprets bits between compatible representations (for example, reference or host to address, or enum to integer).</summary>
public sealed record Retyped(Ty Type, Expr A) : Expr(Type) { public override bool Eager => A.Eager; }
/// <summary>Holds the limbs of an integer formula wider than 128 bits, low word first, cached in a local so it evaluates once.</summary>
public sealed record Limbs(Expr Of) : Expr(Ty.Limbs) { public override bool Eager => Of.Eager; }
/// <summary>Atomic read-modify-write operation (<c>atomic_exchange</c>, <c>add</c>, or <c>atomic_compare_exchange</c>).</summary>
public sealed record AtomicUpdate(Ty Type, AtomicOp Op, Expr At, Expr? Expected, Expr Operand) : Expr(Type) { public override bool Eager => false; }
/// <summary>Computes byte address <c>From + By * Stride</c>.</summary>
public sealed record Advance(Expr From, Expr By, int Stride = 1) : Expr(Ty.Ptr) {
    public override bool Eager => From.Eager && By.Eager;
    /// <summary>Gets the type whose size this step takes from what is left open: an element, or with <see cref="Member"/> the struct that it goes into.</summary>
    public Ty? Over { get; init; }
    /// <summary>Gets the member of <see cref="Over"/> that it goes to, or -1 for a step over elements.</summary>
    public int Member { get; init; } = -1;
}
public sealed record SymbolAddress(string Symbol) : Expr(Ty.Ptr);
/// <param name="Used">The bytes in use, at most <paramref name="Bytes"/> and the only ones cleared; null for all.</param>
public sealed record Buffer(int Bytes, Expr? Used = null) : Expr(Ty.Ptr) { public override bool Eager => false; }
/// <summary>Full-width product of two integers (or carryless product when <paramref name="Carryless"/> is true).</summary>
public sealed record WideProduct(Ty Type, Expr A, Expr B, bool Carryless = false) : Expr(Type) { public override bool Eager => A.Eager && B.Eager; }
/// <summary>Executes <c>deposit(bits, mask)</c> or <c>extract(bits, mask)</c> on a <c>u32</c> or <c>u64</c> value (PIR <c>bits.deposit</c>, <c>bits.extract</c>).</summary>
public sealed record DepositStep(Ty Type, Expr Bits, Expr Mask, bool Extracts) : Expr(Type) { public override bool Eager => Bits.Eager && Mask.Eager; }
/// <summary>The hash of a value, from a seed if one is given: equal values have equal hashes (<see cref="Hashing"/>).</summary>
public sealed record Hashed(Expr A, Expr? Seed) : Expr(Ty.U64) { public override bool Eager => A.Eager && Seed is null or { Eager: true }; }
/// <summary>Extends a CRC-32C checksum with an 8-byte word.</summary>
public sealed record ChecksumStep(Expr State, Expr Word) : Expr(Ty.U32) { public override bool Eager => State.Eager && Word.Eager; }
/// <summary>Hardware SHA-256 instruction step; restricted to node code because support varies by CPU.</summary>
public sealed record ShaStep(Sha256Op Op, Seq<Expr> Words) : Expr(Ty.Words) { public override bool Eager => false; }
public sealed record ProcessorQuery(Expr Leaf, Expr Subleaf) : Expr(Ty.Words) { public override bool Eager => false; }
/// <summary>Reads <c>XCR0</c>; valid only after confirming <c>OSXSAVE</c> support.</summary>
public sealed record ReadXcr0() : Expr(Ty.U64) { public override bool Eager => false; }
/// <summary>64-bit add-with-carry (<c>a + b + in</c>) or subtract-with-borrow (<c>a - b - in</c>), returning the result and flag struct.</summary>
public sealed record CarryStep(bool Borrow, Expr A, Expr B, Expr In) : Expr(Borrow ? Ty.SubBorrow : Ty.AddCarry) { public override bool Eager => A.Eager && B.Eager && In.Eager; }
/// <summary>Returns <c>x = float32(wrap(i - 1)) / 2</c>. The y coordinate is 0.5 for index 1 and -0.5 otherwise.</summary>
public sealed record Corner(Expr At) : Expr(new Ty.Plain(PType.Vec(Kind.Float32, 2))) { public override bool Eager => At.Eager; }
/// <summary>Returns the target render size in pixels as <c>(width, height)</c>.</summary>
public sealed record ScreenSize() : Expr(new Ty.Plain(PType.Vec(Kind.Float32, 2))) { public override bool Eager => false; }
/// <summary>Selects which tick snapshot a shader reads: interpolated between the last two ticks, the current tick, or the previous tick.</summary>
public enum Moment { Between, Now, Before, Latest }
/// <summary>
/// A state field or element sampled inside a shader at byte offset <c>Field + Offset + sum(Index * Stride)</c>.
/// </summary>
/// <remarks>
/// <paramref name="Stored"/> is the state representation; <paramref name="Type"/> is the extracted shader type.
/// By default, fixed-point fields interpolate between ticks and other fields use the latest tick. <c>Now</c> and <c>Before</c> select a single tick.
/// </remarks>
public sealed record Sampled(Variable Field, int Offset, Seq<(Expr Index, int Stride)> Indices, PType Stored, Ty Type, Span Span) : Expr(Type) {
    /// <summary>Location of a sampled enum whose tag is read first and whose payload a match arm can access.</summary>
    public ShownPlace? Place { get; init; }
    /// <summary>Subtracted sampled value computed in exact integers before float conversion, or null.</summary>
    public Sampled? Less { get; init; }
    public Moment At { get; init; }
    /// <summary>The name of this value in range proofs, for a number read with <c>latest</c>: the snapshot does not change while a shader runs.</summary>
    public Variable? Holds { get; init; }
    /// <summary>Where a value read with <c>latest</c> is stored, so that a proof can name one lane of a vector.</summary>
    public ShownPlace? Source { get; init; }
    public override bool Eager => false;
}

/// <summary>A proved read from one earlier kernel in this module instance.</summary>
public sealed record ElementRead(PassSymbol Source, Expr Index, Ty Type) : Expr(Type) {
    public override bool Eager => false;
}
/// <summary>Describes a state field, enum payload, or constant accessed by a shader.</summary>
public sealed record ShownPlace(Variable Field, int Offset, Seq<(Expr Index, int Stride)> Indices, Ty Type, Moment At) {
    /// <summary>Null for state, empty for a number input, otherwise one row per constant or table element. <c>Offset</c> counts lanes within a row.</summary>
    public UInt128[][]? Rows { get; init; }
    /// <summary>World-supplied constant parameter, if applicable.</summary>
    public Variable? Number { get; init; }
    /// <summary>The struct that this is a member of, or a lane of a member of, and the index of the member.</summary>
    public (ShownPlace Struct, int Member)? MemberOf { get; init; }
    /// <summary>The population that this is a member of, as long as nothing has asked whether it lives. Its place is the last index.</summary>
    public ShownPlace? Home { get; init; }
    /// <summary>Whether a member of a population is the one that stood here a tick before. Else nothing lies between the two ticks.</summary>
    public Expr? Stayed { get; init; }
}
/// <summary>Placeholder for a sampled struct whose members are read individually when accessed.</summary>
public sealed record ShownStruct(ShownPlace Place) : Expr(Place.Type is Ty.Record r ? new Ty.Record(r.Name, [], r.Home) : new Ty.Record($"{Place.Type}", [], "")) { public override bool Eager => false; }
/// <summary>Shader floating-point intrinsic identified by its source name.</summary>
public sealed record Shading(Ty Type, string Name, Seq<Expr> Args) : Expr(Type) { public override bool Eager => Args.All(a => a.Eager); }
/// <summary>Whether the limits of <paramref name="Of"/> allow one more call, which it then counts. Always true outside the cycle of calls on which that function lies.</summary>
public sealed record Allowed(FunctionSymbol Of) : Expr(Ty.Bool) { public override bool Eager => false; }
public sealed record Invoke(Callee Callee, Seq<Expr> Args) : Expr(Callee.Result) {
    /// <summary>Gets whether <see cref="Compiler.Allowed"/> was asked before, for the <c>else</c> of the call. Otherwise a call past a limit is a fault.</summary>
    public bool Allowed { get; init; }
    /// <summary>Element type written through a raw pointer parameter when no argument type specifies it.</summary>
    public Ty? Writes { get; init; }
    public override bool Eager => false;
}

/// <summary>
/// What a call gives for a parameter of type <c>fn(...)</c>: a block, with a variable for each of the behaviour's parameters, or the behaviour
/// <paramref name="On"/> that the caller was given itself. The block reads and writes the variables around it.
/// </summary>
public sealed record Handed(Ty.Behaviour As, Seq<Variable> Takes, Seq<Statement> Body, Variable? On = null) : Expr(As) {
    /// <summary>The variables around the block that can hold a view.</summary>
    public Seq<Variable> Around { get; init; } = [];
    public override bool Eager => false;
}

/// <summary>Target of a function call.</summary>
public abstract record Callee(Ty Result) {
    /// <param name="With">The types that the call gives for those that the function leaves open, or null.</param>
    public sealed record Local(FunctionSymbol Function, Seq<Ty>? With = null) : Callee(Gives(Function.Result, With));
    public sealed record Outside(ExternalSymbol External, Seq<Ty>? With = null) : Callee(Gives(External.Result, With));
    /// <summary>What a version gives. A function gives `T?` as a value and a `bool`, also where the value is a view, whose optional form is a length that no view has.</summary>
    static Ty Gives(Ty result, Seq<Ty>? with) => with is null ? result : result.Closed(with) is var made && result is Ty.Maybe { Of: Ty.Open } && made is Ty.Maybe { Of: Ty.View } view ? new Ty.Record(Apart, [("value", view.Of), ("is", Ty.Bool)]) : made;
    /// <summary>The name of the struct for an optional view that a version gives. No source can write it.</summary>
    internal const string Apart = "T?";
    /// <summary>What the caller itself was given for <paramref name="Parameter"/>.</summary>
    public sealed record Given(Variable Parameter) : Callee(((Ty.Behaviour)Parameter.Type).Gives);
    /// <summary>Entry in <c>HostTable</c>, loaded through the table pointer in the first argument.</summary>
    public sealed record HostEntry(int Index, Ty Result) : Callee(Result);
    /// <summary>Foreign function declared without a library; its code pointer is the first argument.</summary>
    public sealed record Pointer(ExternalSymbol External) : Callee(External.Result);
}

// ---- statements

public abstract record Statement {
    /// <summary>Source start offset, or 0 for compiler-synthesized statements.</summary>
    public int Start { get; set; }
}
/// <summary>Declares an uninitialized <c>var</c> (zero-filled; definite assignment prevents reading before write).</summary>
public sealed record Declare(Variable Variable) : Statement;
public sealed record Store(Place Place, Expr Value) : Statement;
public sealed record Branch(Expr Condition, Seq<Statement> Then, Seq<Statement> Else) : Statement {
    /// <summary>Whether only a script that runs comes here, and whether a script comes here from a <c>wait</c>, before which nothing of its source has run.</summary>
    public bool Guards { get; init; }
    public bool Resumes { get; init; }
    /// <summary>The author's test in a wait, distinct from the dispatch to that wait.</summary>
    public bool ChecksWait { get; init; }
    /// <summary>Gets whether the branch condition depends on program data and may mispredict; bounds checks and optional checks are treated as predictable.</summary>
    public bool Guessed { get; init; }
    /// <summary>
    /// Returns whether a condition is hard to predict (an ordering or single-bit test). Equality of two numbers
    /// and comparisons of loop counters (<paramref name="turning"/>) with constants count as predictable.
    /// </summary>
    public static bool ByData(Expr condition, Func<Variable, bool>? turning = null) => condition switch {
        Comparison c when turning is not null && Steady(c.A, turning) && Steady(c.B, turning) => false,
        Comparison { Op: Cmp.Eq or Cmp.Ne } c => c.A is Operate { Op: Arith.And or Arith.Rem } || c.B is Operate { Op: Arith.And or Arith.Rem },
        Logic l => ByData(l.A, turning) || ByData(l.B, turning),
        Lanewise l => ByData(l.Each, turning),
        Apply { Op: UnaryOp.Not } n => ByData(n.A, turning),
        _ => true,
    };

    /// <summary>Returns whether <paramref name="e"/> is a constant, a loop counter, or a sum or difference of those.</summary>
    static bool Steady(Expr e, Func<Variable, bool> turning) => e.Range.Low == e.Range.High || e switch {
        Read { Place.Root: var v } => turning(v),
        Cast { Op: ConvertOp.Convert } c => Steady(c.A, turning),
        Operate { Op: Arith.Add or Arith.Sub } o => Steady(o.A, turning) && Steady(o.B, turning),
        _ => false,
    };
}
/// <summary>Counts from <c>First</c> to <c>Last</c> (exclusive unless <c>Inclusive</c>). The iteration limit is proved or checked before entry.</summary>
public sealed record Count(Variable Counter, Expr First, Expr Last, long Bound, Seq<Statement> Body, bool Inclusive = false) : Statement;
/// <summary>Conditional loop. A source <c>while</c> reserves one extra iteration in <c>Bound</c> to detect exceeding its limit. Zero means unbounded.</summary>
public sealed record Repeat(Expr Condition, long Bound, Seq<Statement> Body) : Statement {
    /// <summary>Gets whether each turn holds a <c>wait</c>, so that no statement of the body runs twice in one tick.</summary>
    public bool Waits { get; init; }
}
public sealed record Leave(Expr? Value) : Statement {
    /// <summary>Gets whether a fragment shader exits via <c>discard</c> without writing color.</summary>
    public bool Discards { get; init; }
}
/// <summary>Aborts execution with the fault message located at <paramref name="At"/>.</summary>
public sealed record Fault(Expr At) : Statement;
public sealed record Break : Statement;
public sealed record Continue : Statement;
/// <summary>Evaluates a call or atomic update for its side effects.</summary>
public sealed record Do(Expr Call) : Statement {
    /// <summary>Type overwritten word-by-word by a memory copy.</summary>
    public Ty? Overwrites { get; init; }
}
public sealed record MemoryWrite(Ty Type, Expr At, Expr Value) : Statement {
    /// <summary>Value-numbering symbol representing the newly written value.</summary>
    public Variable? Holds { get; init; }
}

// ---- module symbols

/// <summary>Byte offsets in the example runner’s buffer. Each line records its 1-based relative number before execution, and failed equalities can record two 128-bit operands.</summary>
public static class ExampleReport {
    public const int Line = 0, Type = 4, Left = 32, Right = 64, Lets = 128;
    /// <summary>Slot size in bytes, slot count for captured bindings and loop counters, and total report size in bytes.</summary>
    public const int Let = 64, MostLets = 7, Size = Lets + Let * MostLets;
}

/// <summary>A name in a <see cref="Fact"/>: parameter <paramref name="Of"/>, or the result as −1, which of its leaves, such as the length of a view, and which lane of a vector. A fixed-point number counts its steps.</summary>
public readonly record struct FactName(int Of, int Leaf, long Times, int Lane = -1);

/// <summary>What a function says of its parameters and its result beside each other: the names, each times a number, and <paramref name="Plus"/> add up to at most 0.</summary>
/// <param name="Said">The comparison as it is written, for messages.</param>
public sealed record Fact(Seq<FactName> Names, System.Numerics.BigInteger Plus, string Said) {
    public bool OfResult => Names.Any(n => n.Of < 0);
    /// <summary>Whether it is so of these numbers, where a fixed-point one is given as its steps.</summary>
    public bool Holds(Func<FactName, System.Numerics.BigInteger> of) => Names.Aggregate(Plus, (sum, n) => sum + n.Times * of(n)) <= 0;
}

/// <summary>What a function's header says of its calls of itself (<c>spec/lang.md §4</c>).</summary>
/// <param name="Names">The parameters of a depth that is a formula, each times a number. Empty for a depth that is a number.</param>
/// <param name="Plus">What is added to those, or the number itself.</param>
/// <param name="Most">The most that the depth can be.</param>
/// <param name="Bound">The most calls in all, or 0 where the header leaves that out.</param>
/// <param name="Said">The depth as it is written.</param>
public sealed record Limits(Seq<FactName> Names, System.Numerics.BigInteger Plus, uint Most, uint Bound, string Said) {
    /// <summary>Gets whether the calls are counted while the code runs, so that one of them can be refused.</summary>
    public bool Counts => Names.Count == 0 || Bound > 0;
    /// <summary>Gets whether the depth is a number and not a formula that each call makes smaller.</summary>
    public bool CountsDepth => Names.Count == 0;
}

/// <summary>A call in a body, and why it would be refused if the callee can call the caller. Only the bodies of all functions together tell that.</summary>
public readonly record struct CallSite(FunctionSymbol Callee, Span Span) {
    /// <summary>The types that the call gives for those that the callee leaves open, or null.</summary>
    public Seq<Ty>? With { get; init; }
    /// <summary>Gets why the depth of the callee is not proved to be smaller here, or null.</summary>
    public Message? NotSmaller { get; init; }
    /// <summary>Gets why no function can call itself in this way, or null.</summary>
    public Message? Refused { get; init; }
    /// <summary>Gets whether a call past a limit of the callee is a fault, because the call has no <c>else</c>.</summary>
    public bool Faults { get; init; }
    public static implicit operator CallSite((FunctionSymbol Callee, Span Span) site) => new(site.Callee, site.Span);
}

/// <summary>Functions that can call each other again before the first call returns, and the limits that they share.</summary>
/// <param name="Functions">Their names.</param>
/// <param name="Depth">The most calls open at once of the functions that count theirs, or 0 if none does.</param>
/// <param name="Bound">The most calls in all of the functions that state it, or 0 if none does.</param>
/// <param name="Calls">The most calls of all of them, from one call from outside.</param>
public sealed record Cycle(IReadOnlySet<string> Functions, uint Depth, uint Bound, ulong Calls) {
    /// <summary>Suffix of the function that the others of its cycle call. The one without it is called from outside, and begins the counts.</summary>
    public const string Suffix = FunctionSymbol.Made + "recursive";
    /// <summary>Gets for each function that counts its calls the names of the tables with the texts of the faults past its depth and past its bound.</summary>
    public required IReadOnlyDictionary<string, (string Depth, string Bound)> Faults { get; init; }
    public bool Counts => Depth > 0 || Bound > 0;
    /// <summary>Returns the name of the function in the source from the name of either of the two that it becomes.</summary>
    public static string Written(string name) => name.EndsWith(Suffix, StringComparison.Ordinal) ? name[..^Suffix.Length] : name;
}

public sealed class FunctionSymbol(string name, Syntax syntax) {
    /// <summary>Suffix appended to a function's <c>float32</c> overload compiled for shaders (<c>spec/lang.md §4</c>).</summary>
    public const string Float = Made + "float";
    /// <summary>Separator used in compiler-generated symbol names (float overloads, examples, table columns) so they cannot collide with source identifiers.</summary>
    public const string Made = "'";
    public string Name { get; } = name;
    public Syntax Syntax { get; } = syntax;
    public List<Variable> Parameters { get; } = [];
    public Ty Result { get; set; } = Ty.None;
    /// <summary>Index of the <c>asker</c> parameter, which lets other worlds ask for this function, or null.</summary>
    public int? Asker { get; set; }
    /// <summary>Suffixes of the entry that runs an askable function on a question, and of the function that asks.</summary>
    public const string Asked = Made + "asked", Ask = Made + "ask";
    /// <summary>What it says of its parameters and its result, from its <c>where</c> and from a result that ends at a name.</summary>
    public Seq<Fact> Facts { get; set; } = Seq<Fact>.Empty;
    /// <summary>The limits of its calls of itself that its header states, or null.</summary>
    public Limits? Limits { get; set; }
    /// <summary>The cycle of calls on which it lies, once all bodies are checked, or null.</summary>
    public Cycle? Cycle { get; set; }
    /// <summary>For a function on a cycle that states a depth, the most open calls of it and the others that add up with its own.</summary>
    public uint Depth { get; set; }
    /// <summary>Parameter names in declaration order for named calls, or null for <c>positional</c> functions.</summary>
    public Seq<string>? Names => Syntax.Positional ? (Seq<string>?)null : Parameters.Select(p => p.Name).ToArray();
    public bool Exported { get; init; }
    /// <summary>Generic declaration and chosen type specialization, if instantiated from a generic function.</summary>
    public GenericSymbol? Of { get; init; }
    public Chosen? Chosen { get; init; }
    /// <summary>The types that the function leaves open with <c>where T in any</c>. Its calls say them, and versions are made after linking (<see cref="Pir.Versions"/>).</summary>
    public Seq<Ty.Open> Any { get; init; } = Seq<Ty.Open>.Empty;
    /// <summary>Which of <see cref="Any"/> its code compares or hashes, also in what it calls, by <see cref="Ty.Open.At"/>. Known once all bodies are checked.</summary>
    public HashSet<int> Compared { get; } = [];
    /// <summary>Returns a type of its header as callers elsewhere read it, with what the code asks of the types that it leaves open.</summary>
    public Ty Told(Ty type) => Compared.Count == 0 ? type : type.Closed([.. Any.Select(o => o with { Compared = Compared.Contains(o.At) })]);
    public Convention Inbound { get; set; } = Convention.Puck;
    /// <summary>Which views that it is given the function may keep, and where. Known once all bodies are checked; null for one that counts as keeping all.</summary>
    public HashSet<KeptView>? Keeps { get; set; }
    /// <summary>The body as it is walked for that, and whether it takes a bare address, which says nothing of what it shows.</summary>
    internal Walked? Walked { get; set; }
    internal bool Bare { get; set; }
    /// <summary>The checked body. One taken from <see cref="Kept"/> names the parameters of <see cref="KeptBody.Symbol"/> and holds the places of its source.</summary>
    public Seq<Statement> Body { get; set; } = Seq<Statement>.Empty;
    /// <summary>For a <c>tick</c>: goes on with the scripts that are due after the body, whichever way that ended.</summary>
    public Seq<Statement> After { get; set; } = Seq<Statement>.Empty;
    /// <summary>The locals that hold the addresses of the state and of the <c>TickEnv</c> in <see cref="After"/>, and the clock of the scripts where it is asked.</summary>
    public (Variable Self, Variable Env)? Given { get; set; }
    public Variable? Clock { get; set; }
    /// <summary>Gets whether this is the function of a <c>script</c>, which takes what a <c>tick</c> takes. One of a struct also takes the struct and its number.</summary>
    public bool Steps => Script is not null;
    public ScriptSymbol? Script { get; init; }
    /// <summary>Scripts that this body starts or stops, and where.</summary>
    public List<(string Script, Span At)> Starts { get; } = [];
    /// <summary>What the session keeps of this body, also where it was checked just now. Null for a body that the compiler writes.</summary>
    internal KeptBody? Kept { get; set; }
    /// <summary>Number of loops parsed in this function, used to label loops uniquely.</summary>
    public int Loops { get; set; }
    /// <summary>Reason this function requires the node effect, or null.</summary>
    public string? Node { get; set; }
    /// <summary>Source span and reason for an operation that cannot run in examples, such as an unbounded loop or host call.</summary>
    public (Span At, string Why)? Beyond { get; set; }
    /// <summary>Source span and name of a shader-only intrinsic used by this function, preventing non-shader calls.</summary>
    public (Span Span, string Name)? Shades { get; set; }
    /// <summary>Source span and description of a type or operation outside the GPU subset, if any.</summary>
    public (Span Span, string Type)? OutsideGpu { get; set; }
    /// <summary>Suffixes for compiler-generated <c>property</c> and <c>example</c> wrapper functions.</summary>
    public const string Every = Made + "property", Example = Made + "example", Usual = Made + "workload", Copy = Made + "call", Block = Made + "block";
    /// <summary>Tested function or specialization and 1-based position among blocks of the same kind.</summary>
    public (string Function, int Number)? Test { get; init; }
    /// <summary>Formats a function name for diagnostics, hiding generated <c>example</c>/<c>property</c> suffixes.</summary>
    public static string Said(string name) => name.Split(Made[0]) is [.., "example" or "property"] ? "an example" : $"`{name.Split(Made[0])[0]}`";
    /// <summary><c>let</c> bindings captured in an <c>property</c> test, in report-buffer order.</summary>
    public List<Variable> Lets { get; } = [];
    public List<CallSite> Calls { get; } = [];
    public List<(ExternalSymbol Callee, Span Span)> OutsideCalls { get; } = [];
    /// <summary>Combined effect of the function signature, body, and callees.</summary>
    public Effect Effect { get => Node is null ? field : Effect.Node; set; }
}

/// <summary>An external function called by this module, either an import or a foreign declaration.</summary>
public sealed record ExternalSymbol(string Name, Convention Convention, string? Library, string Symbol, string? Version, Seq<Ty> Parameters, Ty Result, bool Variadic, Effect Effect, Span Span) {
    /// <summary>Parameter names for named calls, or null if positional.</summary>
    public Seq<string>? Names { get; init; }
    /// <summary>Which views that it is given it may keep (<see cref="FunctionSymbol.Keeps"/>), or null if it counts as keeping all.</summary>
    public Seq<KeptView>? Keeps { get; init; }
    /// <summary>Reason this external cannot be called from shaders, or null.</summary>
    public string? OutsideGpu { get; init; }
}

/// <summary>Represents a random source (<c>spec/lang.md §4</c>). Draws use <paramref name="Root"/>, the earliest recorded name or its current name.</summary>
public sealed record SourceSymbol(string Name, string Root, bool Timeless, Span Span);
public sealed record FieldSymbol(Variable Variable, Seq<string> Was, Seq<UInt128>[] Default, Span Name, Span Type, Span All) {
    /// <summary>Initial leaf values for the first elements of an array when explicit defaults are provided.</summary>
    public Seq<Seq<UInt128>>? Elements { get; init; }
}

public sealed class PassSymbol(string name) {
    public string Name { get; } = name;
    /// <summary>Clear color for the pass, or null to draw over existing contents.</summary>
    public float[]? Clear { get; set; }
    public bool Depth { get; set; }
    public Puck.Formats.Blend Blend { get; set; }
    public List<Sampled> Samples { get; } = [];
    /// <summary>Gets whether the fragment shader outputs a position to determine depth.</summary>
    public bool Placed { get; set; }
    /// <summary>Gets whether either shader stage reads the target screen size.</summary>
    public bool Sized { get; set; }
    /// <summary>Interpolated values passed from vertex stage to fragment stage, in order.</summary>
    public List<Variable> Between { get; } = [];
    public FunctionSymbol? Kernel { get; set; }
    public IEnumerable<FunctionSymbol> Stages => new[] { Kernel, Vertex, Fragment }.OfType<FunctionSymbol>();
    public int FirstWord { get; set; }
    public int Words => Kernel?.Result.Pir is { } t ? t.Lanes * (t.Width / 32) : 0;
    public int Elements { get; set; }
    public FunctionSymbol? Vertex { get; set; }
    public FunctionSymbol? Fragment { get; set; }
    public int Draw { get; set; } = 3;
    public int Instances { get; set; } = 1;

    /// <summary>Returns the layout and total byte size of sampled state fields copied for this pass (own fields use input index -1).</summary>
    public (Seq<(int Input, int Field, int Offset, int Size)> Fields, int Size) Shown(LayoutDescriptor? state) {
        var (fields, end) = (new List<(int Input, int Field, int Offset, int Size)>(), 0);
        foreach (var field in Samples.Select(s => s.Field).DistinctBy(f => (f.Of?.Index, f.Index)).OrderBy(f => f.Of?.Index ?? -1).ThenBy(f => f.Index)) {
            var (size, align) = Measure.Of(field.Of is null ? state!.Root.Fields[field.Index].Type : field.Type.ToLayout(), LayoutRule.State);
            fields.Add((field.Of?.Index ?? -1, field.Index, Measure.Round(end, align), size));
            end = fields[^1].Offset + size;
        }
        return (fields.ToArray(), end);
    }
}

/// <summary>Type-checked module representation consumed by lowering, interface generation, and composition.</summary>
public sealed class ModuleSymbol(string name, Syntax syntax) {
    public bool Raw { get; } = syntax.Child(SyntaxKind.Raw) is not null;
    public string Name { get; } = name;
    public Syntax Syntax { get; } = syntax;
    public Source Source => Syntax.Tree.Source;
    public List<Variable> Inputs { get; } = [];
    /// <summary>Constant parameters supplied per module instance, with optional defaults (<c>spec/lang.md §8</c>).</summary>
    public List<(Variable Variable, Seq<UInt128>? Start)> Numbers { get; } = [];
    public List<FieldSymbol> Fields { get; } = [];
    /// <summary>What the module says of its state fields beside each other, after the <c>}</c> of its <c>state</c>: a name is a field, by its place in <see cref="Fields"/>.</summary>
    public Seq<Fact> StateFacts { get; set; } = Seq<Fact>.Empty;
    public List<(string Name, Span Span)> Retired { get; } = [];
    public List<FunctionSymbol> Functions { get; } = [];
    public List<Table> Tables { get; } = [];
    public List<string> Cells { get; } = [];
    /// <summary>The module's random sources in declaration order.</summary>
    public List<SourceSymbol> Sources { get; } = [];
    public List<ExternalSymbol> Externals { get; } = [];
    public List<string> Imports { get; } = [];
    /// <summary>Modules that this one does not import and calls through a value of their types, as <c>x.f(...)</c> does.</summary>
    public List<string> Through { get; } = [];
    /// <summary>Reports a deferred diagnostic or throws if code was rejected without recording one; null when none is pending.</summary>
    public Action? Silent { get; set; }
    /// <summary>Cached constant-evaluation results keyed by function body digest and argument values for reuse across checks.</summary>
    public Dictionary<(Digest Body, string Given), BigInteger[][]> Answers { get; set; } = [];
    /// <summary>Cross-module lookup queries and answers recorded during checking (<see cref="Doors"/>).</summary>
    public IReadOnlyList<(string Question, Digest Answer)> Asked { get; set; } = [];
    public FunctionSymbol? Begin { get; set; }
    public FunctionSymbol? Tick { get; set; }
    public FunctionSymbol? Migrate { get; set; }
    public FunctionSymbol? Entry { get; set; }
    /// <summary>Resolved symbol references inside this module.</summary>
    public IReadOnlyList<Reference> References { get; set; } = [];
    /// <summary>Name of the declared interface implemented by this module, or null.</summary>
    public string? Implements => Declared?.Name;
    /// <summary>The declared interface that this module implements, or null.</summary>
    public DeclaredInterface? Declared { get; set; }
    /// <summary>Declared structs keyed by name, used for <c>Name(p)</c> and <c>size(Name)</c>.</summary>
    public Dictionary<string, Ty.Record> Structs { get; } = new(StringComparer.Ordinal);
    /// <summary>Syntax nodes for declared structs, enums, and flag sets keyed by name.</summary>
    public Dictionary<string, Syntax> Declarations { get; } = new(StringComparer.Ordinal);
    /// <summary>Exported types and constants visible to importers, sorted by name.</summary>
    public SortedDictionary<string, Ty> Types { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, InterfaceConstant> Constants { get; } = new(StringComparer.Ordinal);
    /// <summary>What each constant of one number is worth, as it is written, for the tools that show a formula beside its value.</summary>
    public SortedDictionary<string, string> Worth { get; } = new(StringComparer.Ordinal);
    /// <summary>The type and the bits of each of those constants, for the listing that looks for the number in machine code. No code is made from it.</summary>
    public SortedDictionary<string, (Puck.Pir.PType Type, UInt128 Bits)> WorthBits { get; } = new(StringComparer.Ordinal);

    /// <summary>Qualifies exported types. Private struct references become <c>ptr</c> to hide layout changes, except non-raw <c>&amp;State</c> becomes an owner.</summary>
    public Ty Outward(Ty type) => type is not Ty.Ref { Target: { Home: "" } own } ? type.Homed(Name) : !Raw && IsState(type) ? new Ty.Owner(Name) : Types.ContainsKey(own.Name) ? type.Homed(Name) : Ty.Ptr;
    /// <summary>Returns whether <paramref name="type"/> is a reference to this module's implicit <c>State</c>.</summary>
    public bool IsState(Ty type) => type is Ty.Ref { Target: { Home: "", Name: "State" } } && !Declarations.ContainsKey("State");

    /// <summary>Returns the byte size and member offsets of struct <paramref name="name"/> under state layout rules (<c>spec/layout.md §2</c>, pointers as <c>u64</c>).</summary>
    public (int Size, IReadOnlyDictionary<string, int> Offsets) Placement(string name) {
        var st = (StructType)Structs[name].InMemory();
        var (size, _, offsets) = Measure.Struct(st, LayoutRule.State);
        return (size, st.Fields.Select((f, i) => (f.Name, offsets[i])).ToDictionary(x => x.Name, x => x.Item2, StringComparer.Ordinal));
    }
    public List<PassSymbol> Passes { get; } = [];
    /// <summary>State block layout with defaults, or null if the module has no <c>state</c> block.</summary>
    public LayoutDescriptor? State { get; set; }
    /// <summary>Predecessor state layout exposed as <c>old</c> during migration.</summary>
    public LayoutDescriptor? Previous { get; set; }

    /// <summary>Returns the byte offset of a field leaf (or vector lane) inside <paramref name="layout"/>.</summary>
    public static int OffsetOf(LayoutDescriptor layout, int field, int leaf, int lane = -1) {
        var (_, _, offsets) = Measure.Struct(layout.Root, layout.Rule);
        var at = offsets[field] + LeafOffset(layout.Root.Fields[field].Type, leaf, layout.Rule, out var type);
        return lane < 0 ? at : at + lane * ((VecType)type).Element.Size;
    }

    /// <summary>Returns the byte offset of the <paramref name="leaf"/>-th scalar or vector within <paramref name="t"/>.</summary>
    public static int LeafOffset(LType t, int leaf, LayoutRule rule, out LType type) {
        if (t is HandleType) {
            // The place and the generation, of 32 bits, and the number of the population, of 64.
            type = LType.Of(leaf == 2 ? Kind.U64 : Kind.U32);
            return leaf * 4;
        }
        if (t is not StructType st) {
            type = t;
            return leaf * 8;  // Multi-word tagged enums store their words at 8-byte offsets.
        }
        var (_, _, offsets) = Measure.Struct(st, rule);
        for (var i = 0; ; i++) {
            var n = Leaves(st.Fields[i].Type);
            if (leaf < n) {
                return offsets[i] + LeafOffset(st.Fields[i].Type, leaf, rule, out type);
            }
            leaf -= n;
        }
    }

    static int Leaves(LType t) => t is StructType st ? st.Fields.Sum(f => Leaves(f.Type)) : t is EnumType { Holds: true } e ? Math.Max(1, Measure.Named(e, LayoutRule.State).Size / 8) : t is ScalarType { Kind.IsWide: true } ? PType.WideWords : t is HandleType ? 3 : 1;
}
