using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>What a name stands for inside code: each is one set of PIR values while the code runs.</summary>
public enum VariableKind {
    Local, Parameter, State, Old, Input, Number,
    /// <summary>What a place in memory holds (<see cref="MemoryRead.Holds"/>).</summary>
    Place,
}

public sealed class Variable(string name, Ty type, VariableKind kind, Span span, int index = 0) {
    public string Name { get; } = name;
    public Ty Type { get; } = type;
    public VariableKind Kind { get; } = kind;
    public Span Span { get; } = span;
    /// <summary>The field's, input's or parameter's place in its list.</summary>
    public int Index { get; } = index;
    /// <summary>Whether code after its declaration may assign it.</summary>
    public bool Mutable { get; init; }
    /// <summary>For a field of another module's state, the input that this module asks it by; for a number as a shader is shown it, the number.</summary>
    public Variable? Of { get; init; }
    public override string ToString() => Name;
}

/// <summary>A part of a variable: <see cref="Count"/> leaves from <see cref="Leaf"/>, or one lane of a vector leaf.</summary>
public readonly record struct Place(Variable Root, int Leaf, int Count, int Lane, Ty Type);

// ---- expressions, typed, with what is proved of their value

public abstract record Expr(Ty Type) {
    internal Formula? Exact { get; init; }
    internal Span? LongNumber { get; init; }
    public Range Range { get; init; } = Type.Domain;
    /// <summary>
    /// Whether it may be evaluated before its turn comes: it reads no memory, has no effect, and rests on no range that
    /// only a condition around it proves: a plain + past its range has no meaning (spec/arithmetic.md §3), and a fact about an
    /// operand, which a saturating one also carries, is true only where the condition holds (spec/pir.md §3.3).
    /// </summary>
    public virtual bool Eager => true;
}

/// <summary>A constant, one entry per lane, as PIR holds its bits.</summary>
public sealed record Literal(Ty Type, Seq<UInt128> Lanes) : Expr(Type);
public sealed record Read(Place Place) : Expr(Place.Type) {
    /// <summary>Where the source names it, for a reference.</summary>
    public Span? At { get; init; }
}
/// <summary>The address of the struct that a name of an enum holds, and where the source takes it: a reference to it ends where another name may be written.</summary>
public sealed record HeldPlace(Ty.Ref To, Expr Address, Ty.Enum Of, string Text, Span Span) : Expr(To) { public override bool Eager => Address.Eager; }
/// <summary>The start of a field held in place, in the tick's block or either side of a migration.</summary>
public sealed record StateAddress(Variable Field) : Expr(Ty.Ptr);
/// <summary><c>&amp;state</c>: a tick's own state, given to a function of its module. The fields that the tick keeps as values are in memory for the call, and read again after it.</summary>
public sealed record OwnState(Ty Type) : Expr(Type) { public override bool Eager => false; }
public sealed record Draw(Expr At) : Expr(Ty.U32) { public override bool Eager => false; }
public sealed record Operate(Ty Type, Arith Op, Mode Mode, Expr A, Expr B) : Expr(Type) {
    public override bool Eager => A.Eager && B.Eager && Op is not (Arith.Div or Arith.Rem)
        && !(Type.Pir is { IsFixed: true } && Op is Arith.Add or Arith.Sub or Arith.Mul)
        && !(Type.Pir is { IsInt: true } && Mode != Mode.Wrap && (Op is Arith.Add or Arith.Sub or Arith.Mul or Arith.Shl || Op == Arith.Shr && B is not Literal));  // a shift right by a number that is written is defined for all
}
public sealed record Apply(Ty Type, UnaryOp Op, Expr A) : Expr(Type) { public override bool Eager => A.Eager && Op != UnaryOp.Sqrt && !(Op == UnaryOp.Abs && Type.Pir is { IsInt: true }); }
public sealed record Comparison(Cmp Op, Expr A, Expr B) : Expr(Ty.Bool) { public override bool Eager => A.Eager && B.Eager; }
/// <summary><c>a and b</c>, <c>a or b</c>: b runs only when a leaves the answer open.</summary>
public sealed record Logic(bool And, Expr A, Expr B) : Expr(Ty.Bool) { public override bool Eager => A.Eager && B.Eager; }
public sealed record Choose(Ty Type, Expr Condition, Expr A, Expr B) : Expr(Type) { public override bool Eager => Condition.Eager && A.Eager && B.Eager; }
public sealed record Limit(Ty Type, Expr X, Expr Low, Expr High) : Expr(Type) { public override bool Eager => X.Eager && Low is Literal && High is Literal; }
public sealed record Cast(Ty Type, ConvertOp Op, Expr A) : Expr(Type) {
    public Mode ResultMode { get; init; }
    public override bool Eager => A.Eager && Op is not (ConvertOp.Round or ConvertOp.Floor) && !(Type.Pir?.Kind == Kind.Unit64 && A.Type.Pir?.Kind == Kind.Fixed64); }
