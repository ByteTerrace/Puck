using System.Globalization;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>What is known at a point of the code: proved ranges, what is assigned, and whether the point is reached.</summary>
sealed partial class Flow {
    readonly Dictionary<(Variable Root, int Leaf), Range> ranges = [];
    readonly HashSet<Variable> assigned = [];
    public bool Dead { get; set; }
    /// <summary>The variables of which less may be known than there would be, since something on the way here could not be told.</summary>
    public HashSet<Variable> InDoubt { get; } = [];

    public Flow Clone() {
        var f = new Flow { Dead = Dead };
        f.InDoubt.UnionWith(InDoubt);
        foreach (var (k, v) in ranges) {
            f.ranges.Add(k, v);
        }
        foreach (var (k, v) in facts) {
            f.facts.Add(k, v);
        }
        f.assigned.UnionWith(assigned);
        f.places = new(places);
        return f;
    }

    public bool Assigned(Variable v) => assigned.Contains(v);
    public void Assign(Variable v) => assigned.Add(v);

    public Range Of(Place p) => p.Type.Pir is not null
        ? ranges.TryGetValue((p.Root, p.Leaf), out var r) ? r : p.Count == 1 ? Unproved(p.Root, p.Leaf) : p.Type.Domain
        : default;

    public void Know(Place p, Range r) {
        if (p.Lane < 0 && p.Count == 1 && p.Type.Pir is not null) {
            ranges[(p.Root, p.Leaf)] = r;
        }
    }

    /// <summary>A number is another now, and lies in this range; what it was is no fact about it.</summary>
    public void Become(Place p, Range r) {
        Drop(p.Root, p.Leaf);
        if (p.Lane >= 0) ranges.Remove((p.Root, p.Leaf));
        else Know(p, r);
    }

    /// <summary>Forgets a variable's ranges: a loop may have changed it.</summary>
    public void Forget(Variable v) {
        Drop(v);
        foreach (var k in ranges.Keys.Where(k => k.Root == v).ToList()) {
            ranges.Remove(k);
        }
    }

    /// <summary>What holds whichever of two paths was taken.</summary>
    public static Flow Join(Flow a, Flow b) {
        if (a.Dead || b.Dead) {
            return (a.Dead ? b : a).Clone();
        }
        var f = new Flow();
        f.InDoubt.UnionWith(a.InDoubt);
        f.InDoubt.UnionWith(b.InDoubt);
        foreach (var (k, v) in a.ranges) {
            if (b.ranges.TryGetValue(k, out var w)) {
                f.ranges.Add(k, v.Join(w));
            }
        }
        foreach (var (k, v) in a.facts) {
            if (b.facts.TryGetValue(k, out var w)) {
                f.facts.Add(k, BigInteger.Min(v, w));
            }
        }
        f.assigned.UnionWith(a.assigned.Intersect(b.assigned));
        f.places = new(a.places.Where(p => b.places.TryGetValue(p.Key, out var other) && other == p.Value));
        return f;
    }
}

public sealed partial class Checker {
    readonly Dictionary<string, Variable> locals = new(StringComparer.Ordinal);
    /// <summary>Inside <c>wrap(...)</c>: integer + - * and conversions keep the low bits.</summary>
    bool wrapping;

    /// <summary>A value. Where an else stands after it, what it reads or calls is settled here, in order.</summary>
    Expr Bind(Syntax s, Ty? want) {
        if (want is Ty.Enum { Optional: true } kept) {
            return Perhaps(s, kept);
        }
        var e = Opened(Quick(BindPlace(s, want), s));
        if (e is not (Read or MemoryRead { Type: Ty.Record })) {  // a name was asked when it was made, and a struct in memory is asked by its members
            Held(e.Type, s.Span, Flexible(s) ? null : s.Span, _ => "0");
        }
        e = Settled(e, s.Span);
        return e.Type is Ty.Plain { Limits: not null } ? e with { Type = e.Type.Bare } : e;
    }

    /// <summary>What is kept as a <c>T?</c>, as the answer of a call that may be none: the value, and whether it is there.</summary>
    Expr Opened(Expr e) => e.Type is not Ty.Enum { Optional: true } kept ? e
        : Once(e, x => new Build(new Ty.Maybe(kept.Some.Of!), new Expr[] { new Taken(kept.Some.Of!, x, kept.Some), new Comparison(Cmp.Ne, new Taken(kept.Number, x, null), Constant(kept.Number, 0)) }));

    static bool IsNone(Syntax s) => s is { Kind: SyntaxKind.Name, Text: "none" };

    /// <summary>A value where a <c>T?</c> is kept: none, another such, the answer of a call, or a T, which is there then.</summary>
    Expr Perhaps(Syntax s, Ty.Enum kept) {
        if (IsNone(s) && Find("none") is null) {
            return Worded(kept, kept.Worded(kept.Values[0], []));
        }
        if (s.Kind == SyntaxKind.Group && s.Nodes.Count == 1) {
            return Perhaps(s.Nodes[0], kept);
        }
        var of = kept.Some.Of!;
        var e = BindPlace(s, s.Kind == SyntaxKind.Conditional ? kept : of);
        if (e.Type.IsUnknown || Same(e.Type, kept)) {
            return e;
        }
        if (e.Type is Ty.Maybe maybe && Same(maybe.Of, of)) {
            var (store, name) = Keep(e);
            var (there, value) = Answer(name, maybe);
            return After(store, new Choose(kept, there, new Filled(kept, kept.Some, value), Worded(kept, kept.Worded(kept.Values[0], []))));
        }
        e = Settled(Opened(Quick(e, s)), s.Span);
        e = Coerce(e.Type is Ty.Plain { Limits: not null } ? e with { Type = e.Type.Bare } : e, of, s.Span);
        return e.Type.IsUnknown ? e : IsConstant(e) && !showing ? Worded(kept, kept.Worded(kept.Some, Constants(e, of))) : new Filled(kept, kept.Some, e);
    }

    /// <summary>The <c>T?</c> that a name, a member or an element keeps, where it keeps one.</summary>
    Ty.Enum? KeptIn(Syntax s) => s.Kind == SyntaxKind.Group && s.Nodes.Count == 1 ? KeptIn(s.Nodes[0])
        : s.Kind is SyntaxKind.Name or SyntaxKind.Select or SyntaxKind.Element && !IsNone(s) ? Quiet().BindPlace(s, null).Type is Ty.Enum { Optional: true } kept ? kept : null : null;

    /// <summary>Check the CPU operations available on a <c>u64x4</c>. Clamps and integer conversions also have lane implementations.</summary>
    Expr Quick(Expr e, Syntax s) {
        static bool Four(Expr e) => e.Type.Pir is { Kind: Kind.U64, Lanes: 4 };
        static bool Half(Expr e) => e.Range.High <= uint.MaxValue;
        var product = e is Operate { Op: Arith.Mul, Mode: not Mode.Sat };
        var quick = e switch {
            Operate o => !Four(o) || o.Mode != Mode.Sat && o.Op switch {
                Arith.Add or Arith.And or Arith.Or or Arith.Xor => true,
                Arith.Shl or Arith.Shr => o.B is Literal { Type.Pir.IsVector: false },
                Arith.Mul => Half(o.A) && Half(o.B),
                _ => false,
            },
            Apply a => !Four(a.A),
            Cast c => !Four(c) && !Four(c.A) || c.Type.Pir is { IsInt: true } && c.A.Type.Pir is { IsInt: true },
            _ => true,
        };
        if (quick || where == Where.Shader) return e;
        if (Acts(s)) {
            return Bad("T034", s.Span, "splitting this into four lanes would repeat a call; save its result with let first", Stand(s.Span, Zero(e.Type)));
        }
        return Bad("T034", s.Span, product
            ? "four u64 are multiplied at once where each is below 4294967296, and these are not proved to be; mask them, or write the lanes"
            : "no instruction does this to four u64 at once; write the lanes", Replace(s.Span, $"({string.Join(", ", Enumerable.Range(0, 4).Select(k => Laned(s, k)))})"));
    }

    /// <summary>The text of an expression over vectors, for one lane.</summary>
    string Laned(Syntax s, int lane) {
        if (s.Kind == SyntaxKind.Group && s.Nodes.Count == 4) {
            return s.Nodes[lane].Text;
        }
        // Both arms of an if have the lane, and its condition stands as it is.
        var parts = s.Kind is SyntaxKind.Binary or SyntaxKind.Unary or SyntaxKind.Group ? s.Nodes
            : s.Kind == SyntaxKind.Conditional ? s.Nodes.Skip(1)
            : s.Kind == SyntaxKind.Invoke && s.Nodes[0].Text is var name && !functions.ContainsKey(name) && name != "load" ? ArgumentsOf(s).Select(a => a.Value) : null;
        if (parts is null) {
            return Own(s)?.Pir is { IsVector: true } ? $"{s.Text}.{"xyzw"[lane]}" : s.Text;
        }
        var (text, at) = ("", s.Span.Start);
        foreach (var p in parts) {
            text += Text(new Span(at, p.Span.Start)) + Laned(p, lane);
            at = p.Span.End;
        }
        return text + Text(new Span(at, s.Span.End));
    }

    /// <summary>A value, or the place in memory that a member, an element, an assignment or a reference goes on from.</summary>
    Expr BindPlace(Syntax s, Ty? want, bool writable = false) {
        if (Lost(s.Span)) {
            untold.Add(s.Span);
            return UnknownValue;
        }
        // Only the state root can acquire write access. Indices and other arguments have their own contexts.
        var saved = writing;
        if (where == Where.Tick && (writable || want is Ty.View { Writes: true }) && RootOf(s, slices: true) is { Kind: SyntaxKind.Name } root
            && Find(root.Text) is { Kind: VariableKind.State, Type.InPlace: true }) {
            writing = root.Span;
        }
        // Pass a declared range through parentheses, lanes and alternatives, never
        // to an operand of a formula whose result has that range.
        if (want is Ty.Plain { Limits: not null } && s.Kind is not (SyntaxKind.Group or SyntaxKind.Conditional) && !ShortClamp(s)) want = want.Bare;
        var value = Expression(s, want);
        if (writing != saved) Turned(s, Uses.Writes);
        writing = saved;
        Untold(value.Type, s.Span);
        if (value.Type == Ty.Ptr) {
            NeedsRaw(s.Span);
        }
        return value;
    }

    Expr Expression(Syntax s, Ty? want) {
        if (shownAs.Count > 0 && s.Kind is SyntaxKind.Select or SyntaxKind.Element && RootOf(s) is { Kind: SyntaxKind.Name } of && Find(of.Text) is { } taken && shownAs.TryGetValue(taken, out var from)) {
            return Sample(s, s, from) is { } part ? ShownAt(s.Span, s.Span, part) : UnknownValue;
        }
        // What bare whole numbers make is a number, wherever it stands: only where it goes into a type, that has to hold it.
        if (s.Kind is SyntaxKind.Group or SyntaxKind.Unary or SyntaxKind.Binary or SyntaxKind.Invoke && Numbers(s) == Bare.Whole
            && Ungroup(s) is not ({ Kind: SyntaxKind.Number } or { Kind: SyntaxKind.Unary, Nodes: [{ Kind: SyntaxKind.Number }] }) && Exactly(s) is { } made) {
            if (want?.Pir is { } to && (to.IsFixed || to.IsFloat) && Inexact(s, to.Element) is { } lost) return lost;
            return Number(s, want, made.Sign < 0, BigInteger.Abs(made).ToString(CultureInfo.InvariantCulture));
        }
        // Where a condition decides which number it is, it is worked out among whole numbers and then meets the type.
        if (want?.Pir is { } goes && (goes.IsFixed || goes.IsFloat) && s is { Kind: SyntaxKind.Binary, Operator: { } by } && Numbers(s) == Bare.Whole
            && ArithOf(by.Kind) is { } of0 && of0 is not (Arith.Add or Arith.Sub or Arith.Mul)) {
            var e = Bind(s, null);
            return e.Type.IsUnknown ? e : Remainderless(e, goes.Element, s.Span, of0 == Arith.Div ? s.Nodes[0] : s) ?? AsNumber(e, goes.Element, s.Span);
        }
        if (where == Where.Shader && s.Kind is SyntaxKind.Select or SyntaxKind.Element && Asking(RootOf(s)) is { } input) {
            return Bad("E005", s.Span, $"a shader reads state only as it was shown; '{input.Name}' is live state", Replace(s.Span, $"shown({s.Text})"));
        }
        switch (s.Kind) {
            case SyntaxKind.Number: return Number(s, want, false);
            case SyntaxKind.Text: return String(s, want);
            case SyntaxKind.Name: return Named(s, want);
            case SyntaxKind.ArrayType or SyntaxKind.ViewType: return Bad("T011", s.Span, "this is a type where a value is needed", Stand(s.Span, "0"));
            case SyntaxKind.List: return want is { IsUnknown: true } ? UnknownValue : want is null ? Bad("T011", s.Span, "an array is a constant's value, const table: [u32; 2] = [1, 2]; read its elements", Stand(s.Span, "0"))
                : Bad("T011", s.Span, $"an array is a constant's value, and this is a {want}{(want.Pir is { IsVector: true } ? "; parentheses make a vector" : "")}", Stand(s.Span, want.Pir is { IsVector: true } ? $"({s.Text[1..^1]})" : Zero(want)));
            case SyntaxKind.Group: return s.Nodes.Count == 1 ? Bind(s.Nodes[0], want) : Tuple(s, want);
            case SyntaxKind.Unary: return Unary(s, want);
            case SyntaxKind.Binary: return Binary(s, want, Mode.Proved);
            case SyntaxKind.Conditional: return Conditional(s, want);
            case SyntaxKind.Instead: return Instead(s, want);
            case SyntaxKind.Dotted: return Dotted(s, want);
            case SyntaxKind.Select when want is Ty.Enum known && TypeNamed(s.Nodes[0]) is Ty.Enum named && (named == known || where == Where.Shader && (named.Name, named.Home) == (known.Name, known.Home)) && s.Token(TokenKind.Name) is { } shorter:
                diagnostics.Rewrite("T037", source, s.Span, $"this is {known} here, so its name stands alone: .{s.TextOf(shorter)}", Replace(s.Span, $".{s.TextOf(shorter)}"));
                return ValueOf(known, s.TextOf(shorter), shorter.Span, s.Span);
            case SyntaxKind.Select: return Selected(s);
            case SyntaxKind.Element: return Element(s);
            case SyntaxKind.Part: return PartOf(s);
            case SyntaxKind.Invoke: return Call(s, want);
            default: return UnknownValue;
        }
    }

    // ---- literals

    /// <summary>Whether a decimal that met nothing is likely to be a float: what a fix writes, and never what one is.</summary>
    bool InFloats => where == Where.Shader || current.Parameters.Select(p => p.Type).Append(current.Result).Any(t => t.Pir is { IsFloat: true });

    /// <summary>Whether something in what was checked has no type by itself: then what came of it is a guess too, and nobody may go by it.</summary>
    bool open;

    /// <summary>
    /// The type of numbers that met nothing which has one. Whole ones are i32. A decimal, or a vector, is refused: it takes its type from what it meets
    /// in its expression, or from where that goes, and nobody looks further for it.
    /// </summary>
    Ty Alone(params Syntax[] terms) => terms.Max(Numbers) == Bare.Whole ? Ty.I32 : Unsettled(terms);

    /// <summary>The numbers in a bare expression that could say its type, which a condition in it cannot.</summary>
    static IEnumerable<Syntax> BareNumbers(Syntax s) => s.Kind == SyntaxKind.Number ? [s] : s.Nodes.Skip(s.Kind == SyntaxKind.Conditional ? 1 : 0).SelectMany(BareNumbers);

    /// <summary>The name and the value of a let or a var that has no type and only bare numbers.</summary>
    (Span Name, Syntax Value)? nameless;
    Span? untyped;

    /// <summary>Whether an expression is a number or a vector made of bare ones, and not what a comparison of them says.</summary>
    static bool IsBare(Syntax s) => s.Kind == SyntaxKind.Number ? Flexible(s) : Alike(s)?.All(IsBare) == true;

    /// <summary>How many lanes a bare value has.</summary>
    static int LanesOf(Syntax s) => s.Kind switch {
        SyntaxKind.Group when s.Nodes.Count > 1 => s.Nodes.Sum(LanesOf),
        SyntaxKind.Conditional when s.Nodes.Count == 3 => s.Nodes.Skip(1).Max(LanesOf),
        _ => Alike(s)?.Select(LanesOf).DefaultIfEmpty(1).Max() ?? 1,
    };

    /// <summary>Refuses bare numbers whose type nothing says. One that has it written behind it settles the others that it meets.</summary>
    Ty Unsettled(IReadOnlyList<Syntax> terms, Ty? otherwise = null) {
        var likely = InFloats ? Ty.Float32 : otherwise ?? Ty.Fixed64;
        open = true;
        var numbers = terms.Where(Flexible).SelectMany(BareNumbers).ToList();
        if (numbers.Count == 0) {
            // None of them is bare, and what has no type lies inside one: it is told there.
            foreach (var term in terms) {
                Unwrapped(() => Bind(term, null));
            }
            return likely;
        }
        var at = numbers.FindIndex(n => n.Text.Contains('.')) is >= 0 and var i ? numbers[i] : numbers[0];
        if (nameless is { } let && numbers.Count > 1 && BareNumbers(let.Value).Select(n => n.Span).ToList() is var its && numbers.TrueForAll(n => its.Contains(n.Span))) {
            // One type behind the name settles them all.
            if (untyped != let.Name) {
                untyped = let.Name;
                likely = LanesOf(let.Value) is > 1 and <= 4 and var lanes ? new Ty.Plain(PType.Vec(likely.Pir!.Kind, lanes)) : likely;
                var name = Text(let.Name);
                Error("T039", let.Name, $"nothing in '{name}' says its type; write that behind the name, as {name}: {likely}", Insert(let.Name.End, $": {likely}"));
            }
            return Ty.Unknown;
        }
        if (chosen is { } c && (c.Kind.IsFixed || c.Kind == Kind.Float32) && (otherwise is null || otherwise.Pir?.Kind == c.Kind)) {
            Error("T039", at.Span, $"nothing that {at.Text} meets says its type; write that around it, as {c.Name}({at.Text})", Replace(at.Span, $"{c.Name}({at.Text})"));
            return new Ty.Plain(PType.Of(c.Kind));
        }
        Error("T039", at.Span, $"nothing that {at.Text} meets says its type; write that behind it, as {at.Text}{likely}", Insert(at.Span.End, $"{likely}"));
        return likely;
    }

    /// <summary>What a bare number that is being read takes its type from, where that is the other side and not a place.</summary>
    Syntax? met;

    /// <summary>
    /// Makes a unit64 a fixed64, so that a number beside it fits. A bare factor does it and rounds nothing, since a product takes both: 2fixed64 * u.
    /// </summary>
    static Edit Wider(Syntax s) => Factors(s).Where(f => f.Kind == SyntaxKind.Number && Flexible(f)).ToList() is [var bare, ..]
        ? Insert(bare.Span.End, "fixed64") : Stand(s.Span, $"fixed64({s.Text})");

    static IEnumerable<Syntax> Factors(Syntax s) => s is { Kind: SyntaxKind.Group, Nodes.Count: 1 } or { Kind: SyntaxKind.Binary, Operator: { Kind: TokenKind.Star } } or { Kind: SyntaxKind.Unary, Operator: { Kind: TokenKind.Minus } }
        ? s.Nodes.SelectMany(Factors) : [s];

    Expr Number(Syntax s, Ty? want, bool negative, string? told = null) {
        if (want is { IsUnknown: true }) {
            if (Refused || IsBeside) {
                return UnknownValue;
            }
            want = null;
        }
        var written = told ?? s.Text;
        var digitsEnd = Lexer.DigitsOf(written);
        var (text, said) = (written[..digitsEnd], Plains.GetValueOrDefault(written[digitsEnd..]));
        if (said is null && digitsEnd < written.Length) {
            // That this is no type was told where it was read.
            return UnknownValue;
        }
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        var whole = hex || !text.Contains('.');
        // Where something else is wanted than a number, that is told, and not what type this one has.
        var type = said?.Pir ?? (want?.Pir is { } w && w.IsNumeric ? w.Element : (want is null ? Alone(s) : whole ? Ty.I32 : InFloats ? Ty.Float32 : Ty.Fixed64).Pir!);
        if (!whole) {
            module.Decimals[s.Span] = new Ty.Plain(type);
        }
        if (hex) {
            var digits = new string([.. text.Skip(2).TakeWhile(char.IsAsciiHexDigit)]);
            text = UInt128.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h.ToString(CultureInfo.InvariantCulture) : new string('9', 40);
        }
        if (negative) {
            text = "-" + text;
        }
        var ty = new Ty.Plain(type);
        if (type.IsFixed) {
            var ft = type.Kind;
            try {
                var literal = Constant(ty, Formats.Fixed.Literal(ft, text));
                if (whole) return literal;
                var digits = text.Length - text.IndexOf('.') - 1;
                if (digits > 9) return literal with { LongNumber = s.Span };
                var numerator = BigInteger.Parse(text.Replace(".", ""), CultureInfo.InvariantCulture);
                var d = BigInteger.Pow(10, digits);
                return numerator * Formats.Fixed.Scale(ft) == literal.Range.Low * d ? literal
                    : literal with { Exact = Formula.Number(numerator, d) };
            } catch (Refusal) {
                if (ft == Kind.Unit64) return Bad("T002", s.Span, $"{text} is outside unit64's range, -2 to just below 2", met is { } other ? Wider(other) : Stand(s.Span, negative ? "2" : "1.9999999999999999998"));
                var limit = (negative ? "-" : "") + (Formats.Fixed.Max(ft) >> Formats.Fixed.Bits(ft)).ToString(CultureInfo.InvariantCulture);
                return Bad("T002", s.Span, $"{text} is outside {ty}'s range, ±{Formats.Fixed.Max(ft) >> Formats.Fixed.Bits(ft)}", Stand(s.Span, limit.TrimStart('-')));
            }
        }
        if (type.IsFloat) {
            return new Literal(ty, new UInt128[] { (uint)BitConverter.SingleToInt32Bits(float.Parse(text, CultureInfo.InvariantCulture)) });
        }
        if (!whole) {
            var rounded = Math.Round(decimal.TryParse(text, CultureInfo.InvariantCulture, out var d) ? d : 0).ToString(CultureInfo.InvariantCulture);
            return Bad("T003", s.Span, $"{text} is not a whole number, and {ty} holds whole numbers", Stand(s.Span, rounded.TrimStart('-')));
        }
        var range = Range.Of(type);
        if (text.Length > 64 || !BigInteger.TryParse(text, CultureInfo.InvariantCulture, out var n) || n < range.Low || n > range.High) {
            var limit = BigInteger.Abs(negative ? range.Low : range.High).ToString(CultureInfo.InvariantCulture);
            return Bad("T002", s.Span, $"{text} is outside {ty}'s range, {range.Low} to {range.High}", Stand(s.Span, told is not null && negative && !range.Low.IsZero ? "-" + limit : limit));
        }
        return Constant(ty, n);
    }

    Expr Bad(string code, Span span, Message message, params Edit[] fix) {
        Error(code, span, message, fix);
        return UnknownValue;
    }

    /// <summary>A scalar constant from its value (an integer, a fixed's raw value, a bool's 0 or 1).</summary>
    static Literal Constant(Ty type, BigInteger value) => new(type, new[] { Literals.Bits(type.Scalar!, value) }) { Range = Range.Exactly(value) };

    /// <summary>The address of a text's bytes, kept once for the module; an empty text has none. What it says names it, so that another text changes nothing of what uses this one.</summary>
    Expr Text(string text) {
        if (text.Length == 0) { return Constant(Ty.Ptr, 0); }
        if (!strings.TryGetValue(text, out var name)) {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            name = $"{FunctionSymbol.Made}text{Digest.Of(bytes).ToString()[..16]}";
            strings.Add(text, name);
            module.Tables.Add(new Table(name, PType.Of(Kind.U8), bytes.Select(b => (UInt128)b).ToArray()));
        }
        return new SymbolAddress(name);
    }

    Expr String(Syntax s, Ty? want) {
        var text = s.Tree.TokenAt(s.First).Value!;
        if (want == Ty.Ptr) {
            Node(s.Span, "it takes the address of text");
            return Text(text + "\0");  // what the system's calls read ends with a zero
        }
        current.Effect |= Effect.Sim;
        return View(new Ty.View(Byte, false), Text(text), Number(System.Text.Encoding.UTF8.GetByteCount(text)));
    }

    /// <summary>Node code: raw memory, the host, foreign calls. A tick or shader may hold none of it.</summary>
    void Node(Span span, string what, bool beyond = false) {
        if (where is Where.Tick or Where.Migrate) {
            Outermost("E002", span);
            Error("E002", span, $"{what}, and simulation cannot reach raw memory, the host or foreign code", Stand(span, "0"));
        } else if (where == Where.Shader) {
            Outermost("E003", span);
            Error("E003", span, $"{what}, and shaders reach no memory; show it from state", Stand(span, "0"));
        }
        current.Node ??= what;
        current.Beyond ??= beyond ? (span, what) : null;
    }

    /// <summary>An address is refused with what it is for: where that is told, what was told of a part of it goes.</summary>
    void Outermost(string code, Span span) {
        if (node is { } told && told != span && span.Start <= told.Start && told.End <= span.End) {
            diagnostics.Retract(code, source, told);
            untold.RemoveAll(u => told.Start <= u.Start && u.End <= told.End);
        }
        node = span;
    }
    Span? node;

    /// <summary>
    /// What the type of a value says of the code that holds it, which every name and every expression passes: simulation has no floats, and a
    /// shader no type that a GPU has not. What is made from a value already refused is not refused again, and a bare number, which has nowhere
    /// to be mended, has its type from what stands beside it.
    /// </summary>
    void Held(Ty type, Span span, Span? mend, Func<PType, string> fix) {
        Touch(type, span, current);
        var shader = where == Where.Shader;
        if (mend is not { } at || !shader && where is not (Where.Tick or Where.Migrate) || span.Start <= refused.Start && refused.End <= span.End
            || type.Leaves.FirstOrDefault(l => shader ? l.Kind is not (Kind.Bool or Kind.I32 or Kind.U32 or Kind.Float32) : l.IsFloat) is not { } leaf) {
            return;
        }
        refused = span;
        Error(shader ? "E003" : "E001", span, shader ? $"this is {leaf}, and shaders have bool, i32, u32 and float32 only" : Floating, Replace(at, fix(leaf)));
    }

    const string Floating = "simulation uses no floats: a float may reach only presentation, and a tick presents nothing; use fixed64, or compute it in the pass";

    /// <summary>The last value that Held refused.</summary>
    Span refused = Span.At(-1);

    // Look through operations whose result and operands share a number type, before folding any operand.
    enum Bare { Whole, Fraction, Typed }

    static Bare Numbers(Syntax s) => s.Kind switch {
        SyntaxKind.Number => Lexer.DigitsOf(s.Text) < s.Text.Length ? Bare.Typed : s.Text.Contains('.') ? Bare.Fraction : Bare.Whole,
        SyntaxKind.Dotted => Bare.Whole,
        SyntaxKind.Invoke when s.Nodes.Count > 0 && (s.Nodes[0].Kind == SyntaxKind.Dotted || s.Nodes[0] is { Kind: SyntaxKind.Name, Text: "bits" }) => Bare.Whole,
        SyntaxKind.Group when s.Nodes.Count > 1 => s.Nodes.Max(Numbers) == Bare.Typed ? Bare.Typed : Bare.Fraction,
        SyntaxKind.Group or SyntaxKind.Unary or SyntaxKind.Binary when s.Nodes.Count > 0 && !s.Has("not") => s.Nodes.Max(Numbers),
        SyntaxKind.Conditional when s.Nodes.Count == 3 => s.Nodes.Skip(1).Max(Numbers),
        SyntaxKind.Invoke when ShortClamp(s) => Bare.Typed,
        SyntaxKind.Invoke when s.Nodes.Count > 0 && s.Nodes[0].Kind == SyntaxKind.Name && s.Nodes[0].Text is "min" or "max" or "abs" or "clamp" or "wrap" or "sat"
            => ArgumentsOf(s).Select(a => Numbers(a.Value)).DefaultIfEmpty(Bare.Typed).Max(),
        _ => Bare.Typed,
    };

    /// <summary>Whether a decimal stands among bare numbers: a vector of whole ones has none.</summary>
    static bool Divided(Syntax s) => s.Kind == SyntaxKind.Number ? Numbers(s) == Bare.Fraction : Numbers(s) == Bare.Fraction && s.Nodes.Any(Divided);

    static bool Flexible(Syntax s) => Numbers(s) != Bare.Typed;

    /// <summary>The parts of an expression that have one number type with it, or null where it has none but its own.</summary>
    static IEnumerable<Syntax>? Alike(Syntax s) => s.Kind switch {
        SyntaxKind.Group or SyntaxKind.Unary when s.Nodes.Count > 0 && !s.Has("not") => s.Nodes,
        SyntaxKind.Binary when s.Operator is { Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash } => s.Nodes,
        SyntaxKind.Conditional when s.Nodes.Count == 3 => s.Nodes.Skip(1),
        SyntaxKind.Invoke when s.Nodes.Count > 0 && s.Nodes[0] is { Kind: SyntaxKind.Name, Text: "min" or "max" or "abs" or "clamp" } => ArgumentsOf(s).Select(a => a.Value),
        _ => null,
    };

    /// <summary>Whether a bare or a whole number multiplies what has another type: then the product of it and a unit64 is a fixed64 where one is wanted.</summary>
    bool Scales(Syntax s) => Alike(s)?.ToList() is { } parts
        && (s is { Kind: SyntaxKind.Binary, Operator.Kind: TokenKind.Star } && !parts.All(Flexible) && parts.Any(p => Flexible(p) || Counts(p)) || parts.Any(Scales));

    /// <summary>Whether an expression is a whole number by its names.</summary>
    bool Counts(Syntax s) => s.Kind == SyntaxKind.Name ? (Find(s.Text)?.Type ?? Own(s))?.Pir is { IsInt: true }
        : Alike(s)?.ToList() is { } parts ? parts.Any(Counts) && parts.All(p => Flexible(p) || Counts(p)) : !Flexible(s) && Own(s)?.Pir is { IsInt: true };

    /// <summary>Whether something in an expression is a fixed64, which makes all of it one.</summary>
    bool HoldsFixed64(Syntax s) {
        if (Flexible(s)) return false;
        if (Alike(s) is not { } parts) return Own(s)?.Pir?.Kind == Kind.Fixed64;
        if (s.Kind != SyntaxKind.Conditional) return parts.Any(HoldsFixed64);
        // What an arm reads may be proved by the condition alone.
        var (condition, saved) = (Quietly(s.Nodes[0], Ty.Bool), flow);
        var any = false;
        foreach (var (arm, truth) in new[] { (s.Nodes[1], true), (s.Nodes[2], false) }) {
            flow = saved.Clone();
            if (condition.Type == Ty.Bool) Narrow(condition, truth);
            any = any || HoldsFixed64(arm);
        }
        flow = saved;
        return any;
    }

    /// <summary>What a place wants of operands that share a type: where it says nothing and one of them is a fixed64, that, so that 0.5 * u beside it is one too.</summary>
    Ty? Shared(Ty? want, params IEnumerable<Syntax> parts) => want is null && parts.Any(Scales) && parts.Any(HoldsFixed64) ? Ty.Fixed64 : want;

    static Ty ElementOf(Ty type) => type.Pir is { IsVector: true } v ? new Ty.Plain(v.Element) : type;