/// <summary>A vector from scalars and vectors in order, or a record from its members.</summary>
public sealed record Build(Ty Type, Seq<Expr> Parts) : Expr(Type) { public override bool Eager => Parts.All(p => p.Eager); }
/// <summary>A name of an enum with what it holds, or with nothing where others hold something: the words of both.</summary>
public sealed record Filled(Ty.Enum Enum, Ty.Value Name, Expr? Holds) : Expr(Enum) { public override bool Eager => Holds?.Eager ?? true; }
/// <summary>What a name of an enum holds, taken out of a value that has that name; or, without a name, the number of the name it has.</summary>
public sealed record Taken(Ty Type, Expr From, Ty.Value? Name) : Expr(Type) { public override bool Eager => From.Eager; }
/// <summary>Leaves, or one lane, of a value that is not a variable.</summary>
public sealed record Pick(Ty Type, Expr From, int Leaf, int Count, int Lane) : Expr(Type) { public override bool Eager => From.Eager; }
public sealed record TableRead(Ty Type, string Table, Expr At) : Expr(Type) { public override bool Eager => false; }
/// <summary>
/// What memory holds at an address: <c>load(u32, p)</c>, or a place reached through a reference, such as
/// <c>w.seats[i].score</c>. As a value it is read; an assignment, <c>&amp;</c> and <c>address</c> take the place itself.
/// </summary>
public sealed record MemoryRead(Ty Type, Expr At) : Expr(Type) { public override bool Eager => false;
    /// <summary>Whether what it was reached through only reads, so that it is never assigned.</summary>
    public bool Only { get; init; }
    /// <summary>Whether a view answers for the memory: reading it is no node's work then.</summary>
    public bool Viewed { get; init; }
    /// <summary>The name for what is there now, where nothing but this code writes it: two reads with one name give one value.</summary>
    public Variable? Holds { get; init; }
}
/// <summary>An address with what was proved so that it is reached: <c>A + Plus &lt;= B</c> for each. It makes no code; the law that doubts proofs asks each (<see cref="Lowering.Believed"/>).</summary>
public sealed record Vouched(Expr At, Seq<(Expr A, System.Numerics.BigInteger Plus, Expr B)> Facts) : Expr(At.Type) { public override bool Eager => At.Eager; }
/// <summary>A value that some statements come before: what it reads twice is kept once, at its place in the order.</summary>
public sealed record Sequence(Seq<Statement> First, Expr Then) : Expr(Then.Type) { public override bool Eager => false; }
/// <summary>The same bits under another type: a reference or the host as the address it is, an enum as its number, and back.</summary>
public sealed record Retyped(Ty Type, Expr A) : Expr(Type) { public override bool Eager => A.Eager; }
/// <summary><c>exchange</c>, <c>add</c> and <c>swap_if</c>: a word read and written as one step.</summary>
public sealed record AtomicUpdate(Ty Type, AtomicOp Op, Expr At, Expr? Expected, Expr Operand) : Expr(Type) { public override bool Eager => false; }
/// <summary><c>From + By × Stride</c>, in bytes.</summary>
public sealed record Advance(Expr From, Expr By, int Stride = 1) : Expr(Ty.Ptr) { public override bool Eager => From.Eager && By.Eager; }
public sealed record SymbolAddress(string Symbol) : Expr(Ty.Ptr);
public sealed record Buffer(int Bytes) : Expr(Ty.Ptr) { public override bool Eager => false; }
/// <summary>The whole product of two words.</summary>
public sealed record WideProduct(Ty Type, Expr A, Expr B, bool Carryless = false) : Expr(Type) { public override bool Eager => A.Eager && B.Eager; }
/// <summary>CRC-32C of a state and eight bytes more.</summary>
public sealed record ChecksumStep(Expr State, Expr Word) : Expr(Ty.U32) { public override bool Eager => State.Eager && Word.Eager; }
/// <summary>One of the processor's SHA-256 steps, and what it says of itself: node code's, since not every processor gives the same.</summary>
public sealed record ShaStep(Sha256Op Op, Seq<Expr> Words) : Expr(Ty.Words) { public override bool Eager => false; }
public sealed record ProcessorQuery(Expr Leaf, Expr Subleaf) : Expr(Ty.Words) { public override bool Eager => false; }
/// <summary>Only after the OSXSAVE test succeeds.</summary>
public sealed record ReadXcr0() : Expr(Ty.U64) { public override bool Eager => false; }
/// <summary>a + b + in, or a - b - in, on u64: the word and what it carries out, as a record of the two.</summary>
public sealed record CarryStep(bool Borrow, Expr A, Expr B, Expr In) : Expr(Borrow ? Ty.SubBorrow : Ty.AddCarry) { public override bool Eager => A.Eager && B.Eager && In.Eager; }
/// <summary>The triangle's corner for a vertex index: ((i - 1) / 2, 1/2 at 1 and -1/2 elsewhere).</summary>
public sealed record Corner(Expr At) : Expr(new Ty.Plain(PType.Vec(Kind.Float32, 2))) { public override bool Eager => At.Eager; }
/// <summary>How many pixels wide and high the picture is that a shader draws.</summary>
public sealed record ScreenSize() : Expr(new Ty.Plain(PType.Vec(Kind.Float32, 2))) { public override bool Eager => false; }
/// <summary>Which of the last two ticks a shader sees: the way from one to the other as far as the frame lies, the last, or the one before it.</summary>
public enum Moment { Between, Now, Before }
/// <summary>A state field, or a part of one, as a shader sees it: the read at Field + Offset + sum(Index * Stride), all offsets in state bytes.
/// Stored is the original scalar or vector. Type is the value after extraction. A fixed number lies between the last two ticks
/// unless one of them is asked for; another value is what the last one left.</summary>
public sealed record Sampled(Variable Field, int Offset, Seq<(Expr Index, int Stride)> Indices, PType Stored, Ty Type, Span Span) : Expr(Type) {
    /// <summary>Where it lies, for an enum: the number of its name is what is read, and a match goes on to what that holds.</summary>
    public ShownPlace? Place { get; init; }
    /// <summary>The place taken from this one, in whole numbers before either is a float; null where there is none.</summary>
    public Sampled? Less { get; init; }
    public Moment At { get; init; }
    public override bool Eager => false;
}
/// <summary>
/// A place as a shader reaches it, by its type: a part of a state field, or what a name of an enum holds there; or a part of a constant, which has no field.
/// </summary>
public sealed record ShownPlace(Variable Field, int Offset, Seq<(Expr Index, int Stride)> Indices, Ty Type, Moment At) {
    /// <summary>For a constant, all of its numbers in order, and for a table those of each element; the offset counts them.</summary>
    public UInt128[][]? Rows { get; init; }
    /// <summary>The number that the world gives, where it is one.</summary>
    public Variable? Number { get; init; }
}
/// <summary>A struct that is shown: it is no value but stands for its place, whose members are read where they are used.</summary>
public sealed record ShownStruct(ShownPlace Place) : Expr(new Ty.Record(((Ty.Record)Place.Type).Name, [], ((Ty.Record)Place.Type).Home)) { public override bool Eager => false; }
/// <summary>What a shader computes over floats by the name that the source has for it.</summary>
public sealed record Shading(Ty Type, string Name, Seq<Expr> Args) : Expr(Type) { public override bool Eager => Args.All(a => a.Eager); }
public sealed record Invoke(Callee Callee, Seq<Expr> Args) : Expr(Callee.Result) {
    /// <summary>The type of a place that the callee writes and that is passed as a bare address, so that no argument's type tells it.</summary>
    public Ty? Writes { get; init; }
    public override bool Eager => false;
}