    /// <summary>A tuple: a vector from numbers and shorter vectors, joined in order.</summary>
    Expr Tuple(Syntax s, Ty? want, bool clamp = false) {
        if (want is Ty.Record { Name: Given } given) {
            if (s.Nodes.Count != given.Members.Count) {
                return Bad("T018", s.Span, $"this stage gives {string.Join(", ", given.Members.Select(m => $"{m.Name}: {m.Type}"))}, and here are {s.Nodes.Count} values", Stand(s.Span, $"({string.Join(", ", given.Members.Select(m => Zero(m.Type)))})"));
            }
            var each = s.Nodes.Zip(given.Members, (n, m) => Unwrapped(() => Coerce(Bind(n, m.Type), m.Type, n.Span))).ToArray();
            return each.Any(e => e.Type.IsUnknown) ? UnknownValue : new Build(given, each);
        }
        var target = want?.Pir is { IsVector: true } v ? v : null;
        want = Shared(want, s.Nodes);
        var element = want?.Pir is { } t && (t.IsVector || t.IsNumeric) ? new Ty.Plain(t.Element) : null;
        if (element is null) {
            // Nothing outside says: the first part that is not a bare number does.
            foreach (var n in s.Nodes) {
                var own = Own(n);
                if (own?.Pir is { } p && (element is null || p.IsFixed)) {
                    element = new Ty.Plain(p.Element);
                    if (!p.IsInt || where == Where.Shader || InFloats) break;  // beside a fixed number a whole one is a number too
                }
                // What is refused already says none, and the others are not told of it.
                if (own is { IsUnknown: true }) want = own;
            }
            if (element?.Pir is { IsInt: true } && where != Where.Shader && !InFloats && s.Nodes.Any(n => Flexible(n) && Divided(n))) element = (Ty.Plain)Ty.Fixed64;
            var lone = element is not null ? element : want is null ? Unsettled(s.Nodes) : InFloats ? Ty.Float32 : Ty.Fixed64;
            if (lone.IsUnknown) {
                return UnknownValue;
            }
            element = (Ty.Plain)lone;
        }
        var parts = new List<Expr>();
        var lanes = 0;
        foreach (var n in s.Nodes) {
            var lane = want is Ty.Plain { Limits: not null } ranged ? ranged.Lane : element;
            var e = clamp ? ClampTo(s, n, lane) : Bind(n, lane);
            if (e.Type.IsUnknown) {
                return UnknownValue;
            }
            e = AsNumber(e, element.Type, n.Span);
            if (e.Type.IsUnknown) return UnknownValue;
            if (e.Type.Pir is not { } p || p.Element != element.Type) {
                return Bad("T001", n.Span, $"this part is {e.Type}, and the vector holds {element}", Convert(n.Span, e.Type, element, n.Text));
            }
            parts.Add(e);
            lanes += p.Lanes;
        }
        var need = target?.Lanes ?? lanes;
        if (want is Ty.Record r) {
            return Bad("T001", s.Span, $"{r.Name} is a struct; name its members", Stand(s.Span, Zero(r)));
        }
        if (lanes != need || lanes is < 2 or > 4) {
            var goal = Math.Clamp(need, 2, 4);
            return Bad("T004", s.Span, $"{(target is null ? "a vector" : want!.ToString())} has {(target is null ? "2 to 4" : need)} values, and this has {lanes}",
                lanes < goal ? Insert(s.Span.End - (s.Text.EndsWith(')') ? 1 : 0), string.Concat(Enumerable.Repeat(s.Nodes.Count == 0 ? "0, " : ", 0", goal - lanes)).TrimEnd(' ', ',')) : Stand(s.Span, Zero(new Ty.Plain(PType.Vec(element.Type.Kind, goal)))));
        }
        var vector = Vector(new Ty.Plain(PType.Vec(element.Type.Kind, lanes)), parts);
        if (!element.Type.IsFixed) return vector;
        if (parts.FirstOrDefault(p => p.LongNumber is not null) is { } longPart) return vector with { LongNumber = longPart.LongNumber };
        if (!parts.Any(p => p.Exact is not null)) return vector;
        var pack = Formula.Join(null, [.. parts.Select(Formula.Of)]);
        return vector with { Exact = pack };
    }

    /// <summary>The type that an expression has by itself, learned without reporting or recording anything, or null where nothing in it says one.</summary>
    Ty? Own(Syntax s) {
        if (Flexible(s)) return null;
        var quiet = Quiet();
        var type = quiet.Bind(s, null).Type;
        return quiet.open ? null : type;
    }

    /// <summary>Whether two bare whole numbers hold a negative one, so that they need a signed type (spec/lang.md §4).</summary>
    bool EitherNegative(Syntax a, Syntax b) => new[] { a, b }.Any(s => Quietly(s, Ty.I128) is Literal { Range.High.Sign: < 0 });

    Expr Quietly(Syntax s, Ty? want) => Quiet().Bind(s, want);

    /// <summary>Whether nothing comes of what is bound but its type.</summary>
    bool quietly;

    /// <summary>A checker that knows what this one does and reports to no one.</summary>
    Checker Quiet(Diagnostics? to = null) {
        var quiet = new Checker(module.Syntax, to ?? new Diagnostics(), doors, module.Previous, null, broken) {
            where = where, flow = flow.Clone(), wrapping = wrapping, reachesOs = reachesOs, chosen = chosen,
            ahead = failing is null ? null : [], failing = failing, quietly = to is null,
        };
        (quiet.module.Answers, quiet.answered) = (module.Answers, answered);
        foreach (var (k, v) in declared) { quiet.declared[k] = v; }
        foreach (var (k, v) in types) { quiet.types[k] = v; }
        foreach (var (k, v) in module.Declarations) { quiet.module.Declarations[k] = v; }
        quiet.making.UnionWith(making);
        quiet.read.UnionWith(reading);
        quiet.reading.UnionWith(reading);
        foreach (var (k, v) in constants) { quiet.constants[k] = v; }
        foreach (var (k, v) in constantValues) { quiet.constantValues[k] = v; }
        foreach (var (k, v) in tables) { quiet.tables[k] = v; }
        foreach (var (k, v) in tableTypes) { quiet.tableTypes[k] = v; }
        foreach (var (k, v) in wide) { quiet.wide[k] = v; }
        foreach (var (k, v) in functions) { quiet.functions[k] = v; }
        foreach (var (k, v) in generics) { quiet.generics[k] = v; }
        foreach (var (k, v) in externals) { quiet.externals[k] = v; }
        foreach (var (k, v) in locals) { quiet.locals[k] = v; }
        foreach (var (k, v) in shownAs) { quiet.shownAs[k] = v; }
        quiet.module.Fields.AddRange(module.Fields);
        quiet.module.Inputs.AddRange(module.Inputs);
        quiet.module.Numbers.AddRange(module.Numbers);
        quiet.module.Cells.AddRange(module.Cells);
        return quiet;
    }

    static Expr Vector(Ty.Plain type, List<Expr> parts) {
        if (parts.All(p => p is Literal)) {
            var range = parts.Select(p => p.Range).Aggregate((a, b) => a.Join(b));
            return new Literal(type, parts.SelectMany(p => ((Literal)p).Lanes).ToArray()) { Range = range };
        }
        return new Build(type, parts.ToArray()) { Range = parts.Select(p => p.Range).Aggregate((a, b) => a.Join(b)) };
    }

    // ---- names and members

    Expr Named(Syntax s, Ty? want) {
        var name = s.Text;
        if (want is Ty.View && TableView(s) is { } table) {
            return View(table.Type, table.At, table.Length);
        }
        switch (name) {
            case "true" or "false": return Constant(Ty.Bool, name == "true" ? 1 : 0);
            case "null":
                Node(s.Span, "it names an address");
                return Constant(Ty.Ptr, 0);
            case "old":
                return Bad("N007", s.Span, where == Where.Migrate ? "'old' is the previous state; read one of its fields" : "'old' is the previous state, which only a migrate reads", Stand(s.Span, "0"));
        }
        if (where == Where.Constant && counting is var (counter, now) && counter == name) {
            return Constant(Ty.U32, now);
        }
        if (Find(name) is { } v) {
            return ReadOf(v, s.Span);
        }
        if (name == PictureSize) {
            if (where != Where.Shader) {
                return Bad("E001", s.Span, $"{PictureSize} is how large the picture is, which only a pass's vertex and fragment know; give a function what it needs of it", Stand(s.Span, "0"));
            }
            drawn?.Sized = true;  // a quiet look records nothing
            return new ScreenSize();
        }
        if (name == HostHash || constants.ContainsKey(name)) {
            var value = name == HostHash ? UnknownValue : Constant(name, s.Span);
            Noted(s.Span, name == HostHash ? null : "", name, null, Uses.Reads);
            if (want is { IsBroken: true }) {
                return UnknownValue;
            }
            return name == HostHash || tables.ContainsKey(name) || wide.ContainsKey(name)
                ? Bad("T011", s.Span, $"'{name}' is a table; read one element", StandAt(s.Span.End, "[0]"))
                : where == Where.Shader && !unshown && !value.Type.IsUnknown && !Fits(value.Type) ? Unseen(s, value.Type) : value;
        }
        if (declared.TryGetValue(name, out var other)) {
            return Bad("N008", s.Span, $"'{name}' is {other.What}, not a value", functions.TryGetValue(name, out var f) && f.Parameters.Count == 0 ? Insert(s.Span.End, "()") : Stand(s.Span, "0"));
        }
        var near = Nearest.To(name, Visible());
        if (name == "none" && want is { IsUnknown: true }) {
            return UnknownValue;  // the place it goes to is refused already
        }
        if (name == "none") {
            if (want is { IsBroken: true } || current.Result.IsBroken) {
                return UnknownValue;  // what it stands for was refused, and that may have been a T?
            }
            return Bad("N001", s.Span, "nothing here may be none; it is what a T? begins as, and it stands after return. Whether a call has an answer says 'if let x = f() { ... }', or 'let x = f() else { ... }'", Stand(s.Span, "0"));
        }
        return Bad("N001", s.Span, new($"nothing is named '{name}' here" + (near is null ? "" : $"; did you mean '{near}'?")) { Name = name }, near is null ? Stand(s.Span, "0") : Replace(s.Span, near));
    }

    const string PictureSize = "screen_size";

    IEnumerable<string> Visible() => locals.Keys.Concat(constants.Keys).Concat(where is Where.Shader ? [PictureSize] : [])
        .Concat(where is Where.Tick ? module.Fields.Select(f => f.Variable.Name).Concat(module.Inputs.Select(i => i.Name)) : [])
        .Concat(where is Where.Tick or Where.Shader ? module.Numbers.Select(n => n.Variable.Name) : []);

    Variable? Find(string name) => locals.TryGetValue(name, out var v) ? v
        : module.Fields.FirstOrDefault(f => f.Variable.Name == name)?.Variable ?? module.Inputs.FirstOrDefault(i => i.Name == name)
            ?? (constants.ContainsKey(name) ? null : module.Numbers.FirstOrDefault(n => n.Variable.Name == name).Variable);

    static Place Whole(Variable v) => new(v, 0, v.Type.Leaves.Count(), -1, v.Type);

    Expr ReadOf(Variable v, Span span) {
        Local(v, span);
        if (v.Type.IsUnknown) {
            return UnknownValue;
        }
        if (shownAs.TryGetValue(v, out var place)) {
            return ShownAt(span, span, place);
        }
        if (v.Kind == VariableKind.State && v.Type.InPlace && (where == Where.Tick || writing == span)) {
            Noted(span, "", "state", v.Name, Uses.Reads);
            return Through(v.Type, new StateAddress(v), writing != span);
        }
        if (v.Kind is VariableKind.State or VariableKind.Input && where != Where.Tick || v.Kind == VariableKind.Number && where is not (Where.Tick or Where.Shader)) {
            return OutOfReach(v, span);
        }
        if (v.Kind == VariableKind.Number) {
            Noted(span, "", v.Name, null, Uses.Reads);
            if (where == Where.Shader && !Fits(v.Type)) {
                return Bad("E003", span, $"this is {v.Type}, and shaders have bool, i32, u32 and float32 only; show it", Replace(span, $"shown({v.Name})"));
            }
        }
        if (v.Kind is VariableKind.State or VariableKind.Input) {
            Noted(span, "", v.Kind == VariableKind.State ? "state" : v.Name, v.Kind == VariableKind.Input ? null : v.Name, Uses.Reads);
        }
        if (v.Kind == VariableKind.Input && v.Type.InPlace) {
            return Through(v.Type, new Read(new Place(v, 0, 1, -1, Ty.Ptr)), true);
        }
        if (v.Kind == VariableKind.Local && !flow.Assigned(v)) {
            return Bad("A001", span, $"'{v.Name}' is read before it has a value on every path", StandAt(v.Span.End + DeclaredTypeLength(v), $" = {Zero(v.Type)}"));
        }
        return v.Type is not Ty.Ref r ? ReadPlace(Whole(v)) : new Read(Whole(v)) { At = span } is var at && module.Raw ? Remembered(r.Target, at, span) : Through(r.Target, at, false);
    }

    /// <summary>How far past a variable's name its declared type reaches, so a fix can add a value after it.</summary>
    int DeclaredTypeLength(Variable v) => declaredTypes.TryGetValue(v, out var end) ? end - v.Span.End : 0;

    readonly Dictionary<Variable, int> declaredTypes = [];

    /// <summary>A place in memory, as the expression that reads it.</summary>
    Expr Remembered(Ty type, Expr at, Span span) {
        Node(span, "it reads memory");
        return new MemoryRead(type, at);
    }

    static Expr Past(Expr at, long bytes) => bytes == 0 ? at : new Advance(at, Constant(Ty.U64, bytes));

    Expr ReadPlace(Place p) {
        var range = flow.Of(p);
        var read = new Read(p);
        return p.Type.Pir is null ? read : read with { Range = range };
    }

    /// <summary>State and inputs belong to the tick; each other place has its own way to them.</summary>
    Expr OutOfReach(Variable v, Span span) {
        var what = v.Kind == VariableKind.State ? "state" : "an input";
        switch (where) {
            case Where.Migrate when v.Kind == VariableKind.State:
                return Bad("N009", span, $"a migrate reads the previous state, through 'old', not the state it is making", Insert(span.Start, "old."));
            case Where.Shader when v.Kind == VariableKind.State:
                return Bad("E005", span, $"a shader reads state only as it was shown; '{v.Name}' is live state", v.Type.InPlace ? Stand(span, "0") : Replace(span, $"shown({v.Name})"));
            case Where.Function: {
                var name = Fresh(v.Name);
                var open = current.Syntax.Child(SyntaxKind.Parameters)?.Token(TokenKind.OpenParen);
                if (open is { } o && v.Type is not Ty.Record) {
                    return Bad("N009", span, $"a function sees its parameters, not {what}; pass '{v.Name}' in", Insert(o.End, $"{name}: {v.Type}{(current.Parameters.Count > 0 ? ", " : "")}"), Replace(span, name));
                }
                break;
            }
            case not Where.Migrate when v.Kind == VariableKind.Number:
                return Bad("N009", span, $"'{v.Name}' is what the world gives an instance, and a length, a range or a constant is one for all of them. Take the most there can be here, and let begin and tick go by the number, as with input count: u32 in 0..=12 = 6",
                    Stand(span, v.Type is Ty.Plain { IsWhole: true } ? $"{v.Type.Domain.High}" : Zero(v.Type)));
        }
        return Bad("N009", span, $"'{v.Name}' is {what}, which only the tick reads", Stand(span, Zero(v.Type)));
    }

    int passBodyAt;

    Expr Selected(Syntax s) {
        if (s.Nodes.Count == 0 || s.Token(TokenKind.Name) is not { } member) {
            return UnknownValue;
        }
        var name = s.TextOf(member);
        if (s.Nodes[0] is { Kind: SyntaxKind.Name, Text: "old" } && where == Where.Migrate) {
            return Old(name, member.Span);
        }
        if (making.Count > 0 && s.Nodes[0].Text is var own && making.Contains(own) && module.Declarations[own].Kind == SyntaxKind.Enum) {
            return Bad("N006", s.Span, $"'{own}' takes a number from itself; state the number", Stand(s.Span, "0"));
        }
        if (TypeNamed(s.Nodes[0]) is { } type) {
            return ValueOf(type, name, member.Span, s.Span);
        }
        if (ModuleNamed(s.Nodes[0])) {
            return Imported(s.Nodes[0].Text, s.Nodes[0].Span, Stand(s.Span, "0")) is { } face ? Exported(face, name, member.Span, s.Span) : UnknownValue;
        }
        var from = BindPlace(s.Nodes[0], null);
        return Member(from, name, member.Span, s.Span);
    }

    /// <summary>The type an expression names, such as <c>Seat</c> or <c>Vk.SubmitInfo2</c>; null where it names none.</summary>
    Ty? TypeNamed(Syntax s) => s.Kind switch {
        SyntaxKind.Name => TypeNoted(s.Span, Own(s.Text, s.Span)),
        SyntaxKind.Select when s.Nodes is [{ Kind: SyntaxKind.Name } module] && s.Token(TokenKind.Name) is { } n && IsImport(module.Text) && doors.To(module.Text) is { } face => TypeNoted(n.Span, face.Type(s.TextOf(n))),
        _ => null,
    };

    Ty? TypeNoted(Span at, Ty? type) {
        if (type is not null) {
            Noted(at, type, null, Uses.Types);
        }
        return type;
    }

    /// <summary>A table's name, its own or an import's.</summary>
    Ty Tabled(Syntax s, string table, Span access) {
        var own = s.Kind == SyntaxKind.Name;
        if (own && s.Text == HostHash) Node(access, "it reads host_interface_hash");
        Noted(own ? s.Span : s.Token(TokenKind.Name)!.Value.Span, own ? s.Text == HostHash ? null : "" : s.Nodes[0].Text, own ? s.Text : s.TextOf(s.Token(TokenKind.Name)!.Value), null, Uses.Reads);
        return tableTypes.TryGetValue(table, out var type) ? type : new Ty.Plain(tables[table].Element);
    }

    /// <summary>Whether a constant is being read to be shown, and so may be of any type.</summary>
    bool unshown;
    Expr Unshown(Func<Expr> read) {
        unshown = true;
        var value = read();
        unshown = false;
        return value;
    }

    /// <summary>Whether an expression is a module's name and nothing this one has.</summary>
    bool ModuleNamed(Syntax s) => s.Kind == SyntaxKind.Name && s.Text is var name && (IsImport(name) && doors.To(name) is not null || (doors.Has(name) && name != module.Name && (!declared.TryGetValue(name, out var what) || what.What == "an import")));

    /// <summary><c>.shelf</c>: a name of the enum that is wanted here.</summary>
    Expr Dotted(Syntax s, Ty? want) {
        var name = s.Token(TokenKind.Name)!.Value;
        if (want is Ty.Enum e) {
            return ValueOf(e, s.TextOf(name), name.Span, s.Span);
        }
        if (want is { IsUnknown: true }) {
            return UnknownValue;
        }
        // The enums of this module, and those that its imports export, that have the name.
        var could = module.Declarations.Keys.Select(k => (Text: k, Type: Own(k, s.Span))).Concat(doors.Every.SelectMany(i => i.Types.Select(t => (Text: $"{t}", Type: (Ty?)t))))
            .Where(x => x.Type is Ty.Enum of && of.Find(s.TextOf(name)) is not null).Select(x => x.Text).Distinct().ToList();
        return Bad("T037", s.Span, want is null or Ty.Plain { Type.IsNumeric: true } ? $"nothing here says whose name {s.Text} is; write its enum before the dot" : $"{s.Text} is a name of an enum, and this is {want}",
            want?.Pir is { IsNumeric: false } || could.Count == 0 ? Stand(s.Span, want is null ? "0" : Zero(want)) : new Edit(Span.At(s.Span.Start), could[0], could.Count > 1 ? Trust.Suggestion : Trust.Fix));
    }

    /// <summary>Whether an expression is a name with its enum before it, as <c>At.shelf</c>: where the other side says the type, it goes without.</summary>
    bool Lengthy(Syntax s) => s.Kind == SyntaxKind.Select && s.Nodes.Count == 1 && TypeNamed(s.Nodes[0]) is Ty.Enum || s.Kind == SyntaxKind.Invoke && s.Nodes.Count > 0 && Lengthy(s.Nodes[0]);

    /// <summary>The value of an enum or a set that a name stands for.</summary>
    Expr ValueOf(Ty type, string name, Span span, Span all) {
        if (type is not Ty.Enum e) {
            return type.IsUnknown ? UnknownValue : Bad("N008", all, $"{type} is a struct, and its members belong to a value of it; {type}(p) is the one at an address", Stand(all, "0"));
        }
        if (e.Find(name) is { } value) {
            Noted(span, e, name, Uses.Reads);
            if (value.Of is { } of) {
                return Bad("T039", all, $"'{name}' holds {of}; write what, as in .{name}({Zero(of)}), or ask with match", Stand(Span.At(all.End), $"({Zero(of)})"));
            }
            if (e.Holds) {
                return Worded(e, e.Worded(value, []));
            }
            return new Literal(e, new[] { Literals.Bits(e.Whole, value.Number) }) { Range = Range.Exactly(value.Number) };
        }
        var near = Nearest.To(name, e.Values.Select(v => v.Name));
        return Bad("N010", span, new($"{e} has no '{name}'" + (near is null ? "" : $"; did you mean '{near}'?")) { Name = name }, near is null ? Stand(all, Zero(e)) : Replace(span, near));
    }

    /// <summary>A constant another module exports: its value, as if it stood here.</summary>
    Expr Exported(Doors.Door face, string name, Span span, Span all) {
        if (face.Constant(name) is { } c) {
            Noted(span, face.Module, name, null, Uses.Reads);
            return c.Type is Ty.Table ? Bad("T011", all, $"'{face.Module}.{name}' is a table; read one element", StandAt(all.End, "[0]"))
                : where == Where.Shader && !unshown && !Fits(c.Type) ? Bad("E003", all, $"this is {c.Type}, and shaders have bool, i32, u32 and float32 only; show it", Replace(all, $"shown({Text(all)})")) : Rebuilt(c.Type, new(c.Values));
        }
        if (name != "tick" && face.Function(name) is { } f) {
            return Bad("N008", all, $"'{face.Module}.{name}' is a function, not a value", f.Parameters.Count == 0 ? Insert(all.End, "()") : Stand(all, "0"));
        }
        return face.Type(name) is { } type ? Bad("N008", all, $"'{type}' is a type, not a value", Stand(all, Zero(type))) : NotExported(face, name, span, "constant", Stand(all, "0"));
    }

    Expr Old(string name, Span span) {
        if (module.Previous is not { } previous) {
            return UnknownValue;
        }
        var fields = previous.Root.Fields;
        var i = Enumerable.Range(0, fields.Count).FirstOrDefault(k => fields[k].Key == name, -1);
        if (i < 0) {
            var renamed = module.Fields.FirstOrDefault(f => f.Variable.Name == name)?.Was.FirstOrDefault(w => fields.Any(f => f.Key == w));
            var near = renamed ?? Nearest.To(name, fields.Select(f => f.Key));
            return Bad("N001", span, new($"the previous state has no field '{name}'" + (near is null ? "" : $"; did you mean '{near}'?")) { Name = name }, near is null ? Stand(new Span(span.Start - 4, span.End), "0") : Replace(span, near));
        }
        Noted(span, "", "state", name, Uses.Reads);
        var v = new Variable(name, Ty.FromLayout(fields[i].Type), VariableKind.Old, span, i);
        if (v.Type.InPlace) {
            return Through(v.Type, new StateAddress(v), true);
        }
        return v.Type.IsUnknown ? UnknownValue : ReadPlace(Whole(v));
    }

    // A reference to a large shared block may be used hundreds of times. Lay out each record once per check.
    readonly Dictionary<Ty.Record, Dictionary<string, (Ty Type, int Offset)>> placements = new(ReferenceEqualityComparer.Instance);

    Expr Member(Expr from, string name, Span span, Span all) {
        if (from.Type.IsUnknown) {
            return from;
        }
        if (from is ShownStruct { Place: var whole }) {
            return Inside(whole, name, span) is { } inside ? ShownAt(all, all, inside)
                : Bad("E007", span, $"{whole.Type} has no member '{name}'; it has {string.Join(", ", ((Ty.Record)whole.Type).Members.Select(m => m.Name))}", Stand(all, "0"));
        }
        if (from.Type is Ty.Owner o) {
            if (doors.To(o.Module) is not { } face) {
                return UnknownValue;
            }
            return face.Type("State") is Ty.Record shown ? Member(Through(shown, from, true), name, span, all)
                : Bad("N010", span, $"'{o.Module}' does not show its state; ask one of its functions, or write 'export state' there", Stand(all, "0"));
        }
        if (from.Type is Ty.Record r) {
            if (r.Find(name) >= 0) {
                Noted(span, r, name, Uses.Reads);
            }
            if (from is MemoryRead place) {
                if (!placements.TryGetValue(r, out var members)) {
                    var (_, _, offsets) = Measure.Struct((StructType)r.InMemory(), LayoutRule.State);
                    placements[r] = members = r.Members.Zip(offsets).ToDictionary(p => p.First.Name, p => (p.First.Type, p.Second), StringComparer.Ordinal);
                }
                if (members.TryGetValue(name, out var member)) {
                    return place.Viewed ? Through(member.Type, Past(place.At, member.Offset), place.Only) : Remembered(member.Type, Past(place.At, member.Offset), span);
                }
            }
            var i = r.Find(name);
            if (i < 0) {
                var names = r.Members.Select(m => m.Name).ToList();
                var near = Nearest.To(name, names);
                return Bad("N010", span, new($"{r.Name} has no member '{name}'; it has {string.Join(", ", names)}") { Name = name },
                    near is not null ? Replace(span, near) : names.Count > 0 ? Stand(span, names[0]) : Stand(all, "0"));
            }
            var leaf = r.Members.Take(i).Sum(m => m.Type.Leaves.Count());
            var type = r.Members[i].Type;
            return Part(from, type, leaf, type.Leaves.Count(), -1);
        }
        if (from.Type.Pir is { IsVector: true } v) {
            var lane = name is "x" or "y" or "z" or "w" ? "xyzw".IndexOf(name[0]) : -1;
            if (lane < 0 || lane >= v.Lanes) {
                return Bad("N010", span, new($"{from.Type} has no member '{name}'; it has {string.Join(", ", "xyzw"[..v.Lanes].ToCharArray())}") { Name = name }, Replace(span, "x"));
            }
            var scalar = ((Ty.Plain)from.Type).Lane;
            return from is MemoryRead vector ? vector.Viewed ? Through(scalar, Past(vector.At, lane * Measure.Of(scalar.InMemory(), LayoutRule.State).Size), vector.Only) : Remembered(scalar, Past(vector.At, lane * Measure.Of(scalar.InMemory(), LayoutRule.State).Size), span)
                : Part(from, scalar, 0, 1, lane);
        }
        if (from.Type == Ty.Host) {
            return Bad("N008", all, "a host entry is called, not read", Insert(all.End, "()"));
        }
        if (from.Type is Ty.Enum { Optional: true } kept) {
            return Bad("T032", span, $"this is {kept}, and may be none; take it out first, as in 'if let x = {Text(new Span(all.Start, span.Start - 1))} {{ ... }}'", Stand(all, "0"));
        }
        return Bad("N010", span, $"{from.Type} has no members", Replace(all, Text(new Span(all.Start, span.Start - 1))));
    }

    Expr Part(Expr from, Ty type, int leaf, int count, int lane) {
        if (from is Read { Place: var p }) {
            return ReadPlace(new Place(p.Root, p.Leaf + leaf, count, lane, type));
        }
        if (from is Literal l && lane >= 0) {
            return new Literal(type, new[] { l.Lanes[lane] }) { Range = Known(type, l.Lanes[lane]) };
        }
        var pick = new Pick(type, from, leaf, count, lane);
        return lane >= 0 ? pick with { Range = from.Range } : pick;
    }

    static Range Known(Ty type, UInt128 bits) => type.Scalar is { IsFloat: false } t ? Range.Exactly(Literals.Value(t, bits)) : default;

    Expr Element(Syntax s) {
        if (where == Where.Shader && Constants(s) is { } shown) {
            return shown.Type.IsUnknown ? UnknownValue : Fits(shown.Type) ? ShownAt(s.Span, s.Span, shown) : Unseen(s, shown.Type);
        }
        if (s.Nodes.Count < 2) {
            return UnknownValue;
        }
        var name = s.Nodes[0].Kind == SyntaxKind.Name ? s.Nodes[0].Text : "";
        if ((ResolveTable(name, s.Nodes[0].Span) ?? ImportedTable(s.Nodes[0])) is not { } table) {
            if (ResolveWide(s.Nodes[0]) is var (table_, rows)) {
                return Row(s, table_, rows);
            }
            var from = BindPlace(s.Nodes[0], null);
            if (from is MemoryRead { Type: Ty.Array array, Viewed: false } place && failing is null) {
                return Indexed(s, place, array);
            }
            if (See(from) is { } view) {
                return ElementOf(s, view);
            }
            return from.Type.IsUnknown ? from : Bad("T020", s.Span, $"an index needs a table, array or view, but this is {from.Type}", Stand(s.Span, s.Nodes[0].Text));
        }
        var at = Index(s, table.Values.Count);
        if (at.Type.IsUnknown) return at;
        var ty = Tabled(s.Nodes[0], table.Name, s.Span);
        if (where == Where.Constant && at is Literal known && table.Values is var all) {
            var bits = all[(int)known.Range.Low];
            return new Literal(ty, new[] { bits }) { Range = table.Element.IsFloat ? default : Range.Exactly(Literals.Value(table.Element, bits)) };
        }
        current.OutsideGpu ??= (s.Span, "a table");
        var read = new TableRead(ty, table.Name, at);
        return table.Element.IsFloat ? read : read with { Range = table.Values.Select(v => Range.Exactly(Literals.Value(table.Element, v))).Aggregate((a, b) => a.Join(b)) };
    }

    /// <summary>A struct that is shown as a value, where a shader has each of its members as it is.</summary>
    Expr Whole(Span span, ShownPlace place) => place.Type is not Ty.Record r ? ShownAt(span, span, place)
        : new Build(r, r.Members.Select(m => Whole(span, Inside(place, m.Name, span)!)).ToArray());

    /// <summary>Whether a shader has a type as it is.</summary>
    static bool Fits(Ty type) => type is not Ty.Enum && type.Leaves.All(l => l.Kind is Kind.Bool or Kind.I32 or Kind.U32 or Kind.Float32);

    /// <summary>A constant that a shader has only as it is shown.</summary>
    Expr Unseen(Syntax s, Ty type) =>
        Bad("E003", s.Span, $"this is {type}, and shaders have bool, i32, u32 and float32 only; show it", Replace(s.Span, $"shown({s.Text})"));

    /// <summary>An element of a table of vectors or structs, from the numbers that it has in the table's columns.</summary>
    Expr Row(Syntax s, string name, Wide table) {
        var at = Index(s, table.Count);
        if (at.Type.IsUnknown) return at;
        Tabled(s.Nodes[0], name, s.Span);
        if (where == Where.Constant && at is Literal known) {
            return Rebuilt(table.Element, new(table.At((int)known.Range.Low)));
        }
        current.OutsideGpu ??= (s.Span, "a table");
        return Once(at, i => {
            var columns = new Queue<Table>(table.Columns);
            Expr Number(Ty type) {
                var c = columns.Dequeue();
                var read = new TableRead(type, c.Name, i);
                return c.Element.IsFloat || c.Element.Kind == Kind.Bool ? read : read with { Range = c.Values.Select(v => Range.Exactly(Literals.Value(c.Element, v))).Aggregate((a, b) => a.Join(b)) };
            }
            Expr Whole(Ty type) => type switch {
                { IsUnknown: true } => UnknownValue,  // refused where it is named, and without a column
                Ty.Record r => new Build(r, r.Members.Select(m => Whole(m.Type)).ToArray()),
                Ty.Plain { Type.IsVector: true } v => Enumerable.Range(0, v.Type.Lanes).Select(_ => Number(v.Lane)).ToArray() is var lanes
                    ? new Build(v, lanes) { Range = v.Type.IsFloat ? default : lanes.Select(l => l.Range).Aggregate((a, b) => a.Join(b)) } : UnknownValue,
                Ty.Enum { Held: null } e => new Build(e, e.WordTypes.Select(w => Number(new Ty.Plain(w))).ToArray()),
                _ => Number(type),
            };
            return Whole(table.Element);
        });
    }

    /// <summary>An element of an array in memory, by an index proved inside it.</summary>
    Expr Indexed(Syntax s, MemoryRead place, Ty.Array array) {
        var at = Index(s, array.Count);
        return at.Type.IsUnknown ? at : Remembered(array.Element, new Advance(place.At, at, new Ty.View(array.Element, false).Stride), s.Span);
    }