/// <summary>What a call reaches.</summary>
public abstract record Callee(Ty Result) {
    public sealed record Local(FunctionSymbol Function) : Callee(Function.Result);
    public sealed record Outside(ExternalSymbol External) : Callee(External.Result);
    /// <summary>A HostTable entry, loaded from the table the first argument points at.</summary>
    public sealed record HostEntry(int Index, Ty Result) : Callee(Result);
    /// <summary>A foreign function declared without a library: its address is the first argument.</summary>
    public sealed record Pointer(ExternalSymbol External) : Callee(External.Result);
}

// ---- statements

public abstract record Statement {
    /// <summary>Where it starts in the source; 0 for one that the checker made for another.</summary>
    public int Start { get; set; }
}
/// <summary>A <c>var</c> without a first value: it holds zeros, which definite assignment keeps anyone from reading.</summary>
public sealed record Declare(Variable Variable) : Statement;
public sealed record Store(Place Place, Expr Value) : Statement;
public sealed record Branch(Expr Condition, Seq<Statement> Then, Seq<Statement> Else) : Statement {
    /// <summary>The program chooses here by its data, so that the processor may guess the way wrong; where a check fails or a value is missing, it learns the answer.</summary>
    public bool Guessed { get; init; }
    /// <summary>Whether a condition goes either way by the data: an order does, and so do single bits. That two numbers are equal is seldom so.</summary>
    public static bool ByData(Expr condition) => condition switch {
        Comparison { Op: Cmp.Eq or Cmp.Ne } c => c.A is Operate { Op: Arith.And or Arith.Rem } || c.B is Operate { Op: Arith.And or Arith.Rem },
        Logic l => ByData(l.A) || ByData(l.B),
        Apply { Op: UnaryOp.Not } n => ByData(n.A),
        _ => true,
    };
}
/// <summary>From <see cref="First"/> while below <see cref="Last"/>, which is at most <see cref="Bound"/> times: proved, or asked before it.</summary>
public sealed record Count(Variable Counter, Expr First, Expr Last, long Bound, Seq<Statement> Body, bool Inclusive = false) : Statement;
/// <summary>While its condition holds, which is at most <see cref="Bound"/> times, as its body sees to; 0 where nothing bounds it.</summary>
public sealed record Repeat(Expr Condition, long Bound, Seq<Statement> Body) : Statement;
public sealed record Leave(Expr? Value) : Statement {
    /// <summary>Whether a fragment leaves here with no colour: what was there before it stays.</summary>
    public bool Discards { get; init; }
}
/// <summary>Ends the program, where the text at an address says.</summary>
public sealed record Fault(Expr At) : Statement;
public sealed record Break : Statement;
public sealed record Continue : Statement;
/// <summary>What is run for its effect: a call, or an atomic whose word nobody wants.</summary>
public sealed record Do(Expr Call) : Statement {
    /// <summary>The type of what a copy writes word by word.</summary>
    public Ty? Overwrites { get; init; }
}
public sealed record MemoryWrite(Ty Type, Expr At, Expr Value) : Statement {
    /// <summary>The name for what is there from now on.</summary>
    public Variable? Holds { get; init; }
}