    Expr Index(Syntax s, int count) {
        asked = true;
        var at = Unwrapped(() => Bind(AsItIs(s.Nodes[1]), Ty.U32));
        if (at.Type.IsUnknown) {
            return at;
        }
        if (at.Type.Scalar is not { IsInt: true } t) {
            return Bad("T001", s.Nodes[1].Span, $"an index must be a whole number, but this is {at.Type}", at.Type is Ty.Enum e ? Convert(s.Nodes[1].Span, e, e.Number, s.Nodes[1].Text) : Stand(s.Nodes[1].Span, "0"));
        }
        var last = count - 1;
        if (!at.Range.Within(new Range(0, last))) {
            var text = s.Nodes[1].Text;
            return Bad("R005", s.Nodes[1].Span, $"this index is proved only to lie from {at.Range.Low} to {at.Range.High}, and '{s.Nodes[0].Text}' has elements 0 to {last}",
                Stand(s.Nodes[1].Span, at.Type.Pir!.Width > 32 || s.Nodes[1].Kind == SyntaxKind.Binary ? "0" : t.IsSigned ? $"clamp({text}, 0, {last})" : $"min({text}, {last})"));
        }
        return t.Width > 64 ? In(at, Ty.U64) : at;
    }

    /// <summary>A place in memory that a name or a struct over an address begins, for what takes the place and not its value.</summary>
    MemoryRead? PlaceOf(Syntax s) => InMemory(s) && Unwrapped(() => BindPlace(s, null)) is MemoryRead m ? m : null;

    /// <summary>The name or expression before all the indices and members.</summary>
    static Syntax RootOf(Syntax s, bool slices = false) {
        var root = s;
        // A slice may give a writable view, but is never itself an assignment target.
        while ((root.Kind is SyntaxKind.Select or SyntaxKind.Element || slices && root.Kind == SyntaxKind.Part) && root.Nodes.Count > 0) {
            root = root.Nodes[0];
        }
        return root;
    }

    bool InMemory(Syntax s) {
        var root = RootOf(s);
        return root.Kind == SyntaxKind.Name ? locals.TryGetValue(root.Text, out var v) && v.Type is Ty.Ref or Ty.View : root.Kind == SyntaxKind.Invoke && TypeNamed(root.Nodes[0]) is Ty.Record;
    }

    /// <summary>Whether what should be a place or a type rests on something refused, here or in the module it is of: that is told once.</summary>
    bool Unsaid(Syntax s) => s.Kind == SyntaxKind.Name && (declared.ContainsKey(s.Text) || Find(s.Text) is not null) ? locals.TryGetValue(s.Text, out var v) && v.Type.IsUnknown : Unwrapped(() => BindPlace(s, null)).Type.IsUnknown;

    /// <summary>Whether a place begins with a name that is nothing here, which is told then and not what the place should be.</summary>
    bool Nothing(Syntax s) => RootOf(s) is { Kind: SyntaxKind.Name } root && Find(root.Text) is null && !declared.ContainsKey(root.Text) && Unwrapped(() => Bind(root, null)).Type.IsUnknown;

    T Unwrapped<T>(Func<T> bind) => WithWrapping(false, bind);
    T WithWrapping<T>(bool wrap, Func<T> bind) {
        var saved = wrapping;
        wrapping = wrap;
        var value = bind();
        wrapping = saved;
        return value;
    }

    /// <summary>A reference to the struct that a name holds in a place.</summary>
    HeldPlace Held(Expr at, Ty.Enum of, Ty.Value name, Span span, string text) {
        ends = true;
        return new HeldPlace(new Ty.Ref((Ty.Record)name.Of!), Past(at, of.Placed.Room), of, text, span);
    }

    /// <summary>Whether the code being checked names what an enum holds, so that such names have to be followed to their end.</summary>
    bool ends;

    // ---- operators

    Expr Unary(Syntax s, Ty? want, bool saturate = false) {
        if (s.Nodes.Count == 0 || s.Operator is not { } op) {
            return UnknownValue;
        }
        var inner = s.Nodes[0];
        if (s.Has("not")) {
            var b = Coerce(Bind(inner, Ty.Bool), Ty.Bool, inner.Span);
            return b.Type.IsUnknown ? b : b is Literal l ? Constant(Ty.Bool, 1 - (BigInteger)l.Lanes[0]) : new Apply(Ty.Bool, UnaryOp.Not, b);
        }
        if (op.Kind == TokenKind.Ampersand) {
            // Bound once: an index may call something, which an else has run already when it is bound.
            var held = where == Where.Tick && RootOf(inner) is { Kind: SyntaxKind.Name } root && Find(root.Text) is { Kind: VariableKind.State } field ? field : null;
            var passed = inner.Kind is SyntaxKind.Name or SyntaxKind.Part or SyntaxKind.Select or SyntaxKind.Element && !(inner.Kind == SyntaxKind.Name && !locals.ContainsKey(inner.Text) && held is not { Type.InPlace: true }) ? Unwrapped(() => BindPlace(inner, null, writable: true)) : PlaceOf(inner);
            if (passed is not null && See(passed) is { } seen) {
                Turned(inner, Uses.Addresses);
                return seen.Type.Writes ? passed.Type is Ty.View ? passed : View(seen.Type, After(seen.First, seen.At), seen.Length) : Bad("N011", s.Span, $"{seen.Type} only reads; leave out the '&'", Replace(s.Span, inner.Text));
            }
            if ((InMemory(inner) || held is not null || RootOf(inner).Kind == SyntaxKind.Invoke) && passed is MemoryRead { Type: Ty.Record target } place) {
                if (place.Only) {
                    return Bad("N011", s.Span, $"'{inner.Text}' was reached through a view that only reads, and a reference writes", Stand(s.Span, inner.Text));
                }
                Turned(inner, Uses.Addresses);
                return new Retyped(new Ty.Ref(target), place.At);
            }
            if (passed is MemoryRead { Type: Ty.Enum { Holds: true } kept, Only: var only } m) {
                if (only) {
                    return Bad("N011", s.Span, $"'{inner.Text}' was reached through a view that only reads, and a reference writes", Stand(s.Span, inner.Text));
                }
                if (!kept.Optional) {
                    return Bad("T026", s.Span, $"{kept} is asked by match: 'match &{inner.Text} {{ ... }}', whose arms name what is there", Stand(s.Span, inner.Text));
                }
                if (kept.Some.Of is not Ty.Record there) {
                    return Bad("T026", s.Span, $"what is there is {kept.Some.Of} and no struct, so take it by its value, and assign '{inner.Text}' whole", Replace(s.Span, inner.Text));
                }
                Turned(inner, Uses.Addresses);
                return Once(m.At, at => new Build(new Ty.Maybe(new Ty.Ref(there)), new Expr[] { Held(at, kept, kept.Some, s.Span, inner.Text), new Comparison(Cmp.Ne, m with { Type = kept.Number, At = at }, Constant(kept.Number, 0)) }));
            }
            if (held is { Type: Ty.Enum { Holds: true } }) {
                return Bad("T026", s.Span, $"'{inner.Text}' lies in no array, so take what it holds by its value, and assign {held.Name} whole", Replace(s.Span, inner.Text));
            }
            if (held is { Type: Ty.Record { InPlace: false } }) {
                return Bad("T026", s.Span, $"'{inner.Text}' is passed by its value, and a function gives the new one back: {held.Name} = ...; only what lies in an array, or has one in it, is changed where it stands", Stand(s.Span, inner.Text));
            }
            if (IsOwnState(s)) {
                return Bad("T036", s.Span, "&state is this module's own state, given to a function that takes &State", Stand(s.Span, "0"));
            }
            return Unsaid(inner) ? UnknownValue : Bad("T026", s.Span, "'&' refers to a struct in memory: a reference, one of its struct members, or a struct over an address", Stand(s.Span, inner.Text));
        }
        if (op.Kind == TokenKind.Minus && inner.Kind == SyntaxKind.Number) {
            return Number(inner, want, true);
        }
        if (op.Kind == TokenKind.Tilde && Typeless(s, "~", want) is { } none) {
            return none;
        }
        var a = Bind(inner, want);
        if (a.Type.IsUnknown) {
            return a;
        }
        if (op.Kind == TokenKind.Tilde && a.Type is Ty.Enum { Set: true } bits) {
            return a is Literal known ? Bits(bits, (UInt128)Range.Of(bits.Whole with { Kind = Unsigned(bits.Whole.Kind) }).High ^ known.Lanes[0]) : new Apply(a.Type, UnaryOp.Not, a);
        }
        if (op.Kind == TokenKind.Tilde) {
            return a.Type.Pir is { IsInt: true } ? new Apply(a.Type, UnaryOp.Not, a)
                : Bad("T006", s.Span, $"'~' flips a whole number's bits, and this is {a.Type}", Replace(s.Span, a.Type == Ty.Bool ? $"not {inner.Text}" : inner.Text));
        }
        if (a.Type.Pir is not { } t || !t.IsNumeric) {
            return Bad("T006", s.Span, $"'-' takes a number, and this is {a.Type}", Replace(s.Span, inner.Text));
        }
        if (t.IsInt) {
            var zero = Constant(new Ty.Plain(t.Element), 0);
            if (saturate && !t.IsSigned) return Least(s, Arith.Min, a, zero, inner, inner);
            return Arithmetic(Arith.Sub, zero, saturate ? Symmetric(a, inner) : a, inner.Span, inner.Span, s.Span, Mode.Proved);
        }
        var neg = new Apply(a.Type, UnaryOp.Neg, a);
        return t.IsFixed ? LongNumber(a) ?? Exact(neg, Formula.Of(a).Unary(false), inner.Span, a.Type) : neg;
    }

    static Kind Unsigned(Kind k) => k switch { Kind.I8 => Kind.U8, Kind.I16 => Kind.U16, Kind.I32 => Kind.U32, Kind.I64 => Kind.U64, _ => k };

    /// <summary>A set's constant from its bits.</summary>
    static Literal Bits(Ty.Enum type, UInt128 bits) => new(type, new[] { bits }) { Range = Range.Exactly(Literals.Value(type.Whole, bits)) };

    static Literal Fixeds(Ty type, IEnumerable<long> raw) {
        var t = type.Pir!;
        var values = raw.ToList();
        return new Literal(type, values.Select(v => Literals.Bits(t, v)).ToArray()) {
            Range = values.Select(v => Range.Exactly(v)).Aggregate((a, b) => a.Join(b)),
        };
    }

    static Arith? ArithOf(TokenKind k) => k switch {
        TokenKind.Plus => Arith.Add, TokenKind.Minus => Arith.Sub, TokenKind.Star => Arith.Mul, TokenKind.Slash => Arith.Div, TokenKind.Percent => Arith.Rem,
        TokenKind.Ampersand => Arith.And, TokenKind.Pipe => Arith.Or, TokenKind.Caret => Arith.Xor, TokenKind.ShiftLeft => Arith.Shl, TokenKind.ShiftRight => Arith.Shr,
        _ => null,
    };

    static Cmp? CompareOf(TokenKind k) => k switch {
        TokenKind.Equal => Cmp.Eq, TokenKind.NotEqual => Cmp.Ne, TokenKind.Less => Cmp.Lt, TokenKind.LessEqual => Cmp.Le, TokenKind.Greater => Cmp.Gt, TokenKind.GreaterEqual => Cmp.Ge,
        _ => null,
    };

    /// <summary>Binds two operands, each number taking its type from the other side.</summary>
    /// <summary>
    /// Two sides of which the second says the type of the first. Before an else, a call goes ahead where it is bound, so there the type is asked of a checker
    /// that records nothing, and both are bound in the order in which they run.
    /// </summary>
    (Expr A, Expr B) Backwards(Syntax second, Ty? want, Func<Ty, Expr> first) {
        if (ahead is null || quietly) {
            var known = Bind(second, want);
            return (known.Type.IsUnknown ? UnknownValue : first(known.Type), known);
        }
        var quiet = Quiet();
        quiet.asItIs = new(asItIs);
        var type = quiet.Bind(second, want).Type;
        return (type.IsUnknown ? UnknownValue : first(type), Bind(second, want));
    }

    (Expr A, Expr B) Pair(Syntax l, Syntax r, Ty? want, Arith? operation = null, bool asItIs = false) {
        var product = operation == Arith.Mul;
        Ty Hint(Ty t) => product && t.Pir?.Kind == Kind.Unit64 && want?.Pir?.Kind == Kind.Fixed64 ? Ty.Fixed64 : ElementOf(t);
        var (left, right) = (Numbers(l), Numbers(r));
        var wanted = want;
        if (!product) want = Shared(want, l, r);
        if (Lengthy(l) != Lengthy(r) && left == Bare.Typed && right == Bare.Typed) {
            return Lengthy(r) ? Bind(l, want) is var of ? (of, of.Type.IsUnknown ? UnknownValue : Bind(r, of.Type)) : default : Backwards(r, want, type => Bind(l, type));
        }
        if (left == Bare.Typed && right == Bare.Typed && Open(l) != Open(r)) {
            return Open(r) ? Bind(l, product ? null : want) is var of ? (of, of.Type.IsUnknown ? UnknownValue : Bind(r, Hint(of.Type))) : default : Backwards(r, product ? null : want, type => Bind(l, Hint(type)));
        }
        Expr Factor(Syntax s, Ty hint, Syntax? other = null) {
            // A whole coefficient need not fit the unit interval. It is never stored by itself.
            while (s is { Kind: SyntaxKind.Group, Nodes.Count: 1 }) s = s.Nodes[0];
            // Beside a whole number 0.5 is none, but a fixed one.
            if (hint.Pir is { IsInt: true } && Divided(s) && where != Where.Shader && !InFloats && (wanted is null || wanted.Pir is { IsFixed: true }))
                hint = wanted is null ? Ty.Fixed64 : ElementOf(wanted);
            // Beside what is worked out as it is, bare numbers are what they make: 300 beside a u8 is 300.
            if (asItIs && hint is Ty.Plain { IsWhole: true } whole && Exactly(s) is { } made) {
                var exact = Range.Exactly(made);
                return (exact.Within(Range.Of(whole.Pir!)) ? whole : Wider(whole.Pir!.Kind.IsSigned, exact)) is { } held ? Constant(held, made)
                    : Bad("T002", s.Span, $"these numbers make {made}, and 128 bits do not hold it", Stand(s.Span, "0"));
            }
            if (asItIs && hint is Ty.Plain { IsWhole: true } && s is { Kind: SyntaxKind.Conditional, Nodes: [_, var one, var two] } && Exactly(one) is { } x && Exactly(two) is { } y) {
                var ends = Range.Exactly(x).Join(Range.Exactly(y));
                hint = ends.Within(Range.Of(hint.Pir!)) ? hint : Wider(hint.Pir!.Kind.IsSigned, ends) ?? hint;
            }
            if (operation is Arith.Mul or Arith.Div && hint.Pir?.Kind == Kind.Unit64 && Exactly(s) is { } n && (n >= 2 || n < -2) && BigInteger.Abs(n) < BigInteger.One << 127)
                return Inexact(s, hint.Pir.Element) ?? Constant(Ty.Unit64, n.Sign < 0 ? long.MinValue : long.MaxValue) with { Exact = Formula.Number(n, 1) };
            var saved = met;
            // A product takes a fixed64 beside a unit64, so there the number itself is written as one.
            met = product ? s : other;
            var value = Bind(s, hint);
            met = saved;
            return value;
        }
        if (left != Bare.Typed && right != Bare.Typed) {
            var type = want ?? Alone(l, r);
            return (Factor(l, type), Factor(r, type));
        }
        if (left != Bare.Typed) {
            return Backwards(r, want, type => Factor(l, Hint(type), r));
        }
        // A mixed product already has two factors. Its result cannot tell either factor what its literals mean.
        if (product && right == Bare.Typed) want = null;
        var a = Bind(l, want);
        if (right != Bare.Typed) return (a, a.Type.IsUnknown ? UnknownValue : Factor(r, Hint(a.Type), l));
        return (a, Bind(r, product ? want : want ?? Entire(a)));
    }

    Expr Binary(Syntax s, Ty? want, Mode mode) {
        if (s.Nodes.Count < 2 || s.Operator is not { } op) {
            return UnknownValue;
        }
        var (l, r) = (s.Nodes[0], s.Nodes[^1]);
        if (ArithOf(op.Kind) is { } arith && !(s.Has("and") || s.Has("or")) && !Doubled(s)) {
            Expr Made() {
                var (a, b) = Pair(l, r, want, arith, asItIs.ContainsKey(s));
                if (arith == Arith.Shl && Numbers(s) == Bare.Whole && a.Type.Pir is { IsInt: true } held && b is Literal { Range.Low: var by } && by >= 0 && by < 128
                    && !new Range(a.Range.Low << (int)by, a.Range.High << (int)by).Within(Range.Of(held))) {
                    return Bad("T002", s.Span, $"these numbers make up to {a.Range.High << (int)by}, and {a.Type} does not hold it", Stand(s.Span, l.Text));
                }
                if (asItIs.ContainsKey(s)) {
                    var (x, y) = (Said(l, a), Said(r, b));
                    asItIs[s] = x is null || y is null || x == y ? x ?? y : Ty.Unknown;
                }
                return Arithmetic(arith, a, b, l.Span, r.Span, s.Span, mode, asItIs.ContainsKey(s), arith == Arith.Mul ? want : null);
            }
            if (failing is null || wrapping || mode != Mode.Proved || asItIs.ContainsKey(s)) {
                return Made();
            }
            // Which types it has is asked of a checker that records nothing: a second Made would run each call in it once more.
            if (!quietly) {
                var quiet = Quiet();
                quiet.AsItIs(s);
                if (!quiet.asItIs.ContainsKey(s)) {
                    return Made();
                }
                // Of a fixed formula every whole number in it is the number that it is, so there several types are none too many.
                if (quiet.Binary(s, want, mode).Type.Pir is not { IsFixed: true } && quiet.asItIs[s] == Ty.Unknown) {
                    return Made();
                }
            }
            // Where an else stands after it, the whole is worked out as it is, and what its type does not hold goes there.
            var outer = asItIs;
            asItIs = [];
            AsItIs(s);
            var made = Made();
            var of = asItIs.GetValueOrDefault(s);
            asItIs = outer;
            return quietly && of == Ty.Unknown && made.Type.Pir is not { IsFixed: true } ? Made() : of is Ty.Plain { IsWhole: true } to && made.Type is Ty.Plain { IsWhole: true } ? Held(made, to.Bare) : made;
        }
        if (CompareOf(op.Kind) is { } cmp) {
            if (where == Where.Shader && (IsNone(l) || IsNone(r)) && cmp is (Cmp.Eq or Cmp.Ne) && Unwrapped(() => Bind(IsNone(l) ? r : l, null)) is Sampled { Place.Type: Ty.Enum { Optional: true } } asked) {
                return cmp == Cmp.Ne ? Present(asked) : new Apply(Ty.Bool, UnaryOp.Not, Present(asked));
            }
            if ((IsNone(l) || IsNone(r)) && Find("none") is null && Unsaid(IsNone(l) ? r : l)) {
                return UnknownValue;  // what is asked was refused, and that may have been a T?
            }
            // Two that may be none are compared whole, and so is one with none or with a value.
            var (a, b) = (KeptIn(l) ?? KeptIn(r)) is { } kept ? Unwrapped(() => (Bind(l, kept), Bind(r, kept))) : Unwrapped(() => Pair(AsItIs(l), AsItIs(r), null, null, where != Where.Shader));
            return Compared(cmp, a, b, l, r, s);
        }
        var and = s.Has("and") || op.Kind == TokenKind.Ampersand;
        // Of a doubled sign the parser has told, and which operator it was meant to be is not known.
        Expr Asked(Syntax of) => !Doubled(s) ? Coerce(Bind(of, Ty.Bool), Ty.Bool, of.Span) : Bind(of, null) is var asked && asked.Type == Ty.Bool ? asked : UnknownValue;
        var left = Asked(l);
        Doubt(l);
        var saved = flow;
        flow = flow.Clone();
        Narrow(left, and);
        var right = Behind(() => Asked(r));
        flow = saved.Past(flow);
        return left.Type.IsUnknown || right.Type.IsUnknown ? UnknownValue : new Logic(and, left, right);
    }

    /// <summary>The sums, differences, products, quotients, remainders, masks and right shifts that are worked out as they are, without their type's ends.</summary>
    /// With each stands the type that its names have, null where it has none, or <see cref="Ty.Unknown"/> where they have several.
    Dictionary<Syntax, Ty?> asItIs = [];

    /// <summary>The type that a side of a sum has by its names; a bare number has none.</summary>
    Ty? Said(Syntax s, Expr e) => s is { Kind: SyntaxKind.Group, Nodes.Count: 1 } ? Said(s.Nodes[0], e) : asItIs.TryGetValue(s, out var known) ? known : Numbers(s) == Bare.Typed ? (e.Type as Ty.Plain)?.Bare ?? e.Type : null;

    /// <summary>A whole number in this type where that holds it; the else is taken where it does not.</summary>
    Expr Held(Expr e, Ty type) => In(Within(e, Range.Of(type.Pir!)), type);

    /// <summary>A whole number where it lies between these ends; the else is taken where it does not.</summary>
    Expr Within(Expr e, Range ends) {
        if (e.Range.Within(ends)) {
            return e;
        }
        var (store, name) = Keep(e);
        ahead!.Add(store);
        if (e.Range.Low < ends.Low) Fail(new Comparison(Cmp.Ge, name, Constant(e.Type, ends.Low)));
        if (e.Range.High > ends.High) Fail(new Comparison(Cmp.Le, name, Constant(e.Type, ends.High)));
        return ReadPlace(name.Place);
    }

    /// <summary>Refuses what only a type gives a meaning where no operand has one; null where one does, or where these are the names of an enum.</summary>
    Expr? Typeless(Syntax s, string what, Ty? want) {
        static bool Dots(Syntax s) => s.Kind == SyntaxKind.Dotted || s.Nodes.Any(Dots);
        if (Numbers(s) != Bare.Whole || Dots(s)) {
            return null;
        }
        var type = want?.Pir is { IsInt: true } t ? t.Element.ToString() : "u64";
        var number = BareNumbers(s).First();
        return Bad("T039", s.Span, $"{what} depends on a type, and no number here has one; write it behind one of them, as {number.Text}{type}", Insert(number.Span.End, type));
    }

    /// <summary>The refusal of a quotient among bare whole numbers that drops a remainder where a fixed or floating number is expected, or null.</summary>
    Expr? Inexact(Syntax s, PType expected) {
        if (s is { Kind: SyntaxKind.Binary, Operator.Kind: TokenKind.Slash, Nodes: [var l, var r] } && Exactly(l) is { } a && Exactly(r) is { IsZero: false } b && !(a % b).IsZero) {
            static bool Plain(Syntax x) => x.Kind == SyntaxKind.Number && !x.Text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
            var cure = expected.Kind == Kind.Unit64 ? Stand(l.Span, $"fixed64({l.Text})") : Plain(l) ? Insert(l.Span.End, ".0") : Plain(r) ? Insert(r.Span.End, ".0") : Replace(l.Span, $"{(expected.IsFloat ? "float32" : "fixed64")}({l.Text})");
            return Bad("T001", s.Span, $"expected {expected}, found the quotient of whole numbers '{s.Text}': whole-number division gives {BigInteger.Divide(a, b)} and drops the remainder {a % b}; write one of the numbers as a decimal to keep the fraction", cure);
        }
        foreach (var part in s.Nodes) {
            if (Inexact(part, expected) is { } lost) return lost;
        }
        return null;
    }

    /// <summary>The number that bare whole numbers make, whatever type they would need; null where a condition decides it, or where they make none.</summary>
    BigInteger? Exactly(Syntax s) {
        switch (s.Kind) {
            case SyntaxKind.Number when Numbers(s) == Bare.Whole:
                return s.Text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? UInt128.TryParse(s.Text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) ? h : null
                    : s.Text.Length <= 40 && BigInteger.TryParse(s.Text, CultureInfo.InvariantCulture, out var n) ? n : null;
            case SyntaxKind.Group when s.Nodes.Count == 1:
                return Exactly(s.Nodes[0]);
            case SyntaxKind.Unary when s.Nodes.Count == 1 && s.Operator is { Kind: TokenKind.Minus }:
                return -Exactly(s.Nodes[0]);
            case SyntaxKind.Binary when s.Nodes.Count == 2 && s.Operator is { } op && ArithOf(op.Kind) is { } arith && !s.Has("and") && !s.Has("or") && !Doubled(s) && Exactly(s.Nodes[0]) is { } a && Exactly(s.Nodes[1]) is { } b:
                return arith switch {
                    Arith.Add => a + b, Arith.Sub => a - b, Arith.Mul => a * b, Arith.And => a & b, Arith.Or => a | b, Arith.Xor => a ^ b,
                    Arith.Div when !b.IsZero => BigInteger.Divide(a, b), Arith.Rem when !b.IsZero => BigInteger.Remainder(a, b),
                    Arith.Shl when b >= 0 && b < 128 => a << (int)b, Arith.Shr when b >= 0 && b < 128 => a >> (int)b, _ => null,
                };
            case SyntaxKind.Invoke when s.Nodes.Count > 0 && s.Nodes[0] is { Kind: SyntaxKind.Name, Text: "bits" }:
                return Call(s, Ty.I32) is Literal { Range.Low: var width } ? width : null;
            case SyntaxKind.Invoke when s.Nodes.Count > 0 && s.Nodes[0] is { Kind: SyntaxKind.Name, Text: "min" or "max" or "abs" or "clamp" } name && Numbers(s) == Bare.Whole:
                return (name.Text, ArgumentsOf(s).Select(x => x.Name is null ? Exactly(x.Value) : null).ToArray()) switch {
                    ("min", [{ } x, { } y]) => BigInteger.Min(x, y), ("max", [{ } x, { } y]) => BigInteger.Max(x, y), ("abs", [{ } x]) => BigInteger.Abs(x),
                    ("clamp", [{ } x, { } low, { } high]) when low <= high => BigInteger.Clamp(x, low, high), _ => null,
                };
            default: return null;
        }
    }

    /// <summary>Says that of what a comparison, an index or an end of a part is made of. A name, a field and an argument still take only what they can hold.</summary>
    Syntax AsItIs(Syntax s) {
        if (where == Where.Shader) {
            return s;  // a shader has no wider number
        }
        if (s is { Kind: SyntaxKind.Group, Nodes.Count: 1 }) {
            AsItIs(s.Nodes[0]);
        } else if (s is { Kind: SyntaxKind.Binary, Nodes.Count: >= 2, Operator: { } op } && ArithOf(op.Kind) is Arith.Add or Arith.Sub or Arith.Mul or Arith.Div or Arith.Rem or Arith.And or Arith.Shr && !s.Has("and") && !Doubled(s)) {
            asItIs.TryAdd(s, null);
            AsItIs(s.Nodes[0]);
            AsItIs(s.Nodes[^1]);
        }
        return s;
    }

    /// <summary>The least type of 64 or 128 bits that holds all of these, or null. What has a sign keeps it where it can.</summary>
    static Ty? Wider(bool signed, params ReadOnlySpan<Range> all) {
        var whole = all[0];
        foreach (var r in all) whole = whole.Join(r);
        return (signed ? new[] { Ty.I64, Ty.U64, Ty.I128, Ty.U128 } : [Ty.U64, Ty.I64, Ty.U128, Ty.I128]).FirstOrDefault(t => whole.Within(Range.Of(t.Pir!)));
    }

    /// <summary>The type that two whole numbers meet in: one of theirs where it holds both, else a wider one, or null.</summary>
    static Ty? Meeting(Expr a, Expr b) => a.Type == b.Type || b.Range.Within(Range.Of(a.Type.Pir!)) ? a.Type : a.Range.Within(Range.Of(b.Type.Pir!)) ? b.Type : Wider(a.Type.Pir!.Kind.IsSigned && b.Type.Pir!.Kind.IsSigned, a.Range, b.Range);

    /// <summary>A whole number in a type that holds it.</summary>
    static Expr In(Expr e, Ty type) => e.Type == type ? e : e is Literal ? Constant(type, e.Range.Low)
        : new Cast(type, e.Type.Pir!.Kind.IsSigned && !type.Pir!.Kind.IsSigned || e.Type.Pir.Width >= type.Pir!.Width ? ConvertOp.Wrap : ConvertOp.Convert, e) { Range = e.Range };

    /// <summary>A doubled <c>&amp;&amp;</c> or <c>||</c>, already reported: it meant the word.</summary>
    static bool Doubled(Syntax s) => s.Token(TokenKind.Ampersand, 1) is not null || s.Token(TokenKind.Pipe, 1) is not null;

    Expr Compared(Cmp cmp, Expr a, Expr b, Syntax l, Syntax r, Syntax s) {
        if (a.Type.IsUnknown || b.Type.IsUnknown) {
            return UnknownValue;
        }
        if (Lies(a) && cmp is (Cmp.Eq or Cmp.Ne)) {
            return Alike(cmp == Cmp.Eq, a, b, s);
        }
        if (a.Type is Ty.Plain { IsWhole: true } && b.Type is Ty.Plain { IsWhole: true } && a.Type != b.Type) {
            if (Meeting(a, b) is not { } both) {
                return Bad("R001", s.Span, $"these lie from {BigInteger.Min(a.Range.Low, b.Range.Low)} to {BigInteger.Max(a.Range.High, b.Range.High)}, and 128 bits hold no such range; prove it smaller, or write wrap(...) or sat(...)", Stand(s.Span, "false"));
            }
            if (both != a.Type && both != b.Type) {
                Outside(s.Span, "number that is wide enough for both of these", Stand(s.Span, "false"));
            }
            (a, b) = (In(a, both), In(b, both));
        }
        (a, b) = Numbered(a, b, l.Span, r.Span);
        if (a.Type.IsUnknown || b.Type.IsUnknown) return UnknownValue;
        if (a.Type != b.Type) {
            return Mismatch(a.Type, b.Type, l, r);
        }
        if (a.Type is Ty.Enum e) {
            if (((a as Sampled)?.Place ?? (b as Sampled)?.Place)?.Type is Ty.Enum { Holds: true } whole) {
                // Only the names are at hand, and two of one name may hold different things.
                var name = (a as Literal ?? b as Literal) is { } said ? whole.Values.First(v => v.Number == said.Range.Low) : null;
                if (name is not { Of: null }) {
                    return Bad("T039", s.Span, name is null ? $"a name of {whole} holds something, which this does not compare; ask with match" : $"'{name.Name}' holds {name.Of}; ask with match", Stand(s.Span, "false"));
                }
            }
            if (cmp is not (Cmp.Eq or Cmp.Ne)) {
                return Bad("T007", s.Operator!.Value.Span, $"{e} has no order; compare with == or !=, or compare the numbers, {e.Whole}(...)", Stand(s.Operator!.Value.Span, "=="));
            }
            return !showing && !e.Holds && a is Literal x1 && b is Literal y1 ? Constant(Ty.Bool, x1.Lanes[0] == y1.Lanes[0] == (cmp == Cmp.Eq) ? 1 : 0) : new Comparison(cmp, a, b);
        }
        if (a.Type.Pir is not { IsVector: false } t) {
            return Bad("T007", s.Span, a.Type is Ty.View ? $"views compare whole where both types say one length, and these are {a.Type}; compare their lengths and then their elements" : $"only single values compare, and these are {a.Type}; compare their members", a.Type.Pir is null ? Stand(s.Span, "false") : Stand(s.Span, $"{Wrap(l)}.x {s.TextOf(s.Operator!.Value)} {Wrap(r)}.x"));
        }
        if (t.Kind is Kind.Bool or Kind.Ptr && cmp is not (Cmp.Eq or Cmp.Ne)) {
            return Bad("T007", s.Operator!.Value.Span, $"{a.Type} has no order; compare with == or !=", Stand(s.Operator!.Value.Span, "=="));
        }
        if (t.Kind == Kind.Ptr) {
            (a, b) = (new Cast(Ty.U64, ConvertOp.Convert, a), new Cast(Ty.U64, ConvertOp.Convert, b));
        }
        if (t.IsFixed) {
            if (LongNumber(a, b) is { } error) return error;
            var (x1, y1) = (Formula.Of(a), Formula.Of(b));
            if (cmp is Cmp.Eq or Cmp.Ne) {
                var scale = Formats.Fixed.Scale(t.Kind);
                var why = $"the other value is stored and this formula is not proved to land on a {t} step";
                if (x1.Op == Form.Read && y1.BetweenSteps(scale)) return NamePart(r.Span, b.Type, why, "R017");
                if (y1.Op == Form.Read && x1.BetweenSteps(scale)) return NamePart(l.Span, a.Type, why, "R017");
            }
            var step = x1.With(y1);
            if (Formula.Width(x1.At(step)) > 192 || Formula.Width(y1.At(step)) > 192)
                return NamePart(a.Exact is null ? r.Span : l.Span, a.Type, "this comparison needs more than 192 bits");
            if (where == Where.Constant && a is Literal && b is Literal)
                return CompareNumbers(x1.At(step).Low, y1.At(step).Low);
            if (a.Exact is not null || b.Exact is not null) return new Comparison(cmp, a, b);
        }
        if (!showing && a is Literal x && b is Literal y && !t.IsFloat) {
            return CompareNumbers(Literals.Value(t, x.Lanes[0]), Literals.Value(t, y.Lanes[0]));
        }
        return new Comparison(cmp, a, b);

        Expr CompareNumbers(BigInteger p, BigInteger q) =>
            Constant(Ty.Bool, cmp switch { Cmp.Eq => p == q, Cmp.Ne => p != q, Cmp.Lt => p < q, Cmp.Le => p <= q, Cmp.Gt => p > q, _ => p >= q } ? 1 : 0);
    }