// ---- a module

/// <summary>The example runner supplies this buffer. A line is marked before it runs, and a failed equality gives both operands, up to 128 bits each.</summary>
public static class ExampleReport {
    public const int Line = 0, Type = 4, Left = 16, Right = 32, Lets = 64;
    /// <summary>Room for the first lets of an <c>every</c>, each a vector at most.</summary>
    public const int Let = 64, MostLets = 7, Size = Lets + Let * MostLets;
}

/// <summary>What a function's whole number ends at: a parameter, or the length of one that is a view. So many more than the result are at most that: 1 below it, 0 up to it.</summary>
public readonly record struct ResultEnd(byte Parameter, bool Length, byte More);

public sealed class FunctionSymbol(string name, Syntax syntax) {
    /// <summary>What follows the name of a function's float form: the second body under one name, which a shader gets (spec/lang.md §5).</summary>
    public const string Float = Made + "float";
    /// <summary>
    /// What a name has in it that the compiler made of one that was written: a function's float form, its example, a column of a table. No source can
    /// write it (spec/lang.md), so a made name never meets a written one; and a dot stands only between a module and what it has.
    /// </summary>
    public const string Made = "'";
    public string Name { get; } = name;
    public Syntax Syntax { get; } = syntax;
    public List<Variable> Parameters { get; } = [];
    public Ty Result { get; set; } = Ty.None;
    /// <summary>The parameter that its result is proved to end at, where it says one.</summary>
    public ResultEnd? End { get; set; }
    /// <summary>What a call names its arguments, in their order; null where it gives them by their places.</summary>
    public Seq<string>? Names => Syntax.Positional ? (Seq<string>?)null : Parameters.Select(p => p.Name).ToArray();
    public bool Exported { get; init; }
    /// <summary>The function for several types that it is a version of, and what T is in it.</summary>
    public GenericSymbol? Of { get; init; }
    public Chosen? Chosen { get; init; }
    public Convention Inbound { get; set; } = Convention.Puck;
    public Seq<Statement> Body { get; set; } = Seq<Statement>.Empty;
    /// <summary>How many loops of its own have been read, which is the name of the last.</summary>
    public int Loops { get; set; }
    /// <summary>Why it is node code, when it is.</summary>
    public string? Node { get; set; }
    /// <summary>What it does that only a machine, a host or another module can answer, when it does: no example has it.</summary>
    public (Span At, string Why)? Beyond { get; set; }
    /// <summary>Where it computes what only a shader does, when it does: then no other code calls it.</summary>
    public (Span Span, string Name)? Shades { get; set; }
    /// <summary>Where it uses a type outside the GPU subset, when it does.</summary>
    public (Span Span, string Type)? OutsideGpu { get; set; }
    /// <summary>What follows the name of a function's sentence for every input, and of its example.</summary>
    public const string Every = Made + "every", Example = Made + "example";
    /// <summary>Quotes the source name without generated suffixes. Examples and <c>every</c> blocks have no source name.</summary>
    public static string Said(string name) => name.Split(Made[0]) is [.., "example" or "every"] ? "an example" : $"`{name.Split(Made[0])[0]}`";
    /// <summary>What the lets of an <c>every</c> are, in the order in which its report has them.</summary>
    public List<Variable> Lets { get; } = [];
    public List<(FunctionSymbol Callee, Span Span)> Calls { get; } = [];
    public List<(ExternalSymbol Callee, Span Span)> OutsideCalls { get; } = [];
    /// <summary>What its signature, its body and what it calls do.</summary>
    public Effect Effect { get => Node is null ? field : Effect.Node; set; }
}