    static string Wrap(Syntax s) => s.Kind is SyntaxKind.Binary or SyntaxKind.Unary or SyntaxKind.Conditional ? $"({s.Text})" : s.Text;

    /// <summary>Two types that must be one: the fix converts the side that converts without loss.</summary>
    Expr Mismatch(Ty a, Ty b, Syntax l, Syntax r) {
        // A number gives way to an enum, so the fix writes the name it has there.
        if (a is Ty.Enum || b is Ty.Enum ? a is not Ty.Enum : Narrower(a, b)) {
            return Bad(a.Pir?.Kind == Kind.Fixed32 ? "T005" : "T001", l.Span, $"this is {a} and the other side is {b}", Convert(l.Span, a, b, l.Text));
        }
        return Bad(b.Pir?.Kind == Kind.Fixed32 ? "T005" : "T001", r.Span, $"this is {b} and the other side is {a}", Convert(r.Span, b, a, r.Text));
    }

    static bool Narrower(Ty a, Ty b) {
        static int Rank(Ty t) => t.Pir is not { } p ? 0 : p.Kind switch {
            Kind.Bool => 1, Kind.U8 => 2, Kind.I8 => 3, Kind.U16 => 4, Kind.I16 => 5, Kind.U32 => 6, Kind.I32 => 7, Kind.U64 => 8, Kind.I64 => 9, Kind.U128 => 10, Kind.I128 => 11, Kind.Fixed32 => 12, Kind.Unit64 => 13, Kind.Fixed64 => 14, Kind.Float32 => 15, _ => 16,
        };
        return Rank(a) < Rank(b);
    }

    /// <summary>The fix that converts a value, or stands in for it where no conversion exists.</summary>
    Edit Cured(Span span, Ty from, Ty to, ref Message message) {
        var name = Text(span);
        if (Find(name) is { } v && counters.TryGetValue(v, out var at) && to.Scalar is { IsInt: true } && v.Type.Pir is { } has && has != to.Pir) {
            message = message with { Help = $"The counter of a loop can have a type: `for {name}: {to} in ...`." };
            return Insert(at, $": {to}");
        }
        return Convert(span, from, to, name);
    }

    /// <summary>The counters of loops that have their type from bare numbers, and where one is written behind each.</summary>
    readonly Dictionary<Variable, int> counters = [];

    static Edit Convert(Span span, Ty from, Ty to, string text) => Named(to, text) is { } name
        ? new Edit(span, name, Trust: Trust.Fix) : Stand(span, ConvertText(from, to, text));