/// <summary>A function this module calls and does not define: an import's export, or a foreign one.</summary>
public sealed record ExternalSymbol(string Name, Convention Convention, string? Library, string Symbol, string? Version, Seq<Ty> Parameters, Ty Result, bool Variadic, Effect Effect, Span Span) {
    /// <summary>What a call names its arguments, as <see cref="FunctionSymbol.Names"/> does.</summary>
    public Seq<string>? Names { get; init; }
    /// <summary>What it uses that no shader has, or null.</summary>
    public string? OutsideGpu { get; init; }
}

public sealed record FieldSymbol(Variable Variable, Seq<string> Was, Seq<UInt128>[] Default, Span Name, Span Type, Span All) {
    /// <summary>What the first elements of an array begin as, leaf by leaf, where the state block writes them out.</summary>
    public Seq<Seq<UInt128>>? Elements { get; init; }
}

public sealed class PassSymbol(string name) {
    public string Name { get; } = name;
    /// <summary>The colour that the picture has before it, or null where it draws over what is there.</summary>
    public float[]? Clear { get; set; }
    public bool Depth { get; set; }
    public Puck.Formats.Blend Blend { get; set; }
    public List<Sampled> Samples { get; } = [];
    /// <summary>Whether its fragment says where it lies itself, and not on the triangle.</summary>
    public bool Placed { get; set; }
    /// <summary>Whether a stage asks how large its picture is.</summary>
    public bool Sized { get; set; }
    /// <summary>What the vertex gives beside its place and the fragment takes, in order.</summary>
    public List<Variable> Between { get; } = [];
    public FunctionSymbol? Vertex { get; set; }
    public FunctionSymbol? Fragment { get; set; }
    public int Draw { get; set; } = 3;
    public int Instances { get; set; } = 1;

    /// <summary>
    /// The state fields it shows, its own, whose input is -1, and those of the instances that its inputs ask, and where each lies in the bytes that are copied
    /// for it, in state layout; what they take together.
    /// </summary>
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

/// <summary>A checked module: everything lowering, the interface and the composer read.</summary>
public sealed class ModuleSymbol(string name, Syntax syntax) {
    public bool Raw { get; } = syntax.Child(SyntaxKind.Raw) is not null;
    public string Name { get; } = name;
    public Syntax Syntax { get; } = syntax;
    public Source Source => Syntax.Tree.Source;
    public List<Variable> Inputs { get; } = [];
    /// <summary>The inputs that are numbers, which the world gives each instance, and what each is where it gives none (spec/lang.md §3).</summary>
    public List<(Variable Variable, Seq<UInt128>? Start)> Numbers { get; } = [];
    public List<FieldSymbol> Fields { get; } = [];
    public List<(string Name, Span Span)> Retired { get; } = [];
    public List<FunctionSymbol> Functions { get; } = [];
    public List<Table> Tables { get; } = [];
    public List<string> Cells { get; } = [];
    public List<ExternalSymbol> Externals { get; } = [];
    public List<string> Imports { get; } = [];
    /// <summary>What its constants were worked out to, by the hash of the function that was run and what it was given: the next check asks here first.</summary>
    /// <summary>Tells what was refused where no word of it was: nothing that does not check passes for what does. Null where every word was said.</summary>
    public Action? Silent { get; set; }
    public Dictionary<(Digest Body, string Given), BigInteger[][]> Answers { get; set; } = [];
    /// <summary>The type that each decimal of its text was given, by where it stands.</summary>
    public Dictionary<Span, Ty> Decimals { get; } = [];
    /// <summary>What its check asked of other modules, each with the answer (<see cref="Doors"/>).</summary>
    public IReadOnlyList<(string Question, Digest Answer)> Asked { get; set; } = [];
    public FunctionSymbol? Begin { get; set; }
    public FunctionSymbol? Tick { get; set; }
    public FunctionSymbol? Migrate { get; set; }
    public FunctionSymbol? Entry { get; set; }
    /// <summary>Each name in its code that an item, an import or the host declares.</summary>
    public IReadOnlyList<Reference> References { get; set; } = [];
    /// <summary>The declared interface the module implements, or null.</summary>
    public string? Implements { get; set; }
    /// <summary>The structs the module declares, by name: what <c>Name(p)</c> and <c>size(Name)</c> lay out.</summary>
    public Dictionary<string, Ty.Record> Structs { get; } = new(StringComparer.Ordinal);
    /// <summary>Each struct, enum and set it declares, as written: where a refusal about one points.</summary>
    public Dictionary<string, Syntax> Declarations { get; } = new(StringComparer.Ordinal);
    /// <summary>The types and constants it exports, as other modules see them, by name.</summary>
    public SortedDictionary<string, Ty> Types { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, InterfaceConstant> Constants { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// A type as an export passes it. A reference to a struct that is not exported is an address to callers: what lies there
    /// is this module's own business, and an edit of it rebuilds none of them.
    /// </summary>
    public Ty Outward(Ty type) => type is not Ty.Ref { Target: { Home: "" } own } ? type.Homed(Name) : !Raw && IsState(type) ? new Ty.Owner(Name) : Types.ContainsKey(own.Name) ? type.Homed(Name) : Ty.Ptr;
    /// <summary>Whether a parameter is <c>&amp;State</c>, this module's own.</summary>
    public bool IsState(Ty type) => type is Ty.Ref { Target: { Home: "", Name: "State" } } && !Declarations.ContainsKey("State");

    /// <summary>
    /// A declared struct as memory lays it out (spec/layout.md §2, the state rule, an address as its u64), the placement
    /// <c>size(Name)</c> and <c>Name(p).member</c> use: its size and each member's offset, by name.
    /// </summary>
    public (int Size, IReadOnlyDictionary<string, int> Offsets) Placement(string name) {
        var st = (StructType)Structs[name].InMemory();
        var (size, _, offsets) = Measure.Struct(st, LayoutRule.State);
        return (size, st.Fields.Select((f, i) => (f.Name, offsets[i])).ToDictionary(x => x.Name, x => x.Item2, StringComparer.Ordinal));
    }
    public List<PassSymbol> Passes { get; } = [];
    /// <summary>The state block's layout, with defaults; null without a state block.</summary>
    public LayoutDescriptor? State { get; set; }
    /// <summary>The predecessor's state layout that <c>old</c> names, when the module migrates.</summary>
    public LayoutDescriptor? Previous { get; set; }

    /// <summary>The byte offset of a leaf of a field (or one lane of it) in the state block.</summary>
    public static int OffsetOf(LayoutDescriptor layout, int field, int leaf, int lane = -1) {
        var (_, _, offsets) = Measure.Struct(layout.Root, layout.Rule);
        var at = offsets[field] + LeafOffset(layout.Root.Fields[field].Type, leaf, layout.Rule, out var type);
        return lane < 0 ? at : at + lane * ((VecType)type).Element.Size;
    }

    /// <summary>The byte offset of a type's n-th scalar or vector.</summary>
    public static int LeafOffset(LType t, int leaf, LayoutRule rule, out LType type) {
        if (t is not StructType st) {
            type = t;
            return leaf * 8;  // only an enum that holds something has more than one, its words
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

    static int Leaves(LType t) => t is StructType st ? st.Fields.Sum(f => Leaves(f.Type)) : t is EnumType { Holds: true } e ? Math.Max(1, Measure.Named(e, LayoutRule.State).Size / 8) : 1;
}