    /// <summary>What stands for a bare number where an enum is needed: the name it has there.</summary>
    static string? Named(Ty to, string text) {
        if (to is not Ty.Enum e) {
            return null;
        }
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return BigInteger.TryParse(hex ? "0" + text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && e.Values.Any(v => v.Number == n) ? e.Spelled(n) : null;
    }

    /// <summary>A conversion as the source writes it; where none exists, a value of the wanted type.</summary>
    static string ConvertText(Ty from, Ty to, string text) {
        if (to is Ty.Enum e) {
            return Named(e, text) ?? (!e.Set ? Zero(to) : from == e.Number ? $"{e}({text})" : from.Scalar is { IsInt: true } ? $"{e}({e.Whole}({text}))" : Zero(to));
        }
        if (from is Ty.Enum { Numbered: false, Set: false }) {
            return Zero(to);
        }
        if (from is Ty.Enum && to.Scalar is { IsInt: true }) {
            return $"{to}({text})";
        }
        if (from == Ty.Ptr && to is Ty.Ref r) {
            return $"&{r.Target}({text})";  // a type is said of an address, never found there
        }
        if (from.Pir is not { } a || to.Pir is not { } b) {
            return Zero(to);
        }
        if (a.Element == b.Element && a.IsVector != b.IsVector) {
            return b.IsVector ? "(" + string.Join(", ", Enumerable.Repeat(text, b.Lanes)) + ")" : $"({text}).x";
        }
        if (a.Lanes != b.Lanes) {
            return Zero(to);
        }
        return (a.Kind, b.Kind) switch {
            (Kind.Fixed32 or Kind.Unit64, Kind.Fixed64) => $"fixed64({text})",
            (Kind.Fixed64, Kind.Unit64) => $"unit64(clamp({text}, -2, 1.99998))",
            (Kind.Fixed64, Kind.Fixed32) => $"fixed32({text})",
            (Kind.Bool, _) when !b.IsVector && b.IsNumeric => $"(if {text} then 1 else 0)",
            (_, Kind.Bool) when !a.IsVector && (a.IsNumeric || a.Kind == Kind.Ptr) => a.Kind == Kind.Ptr ? $"({text}) != null" : $"({text}) != 0",
            _ when a.IsInt && (b.IsFixed || b.IsInt || b.IsFloat) && !b.IsVector => $"{b}({text})",
            (Kind.Ptr, Kind.U64) => $"u64({text})",
            (Kind.U64, Kind.Ptr) => $"ptr({text})",
            _ when a.IsFixed && b.IsInt => $"round({text})",
            _ => Zero(to),
        };
    }

    Expr Arithmetic(Arith op, Expr a, Expr b, Span left, Span right, Span all, Mode mode, bool asItIs = false, Ty? want = null) {
        if (a.Type.IsUnknown || b.Type.IsUnknown) {
            return UnknownValue;
        }
        if (a.Type == Ty.Ptr && op == Arith.Add && b.Type.Scalar is { IsInt: true }) {
            Node(all, "it computes an address");
            return new Advance(a, b);
        }
        if ((a.Type as Ty.Enum ?? b.Type as Ty.Enum) is { Set: true } set && op is Arith.And or Arith.Or or Arith.Xor) {
            foreach (var (e, span) in new[] { (a, left), (b, right) }) {
                if (e.Type != set) {
                    return Bad("T001", span, $"this is {e.Type} and the other side is {set}", Convert(span, e.Type, set, Text(span)));
                }
            }
            return a is Literal x && b is Literal y ? Bits(set, op switch { Arith.And => x.Lanes[0] & y.Lanes[0], Arith.Or => x.Lanes[0] | y.Lanes[0], _ => x.Lanes[0] ^ y.Lanes[0] }) : new Operate(set, op, Mode.Proved, a, b);
        }
        foreach (var (e, span) in new[] { (a, left), (b, right) }) {
            if (e.Type.Pir is not { IsNumeric: true } p) {
                if (e.Type is Ty.Enum named) {
                    return Bad("T006", span, $"arithmetic takes numbers, and this is {named}" + (named.Set && op == Arith.Add ? "; '|' joins a set's names" : ""),
                        named.Set && op == Arith.Add && a.Type == b.Type ? Replace(new Span(left.End, right.Start), " | ") : Convert(span, named, named.Number, Text(span)));
                }
                var word = e.Type == Ty.Bool && op is Arith.And or Arith.Or ? op == Arith.And ? "and" : "or" : null;
                return Bad("T006", span, $"arithmetic takes numbers, and this is {e.Type}" + (word is null ? "" : $"; '{word}' joins bools"),
                    word is null ? Convert(span, e.Type, Ty.I32, Text(span)) : Replace(all, $"{Text(left)} {word} {Text(right)}"));
            }
            if (p.Kind == Kind.Fixed32 && op is Arith.Add or Arith.Sub or Arith.Mul or Arith.Div) {
                return Bad("T005", span, "widen a fixed32 before arithmetic, so the sum is kept in full", Replace(span, $"fixed64({Text(span)})"));
            }
        }
        if (asItIs && a.Type is Ty.Plain { IsWhole: true } && b.Type is Ty.Plain { IsWhole: true }) {
            if (Meeting(a, b) is not { } both) {
                return TooWide(a, b, Range.Arith(op, a.Range, b.Range), all);
            }
            (a, b) = (In(a, both), In(b, both));
        }
        if (op is Arith.Add or Arith.Sub or Arith.Mul or Arith.Div) {
            (a, b) = Numbered(a, b, left, right, want, asItIs);
            if (a.Type.IsUnknown || b.Type.IsUnknown) return UnknownValue;
        }
        var (ta, tb) = (a.Type.Pir!, b.Type.Pir!);
        if ((ta.Element != tb.Element && !(op == Arith.Mul && Types.Mixed(ta, tb))) || (ta.IsVector && tb.IsVector && ta.Lanes != tb.Lanes)) {
            var other = ta.Element != tb.Element ? (A: new Ty.Plain(tb.Element with { Lanes = ta.Lanes }), B: new Ty.Plain(ta.Element with { Lanes = tb.Lanes })) : (A: b.Type, B: a.Type);
            return Narrower(a.Type, b.Type)
                ? Bad("T001", left, $"this is {a.Type} and the other side is {b.Type}", Convert(left, a.Type, other.A, Text(left)))
                : Bad("T001", right, $"this is {b.Type} and the other side is {a.Type}", Convert(right, b.Type, other.B, Text(right)));
        }
        var type = new Ty.Plain(Types.Broadcast(ta, tb));
        var t = type.Type.Element;
        if (op is Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rem && !t.IsInt) {
            return Bad("T006", all, $"'{Text(new Span(left.End, right.Start)).Trim()}' takes whole numbers, and this is {type}", op == Arith.Rem && t.Kind == Kind.Fixed64 && !type.Type.IsVector
                ? Replace(all, $"({Text(left)} - ({Text(right)}) * fixed64(floor(({Text(left)}) / ({Text(right)}))))") : Stand(all, Text(left)));
        }
        if (t.IsFloat) {
            return new Operate(type, op, Mode.Proved, a, b);
        }
        if (op is Arith.Div or Arith.Rem && !b.Range.ExcludesZero) {
            // A condition proves a name non-zero, but nothing about evaluating an expression a second time. Before an else each part has a name that nobody wrote.
            var named = b is Read && Text(right).All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.');
            return Bad("R002", right, "this divisor is not proved non-zero; guard the division, or give zero a meaning",
                tb.IsVector ? Stand(right, Nonzero(tb)) : named ? Stand(right, $"(if {Text(right)} == 0 then 1 else {Text(right)})") : Stand(right, $"max({Text(right)}, 1)"));
        }
        return t.IsFixed ? LongNumber(a, b) ?? FixedArithmetic(op, type, a, b, left, right)
            : IntegerArithmetic(op, type, a, b, left, right, all, mode, asItIs);
    }

    Expr TooWide(Expr a, Expr b, Range exact, Span all) => Bad("R001", all, $"this lies from {exact.Low} to {exact.High}, made of what lies from {BigInteger.Min(a.Range.Low, b.Range.Low)} to {BigInteger.Max(a.Range.High, b.Range.High)}, and no 128 bits hold all that; prove it smaller, or write wrap(...) or sat(...)", Stand(all, "0"));

    static string Nonzero(PType t) => "(" + string.Join(", ", Enumerable.Repeat("1", t.Lanes)) + ")";

    Expr IntegerArithmetic(Arith op, Ty.Plain type, Expr a, Expr b, Span left, Span right, Span all, Mode mode, bool asItIs = false) {
        var t = type.Type.Element;
        var full = Range.Of(t);
        if (op is Arith.Shl or Arith.Shr && !b.Range.Within(new Range(0, Int.Width(Range.IntOf(t)) - 1))) {
            var most = Int.Width(Range.IntOf(t)) - 1;
            return Bad("R004", right, $"this count is proved only to lie from {b.Range.Low} to {b.Range.High}, and {t} shifts by 0 to {most}", Stand(right, $"({Text(right)} & {most})"));
        }
        asItIs &= !wrapping && !type.Type.IsVector && mode == Mode.Proved;
        var flips = op is Arith.Div or Arith.Rem && t.IsSigned && a.Range.Low == full.Low && b.Range.Low <= -1 && b.Range.High >= -1;
        if (flips && !(asItIs && Wider(true, a.Range, b.Range, Range.Exactly(-full.Low)) is not null)) {
            return Bad("R003", left, $"{t}'s least value over -1 has no {t} answer, and neither is ruled out", Stand(left, $"max({Text(left)}, {full.Low + 1})"));
        }
        var exact = Range.Arith(op, a.Range, b.Range);
        if (op == Arith.Mul && exact.Low < 0 && a is Read && a == b) exact = exact with { Low = 0 };
        if (op == Arith.Sub) exact = exact.Meet(Apart(a, b));
        if (op == Arith.Sub && !t.IsSigned && !type.Type.IsVector) {
            if (exact is { Low.Sign: < 0, High.Sign: >= 0 } && Proves(b, 0, a)) exact = exact with { Low = 0 };
            if (exact is { Low.Sign: 0, High.Sign: > 0 } && Proves(b, 1, a)) exact = exact with { Low = 1 };
        }
        if (asItIs && op == Arith.And && a.Range.Low < 0 && b.Range.Low < 0) {
            exact = Range.Of((Wider(true, a.Range, b.Range) ?? Ty.I128).Pir!);
        }
        if (asItIs && (flips || !exact.Within(full))) {
            if (Wider(t.IsSigned, a.Range, b.Range, flips ? exact.Join(Range.Exactly(-full.Low)) : exact) is not { } wide) {
                return TooWide(a, b, exact, all);
            }
            Outside(all, "whole number past its type", Stand(all, $"wrap({Text(all)})"));
            var (p, q) = (In(a, wide), In(b, wide));
            var made = p is Literal && q is Literal ? IntegerArithmetic(op, (Ty.Plain)wide, p, q, left, right, all, mode) : new Operate(wide, op, Mode.Proved, p, q) { Range = exact };
            return exact.Within(full) ? In(made, type) : made;
        }
        var checkedOp = op is Arith.Add or Arith.Sub or Arith.Mul;
        if (checkedOp && mode == Mode.Proved) {
            mode = wrapping ? Mode.Wrap : Mode.Proved;
            if (mode == Mode.Proved && !exact.Within(full)) {
                var word = op switch { Arith.Add => "sum", Arith.Sub => "difference", _ => "product" };
                var (kind, vector) = (t.Element.Kind, type.Type.IsVector);
                // Stopping at 0 is what a timer needs. Past the other end only the author knows what should happen.
                if (op == Arith.Sub && !t.IsSigned && exact.High <= full.High) {
                    return Bad("R001", all, new($"Cannot prove that {Quoted(Text(all), "this difference")} is not negative") {
                        Note = $"It can be as low as `{exact.Low}`, and `{t}` starts at 0.",
                        Help = $"Use `sat(...)` to stop at 0.{(vector ? "" : $" Otherwise: {Guard(Text(left), ">=", Text(right), a, b)}")}",
                    }, Replace(all, $"sat({Text(all)})"));
                }
                return Bad("R001", all, new($"Cannot prove that {Quoted(Text(all), $"this {word}")} fits `{t}`") {
                    Note = $"This {word} can be {Bounds.Show(kind, exact.Low, exact.High)}, and `{t}` holds `{full.Low}..={full.High}`.",
                    Help = $"Give the operands smaller ranges{(vector ? "" : ", add `else` to the `let` or the assignment")}, or choose what happens past the end with `sat(...)` or `wrap(...)`.",
                }, Stand(all, $"wrap({Text(all)})"));
            }
        }
        if (exact.Within(full)) {
            mode = Mode.Proved;  // nothing to wrap or saturate
        }
        var range = exact.Within(full) ? exact : mode == Mode.Sat ? exact.Saturate(full) : full;
        if (a is Literal x && b is Literal y) {
            var it = Range.IntOf(t);
            var form = mode switch { Mode.Wrap => ".wrap", Mode.Sat => ".sat", _ => "" };
            var values = Enumerable.Range(0, type.Type.Lanes).Select(i => {
                var (p, q) = (Literals.Value(t, x.Lanes[x.Lanes.Count == 1 ? 0 : i]), Literals.Value(t, y.Lanes[y.Lanes.Count == 1 ? 0 : i]));
                return op switch {
                    Arith.Add => Int.Arith(it, "add" + form, p, q), Arith.Sub => Int.Arith(it, "sub" + form, p, q), Arith.Mul => Int.Arith(it, "mul" + form, p, q),
                    Arith.Div => Int.Div(it, p, q), Arith.Rem => Int.Rem(it, p, q), Arith.And => p & q, Arith.Or => p | q, Arith.Xor => p ^ q,
                    Arith.Shl => Int.Shl(it, p, (int)q), _ => Int.Shr(it, p, (int)q),
                };
            }).ToList();
            var one = new Ty.Plain(t);
            return values.Count == 1 ? Constant(type, values[0]) : Vector(type, [.. values.Select(v => (Expr)Constant(one, v))]);
        }
        if (op == Arith.Div && t.IsSigned && b.Range.Low <= 0 && b.Range.High >= -1) {
            Outside(all, "quotient by what may lie on either side of zero", Stand(right, $"max({Text(right)}, 1)"));
        }
        if (op == Arith.Rem && t.IsSigned && !(a.Range.Low >= 0 && b.Range.Low > 0)) {
            // GPUs differ on a remainder below zero, and agree on the quotient it is what is left of.
            var same = $"wrap({Text(left)} - {Text(left)} / {Text(right)} * {Text(right)})";
            Outside(all, "remainder of numbers that may lie below zero", a is Read or Literal && b is Read or Literal ? Replace(all, same) : Stand(all, same));
        }
        return new Operate(type, op, checkedOp ? mode : Mode.Proved, a, b) { Range = range };
    }

    Expr Conditional(Syntax s, Ty? want) {
        if (s.Nodes.Count < 3) {
            return UnknownValue;
        }
        var condition = Unwrapped(() => Coerce(Bind(s.Nodes[0], Ty.Bool), Ty.Bool, s.Nodes[0].Span));
        Doubt(s.Nodes[0]);
        List<Statement>? ifTrue = ahead is null ? null : [], ifFalse = ahead is null ? null : [];
        Expr Arm(Syntax arm, bool truth, Ty? type) {
            var saved = flow;
            flow = flow.Clone();
            Narrow(condition, truth);
            var value = Behind(() => Bind(arm, type), truth ? ifTrue : ifFalse);
            flow = saved.Past(flow);
            return value;
        }
        var (l, r) = (s.Nodes[1], s.Nodes[2]);
        var (left, right) = (Flexible(l), Flexible(r));
        want = Shared(want, s);
        if (left && right) want ??= Alone(l, r);
        Expr a, b;
        if ((left || l.Kind == SyntaxKind.Text) && !right && r.Kind != SyntaxKind.Text) {
            b = Arm(r, false, want);
            a = Arm(l, true, b.Type.IsUnknown ? want ?? b.Type : Beside(l, b.Type));
        } else {
            a = Arm(l, true, want);
            b = Arm(r, false, (right || r.Kind == SyntaxKind.Text) && !(a.Type.IsUnknown && want is not null) ? Beside(r, a.Type) : want);
        }
        // Beside a whole number 0.5 is none, but a fixed one.
        Ty Beside(Syntax bare, Ty t) => t.Pir is { IsInt: true } && where != Where.Shader && !InFloats && Divided(bare) ? want?.Pir is { IsFixed: true } ? want : Ty.Fixed64 : t;
        if (condition.Type.IsUnknown || a.Type.IsUnknown || b.Type.IsUnknown) {
            return UnknownValue;
        }
        if (b.Type.Pir is { } tb) a = AsNumber(a, tb, l.Span);
        if (a.Type.Pir is { } ta) b = AsNumber(b, ta, r.Span);
        if (a.Type.IsUnknown || b.Type.IsUnknown) return UnknownValue;
        if (a.Type != b.Type) {
            return Mismatch(a.Type, b.Type, l, r);
        }
        if (where == Where.Constant && a.Type.Pir is { IsFixed: true } && condition is Literal test) return test.Range.Low == 0 ? b : a;
        if (ifTrue is { Count: > 0 } || ifFalse is { Count: > 0 }) condition = InTurn(condition, ifTrue!, ifFalse!);
        var chosen = new Choose(a.Type, condition, a, b);
        if (a.Type.Pir is { IsFixed: true }) return LongNumber(a, b)
            ?? Exact(chosen, Formula.Join(condition, Formula.Of(a), Formula.Of(b)), (SecondFirst(a, b) ? r : l).Span, a.Type);
        return a.Type.Pir is null ? chosen : chosen with { Range = a.Range.Join(b.Range) };
    }

    /// <summary><c>f() else g()</c>: what f gives, or where that is none what stands after the else, which is worked out only then and may be none itself.</summary>
    Expr Instead(Syntax s, Ty? want) {
        if (s.Nodes.Count < 2) {
            return UnknownValue;
        }
        var (l, r) = (s.Nodes[0], s.Nodes[1]);
        var first = Opened(BindPlace(l, want));
        if (first is Sampled { Place: { Type: Ty.Enum { Optional: true } optional } at } asked) {
            var inside = ShownAt(l.Span, l.Span, Inside(at, optional.Some));
            if (inside is Sampled { Place: not null }) {
                return Bad("E007", l.Span, $"this holds {optional.Some.Of}; take it out with 'if let'", Stand(s.Span, "0"));
            }
            var instead = inside.Type.IsUnknown ? inside : Behind(() => Coerce(Bind(r, inside.Type), inside.Type, r.Span));
            return instead.Type.IsUnknown ? UnknownValue : new Choose(inside.Type, Present(asked), inside, instead);
        }
        if (first.Type is not Ty.Maybe maybe) {
            return first.Type.IsUnknown ? first : Bad("T032", s.Span, "this always has a value, so nothing stands in for it; only what may be none has an else", Replace(s.Span, l.Text));
        }
        var (store, name) = Keep(first);
        var (there, value) = Answer(name, maybe);
        var saved = flow;
        flow = flow.Clone();
        var other = Behind(() => BindPlace(r, maybe.Of));
        flow = saved.Past(flow);
        if (other.Type is Ty.Maybe && Same(other.Type, maybe)) {
            return After(store, new Choose(maybe, there, name, other));
        }
        other = Coerce(other, maybe.Of, r.Span);
        if (other.Type.IsUnknown) {
            return UnknownValue;
        }
        var chosen = new Choose(maybe.Of, there, value, other);
        return After(store, maybe.Of.Pir is null ? chosen : chosen with { Range = value.Range.Join(other.Range) });
    }

    // ---- what a condition proves

    /// <summary>Narrows the flow by a condition's truth (choice 20: a comparison narrows a range).</summary>
    void Narrow(Expr condition, bool truth) {
        switch (condition) {
            case Logic l when l.And == truth:
                Narrow(l.A, truth);
                Narrow(l.B, truth);
                break;
            case Apply { Op: UnaryOp.Not } n:
                Narrow(n.A, !truth);
                break;
            case Comparison c when c.A.Type.Scalar is { IsFloat: false }: {
                var op = truth ? c.Op : c.Op switch { Cmp.Eq => Cmp.Ne, Cmp.Ne => Cmp.Eq, Cmp.Lt => Cmp.Ge, Cmp.Le => Cmp.Gt, Cmp.Gt => Cmp.Le, _ => Cmp.Lt };
                if (c.A.Type.Scalar.IsFixed) {
                    NarrowExact(op, c.A, c.B);
                    break;
                }
                Compare(op, c.A, c.B);
                var (a, b) = (c.A.Range, c.B.Range);
                if (a.IsEmpty || b.IsEmpty) {
                    Refine(c.A, Range.Nothing);
                    Refine(c.B, Range.Nothing);
                    break;
                }
                var (low, high) = (Range.Any.Low, Range.Any.High);
                switch (op) {
                    case Cmp.Lt: Refine(c.A, new(low, b.High - 1)); Refine(c.B, new(a.Low + 1, high)); break;
                    case Cmp.Le: Refine(c.A, new(low, b.High)); Refine(c.B, new(a.Low, high)); break;
                    case Cmp.Gt: Refine(c.A, new(b.Low + 1, high)); Refine(c.B, new(low, a.High - 1)); break;
                    case Cmp.Ge: Refine(c.A, new(b.Low, high)); Refine(c.B, new(low, a.High)); break;
                    case Cmp.Eq: Refine(c.A, b); Refine(c.B, a); break;
                    default: Exclude(c.A, b); Exclude(c.B, a); break;
                }
                break;
            }
        }
    }

    /// <summary>The name that a fact about a value is of: its own, or the one for what its place holds.</summary>
    internal static Place? Named(Expr e) => e is Read { Place: var p } ? p : e is MemoryRead { Holds: { } held } ? Whole(held) : null;

    void Refine(Expr e, Range r) {
        if (Named(e) is { } p) {
            flow.Know(p, flow.Of(p).Meet(r));
        } else if (e is Cast { Op: ConvertOp.Convert or ConvertOp.Wrap, A: var inner } && inner.Type.Scalar is { IsInt: true } && e.Type.Scalar is { IsInt: true } && inner.Range.Within(Range.Of(e.Type.Scalar))) {
            Refine(inner, r);
        } else if (e is Operate { Type: Ty.Plain { IsWhole: true }, Mode: Mode.Proved, Op: Arith.Add or Arith.Sub, B: Literal { Range.Low: var by } } o && !r.IsEmpty) {
            Refine(o.A, o.Op == Arith.Add ? new(r.Low - by, r.High - by) : new(r.Low + by, r.High + by));
        } else if (e is Apply { Op: UnaryOp.Abs, A: var of } && r.High.Sign >= 0) {
            Refine(of, new(-r.High, r.High));
        } else if (e is Operate { Op: Arith.Sub, Mode: Mode.Proved, A: var a, B: var b } && !r.IsEmpty && (Linear(a) ?? (TermOf(a) is { } i ? (i, 0) : null)) is var (x, plus) && (Linear(b) ?? (TermOf(b) is { } j ? (j, 0) : null)) is var (y, more)) {
            if (r.High < a.Range.High - b.Range.Low) flow.Learn(x, plus - more - r.High, y);
            if (r.Low > a.Range.Low - b.Range.High) flow.Learn(y, more - plus + r.Low, x);
        }
    }

    void Exclude(Expr e, Range r) {
        if (r.Low != r.High || Named(e) is not { } p) {
            return;
        }
        var known = flow.Of(p);
        flow.Know(p, r.Low == 0 ? known.Without0() : known.Low == known.High && known.Low == r.Low ? Range.Nothing
            : known.Low == r.Low ? known with { Low = known.Low + 1 } : known.High == r.Low ? known with { High = known.High - 1 } : known);
    }

    // ---- fitting a value to its place

    /// <summary>Whether two types are one, a predecessor's being the shape it has: its members, or the numbers its names had.</summary>
    static bool Same(Ty a, Ty b) => a == b || (a is Ty.Array left && b is Ty.Array right && left.Count == right.Count && Same(left.Element, right.Element))
        || (a is Ty.Record x && b is Ty.Record y && (Old(x.Name, x.Home) || Old(y.Name, y.Home))
        && x.Members.Count == y.Members.Count && x.Members.Zip(y.Members).All(p => p.First.Name == p.Second.Name && Same(p.First.Type, p.Second.Type)))
        || (a is Ty.Enum e && b is Ty.Enum f && Old(e.Name, e.Home) && e.Whole == f.Whole && e.Set == f.Set
            && e.Values.All(v => f.Successor(v.Name) is not { } w || w.Number == v.Number && (v.Of is null ? w.Of is null : w.Of is not null && Same(v.Of, w.Of)))
            && e.Placed == f.Placed)
        || (a is Ty.Enum { Optional: true } p && b is Ty.Enum { Optional: true } q && Same(p.Some.Of!, q.Some.Of!));
    static bool Old(string name, string? home) => name == "old" && home is null;

    Expr Coerce(Expr e, Ty want, Span span) {
        if (e.Type.IsUnknown || want.IsUnknown) {
            return UnknownValue;
        }
        if (want.Pir is { } to) e = AsNumber(e, to, span);
        if (e.Type.IsUnknown) return e;
        if (want is Ty.Plain { Limits: { } b } p && e.Type.Pir == p.Type) {
            asked = true;
            if (e.Range.Within(p.Domain)) return e;
            if (failing is null) {
                string Show(Range r) => Bounds.Show(p.Type.Kind, r.Low, r.High);
                var never = !e.Range.IsEmpty && (e.Range.Low > b.High || e.Range.High < b.Low);
                return Bad("R015", span, never ? new($"{(e.Range.Low == e.Range.High ? Show(e.Range) : Quoted(Text(span), "This value"))} is outside the range {Show(p.Domain)}") { Note = e.Range.Low == e.Range.High ? null : $"It can be {Show(e.Range)}." }
                    : new($"Cannot prove that {Quoted(Text(span), "this value")} is in the range {Show(p.Domain)}") {
                        Note = $"It can be {Show(e.Range)}.", Help = "Use `clamp(...)` to hold it in the range, or add `else` to the `let` or the assignment.",
                    },
                    Stand(span, $"clamp({Text(span)})"));
            }
            // An assignment's else tests what will actually be stored. Keep it once,
            // even if the formula reads memory or has more than one lane.
            if (e.Exact is not null) {
                var (store, read) = Keep(e);
                ahead!.Add(store);
                e = read;
            }
            var lane = p.Lane.Bare;
            for (var i = 0; i < p.Type.Lanes; i++) {
                var x = p.Type.IsVector ? Part(e, lane, 0, 1, i) : e;
                if (e.Range.Low < b.Low) Fail(new Comparison(Cmp.Ge, x, Constant(lane, b.Low)));
                if (e.Range.High > b.High) Fail(new Comparison(Cmp.Le, x, Constant(lane, b.High)));
            }
            return e with { Range = p.Domain };
        }
        if (e is ShownStruct { Place: var seen }) {
            return Same(seen.Type, want) && Fits(want) ? Whole(span, seen)
                : Bad("E007", span, $"a {seen.Type} that is shown stands for its place, and here goes a value; use its members", Stand(span, Zero(want)));
        }
        if (Same(e.Type, want)) {
            return e;
        }
        if (e is Sampled { Place: not null }) {
            return Bad("E007", span, "a shader asks an enum where it is shown, by match, and passes on only what it made of it", Stand(span, Zero(want)));
        }
        if (Fitted(e, want, span) is { } view) {
            return view;
        }
        if (want == Ty.Ptr && (e.Type == Ty.Host || e.Type is Ty.Ref)) {
            NeedsRaw(span);
            return new Retyped(Ty.Ptr, e);
        }
        if (want is Ty.Ref && e is MemoryRead { Type: Ty.Record named } && named == ((Ty.Ref)want).Target) {
            return Bad("T001", span, new($"Expected `{want}`, but {Quoted(Text(span), "this")} is the `{named}` itself") { Help = "Write `&` before it to pass a reference." }, Insert(span.Start, "&"));
        }
        var code = (e.Type.Pir?.Kind, want.Pir?.Kind) is (Kind.Fixed32, Kind.Fixed64) or (Kind.Fixed64, Kind.Fixed32) ? "T005" : "T001";
        Message message = $"Expected `{want}`, but {Quoted(Text(span), "this")} is `{e.Type}`";
        var cure = Cured(span, e.Type, want, ref message);
        return Bad(code, span, message, cure);
    }
}
