using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Tracks proved ranges, difference constraints, definite assignments, and reachability at a program point.</summary>
sealed partial class Flow {
    readonly Dictionary<(Variable Root, int Leaf), Range> ranges = [];
    readonly HashSet<Variable> assigned = [];
    public bool Dead { get; set; }
    /// <summary>Variables with weakened facts because an earlier error prevented complete checking.</summary>
    public HashSet<Variable> InDoubt { get; } = [];

    /// <summary>Relations that a loop is tried with. Where two paths meet, one that follows on both is kept, though neither may say it in one word.</summary>
    public IReadOnlyList<(Term A, BigInteger More, Term B)> Asked { get; set; } = [];

    /// <summary>
    /// What a <c>let</c> tells of the condition that it was made under: its value lies in <c>True</c> where that held and in <c>False</c> where not. So of
    /// <c>let c = if i &lt; n then s[i] else 0</c> a <c>c</c> that is not 0 tells that <c>i &lt; n</c>, until one of the names in the condition is written.
    /// </summary>
    Dictionary<Variable, (Expr Condition, Range True, Range False)> tellings = [];
    public void Tells(Variable v, Expr condition, Range yes, Range no) => tellings = new(tellings) { [v] = (condition, yes, no) };
    public (Expr Condition, Range True, Range False)? Told(Variable v) => tellings.TryGetValue(v, out var told) ? told : null;

    public Flow Clone() {
        var f = new Flow { Dead = Dead, tellings = tellings };
        f.InDoubt.UnionWith(InDoubt);
        foreach (var (k, v) in ranges) {
            f.ranges.Add(k, v);
        }
        foreach (var (k, v) in facts) {
            f.facts.Add(k, v);
        }
        f.assigned.UnionWith(assigned);
        (f.places, f.sums) = (new(places), new(sums));
        (f.Gains, f.Changed, f.Asked) = (Gains, Changed, Asked);
        return f;
    }

    public bool Assigned(Variable v) => assigned.Contains(v);
    public void Assign(Variable v) => assigned.Add(v);

    public Range Of(Place p) => p.Type.Pir is not null
        ? ranges.TryGetValue((p.Root, p.Leaf), out var r) ? r : p.Count == 1 ? Unproved(p.Root, p.Leaf) : p.Type.Domain
        : default;

    public void Know(Place p, Range r) {
        if (p.Lane < 0 && (p.Count == 1 || p.Type.Pir is { IsWide: true }) && p.Type.Pir is not null) {
            ranges[(p.Root, p.Leaf)] = r;
        }
    }

    /// <summary>Drops old constraints and records the new range. Writing one lane invalidates the vector range.</summary>
    public void Become(Place p, Range r) {
        Drop(p.Root, p.Leaf);
        if (p.Lane >= 0) ranges.Remove((p.Root, p.Leaf));
        else Know(p, r);
    }

    /// <summary>Removes all range and difference constraints for <paramref name="v"/> (for example, inside a loop).</summary>
    public void Forget(Variable v, bool step = false) {
        var changed = Changed;
        Changed = step ? null : changed;
        Drop(v);
        Changed = changed;
        foreach (var k in ranges.Keys.Where(k => k.Root == v).ToList()) {
            ranges.Remove(k);
        }
    }

    /// <summary>Removes range and difference constraints for one leaf of a variable.</summary>
    public void Forget(Place p, bool step = false) {
        var changed = Changed;
        Changed = step ? null : changed;
        Drop(p.Root, p.Leaf);
        Changed = changed;
        ranges.Remove((p.Root, p.Leaf));
    }

    /// <summary>Joins reachable paths, keeping common facts and combining doubts from either path.</summary>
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
        // What one path says in a word may follow on the other by way of a third name.
        foreach (var (one, other) in new[] { (a, b), (b, a) }) {
            foreach (var (k, v) in one.facts) {
                if (!f.facts.ContainsKey(k) && (other.facts.TryGetValue(k, out var w) || other.Follows(k.A, k.B, out w))) f.facts.Add(k, BigInteger.Min(v, w));
            }
        }
        f.Asked = a.Asked;
        foreach (var (x, more, y) in a.Asked.Where(r => a.Proves(r.A, r.More, r.B) && b.Proves(r.A, r.More, r.B))) f.Learn(x, more, y);
        f.assigned.UnionWith(a.assigned.Intersect(b.assigned));
        (f.Gains, f.Changed) = (Either(a.Gains, b.Gains), a.Changed);
        f.sums = a.sums.Where(s => b.sums.ContainsKey(s.Key)).ToDictionary(s => s.Key, s => BigInteger.Max(s.Value, b.sums[s.Key]));
        f.places = new(a.places.Where(p => b.places.TryGetValue(p.Key, out var other) && other == p.Value));
        f.tellings = a.tellings == b.tellings ? a.tellings : new(a.tellings.Where(t => b.tellings.TryGetValue(t.Key, out var other) && ReferenceEquals(other.Condition, t.Value.Condition)));
        return f;
    }
}

public sealed partial class Checker {
    readonly Dictionary<string, Variable> locals = new(StringComparer.Ordinal);
    /// <summary>True inside <c>wrap(...)</c>, where integer +, - and * and integer conversions keep the low bits.</summary>
    bool wrapping;

    /// <summary>Binds an expression, materializing reads and calls in source order when an <c>else</c> branch is active.</summary>
    Expr Bind(Syntax s, Ty? want) {
        summing |= compound is { } sum && sum.Compound == s;
        if (reached is { } target && target.Of == s) {
            return Settled(target.As with { Type = target.As.Type is Ty.Plain plain ? plain.Bare : target.As.Type }, s.Span);
        }
        if (want is Ty.Enum { Optional: true } kept) {
            return Perhaps(s, kept);
        }
        var exact = lanesLater;
        lanesLater &= CarriesExact(s);
        var e = Finished(BindPlace(s, want), s);
        lanesLater = exact;
        return e;
    }

    /// <summary>Whether <paramref name="s"/> is a call whose result may be missing, as `T?` says.</summary>
    bool Answered(Syntax s) => s.Kind == SyntaxKind.Invoke && Quiet().BindPlace(s, null).Type is Ty.Maybe;

    /// <summary>Turns a bound value or place into the value that an operand takes: opened if it is a stored optional, and settled in source order.</summary>
    Expr Finished(Expr e, Syntax s) {
        if (ScriptSymbol.Is(e.Type)) {
            return Bad("T011", s.Span, new($"Script `{s.Text}` is not a value") { Help = "Ask for `running` or `left`." }, Stand(s.Span, $"{s.Text}.running"));
        }
        e = Opened(Quick(e, s));
        if (e is not (Read or MemoryRead { Type: Ty.Record })) {  // Locals are checked at declaration; memory structs are checked per member.
            Held(e.Type, s.Span, Flexible(s) ? null : s.Span, _ => "0");
        }
        e = Settled(e, s.Span);
        return e.Type is Ty.Plain { Limits: not null } ? e with { Type = e.Type.Bare } : e;
    }

    /// <summary>Unpacks a stored optional value (<c>T?</c>) into its payload and presence flag.</summary>
    /// <remarks>What was just filled in, <c>none</c>, and a choice between two show both as they are, so nothing is packed to be unpacked.</remarks>
    Expr Opened(Expr e) => e.Type is not Ty.Enum { Optional: true } kept ? e
        : kept.Some.Of is not Ty.Array && Shown(e, new Ty.Maybe(kept.Some.Of!)) is { } shown ? shown
        : kept.Some.Of is Ty.Array many ? e is not MemoryRead place ? e
            : new Build(new Ty.Maybe(new Ty.View(many.Element, false, (uint)many.Count)), new Expr[] { Past(place.At, kept.Placed.Room), Present(place) })
        : Once(e, x => new Build(new Ty.Maybe(kept.Some.Of!), new Expr[] { new Taken(kept.Some.Of!, x, kept.Some), new Comparison(Cmp.Ne, new Taken(kept.Number, x, null), Constant(kept.Number, 0)) }));

    Expr? Shown(Expr e, Ty.Maybe maybe) => e switch {
        Filled { Holds: { } value } => new Build(maybe, new[] { value, Constant(Ty.Bool, 1) }),
        Choose c => c with { Type = maybe, A = Opened(c.A), B = Opened(c.B) },
        Literal { Range: { Low.IsZero: true, High.IsZero: true } } => None(maybe),
        Build b when b.Parts.All(p => p is Literal { Range: { Low.IsZero: true, High.IsZero: true } }) => None(maybe),
        _ => null,
    };

    static Expr None(Ty.Maybe maybe) => new Build(maybe, maybe.Leaves.Select(l => (Expr)new Literal(new Ty.Plain(l), Enumerable.Repeat(UInt128.Zero, l.Lanes).ToArray())).ToArray());

    /// <summary>Tests whether an optional array in memory has arrived.</summary>
    static Expr Present(MemoryRead place) => new Comparison(Cmp.Ne, new MemoryRead(Byte, place.At), Constant(Byte, 0));

    static bool IsNone(Syntax s) => s is { Kind: SyntaxKind.Name, Text: "none" };

    /// <summary>Binds an expression expected to produce a stored optional value (<c>T?</c>).</summary>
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

    /// <summary>Returns whether a call that may give `none` gives a value, a member of a population lives, or a name is somebody's. Null for anything else.</summary>
    Expr? Arrived(Syntax s) {
        while (s.Kind == SyntaxKind.Group && s.Nodes.Count == 1) s = s.Nodes[0];
        if (s.Kind == SyntaxKind.Element && s.Nodes.Count == 2 && PopulationAt(s.Nodes[0]) is not null) {
            return BindPlace(s.Nodes[0], null) is MemoryRead { Type: Ty.Population p } at && Fit(s.Nodes[1], p.Name) is { Type.IsUnknown: false } id ? Lives(s, at, p, id) : UnknownValue;
        }
        if (s.Kind is SyntaxKind.Name or SyntaxKind.Select or SyntaxKind.Element && Quiet().BindPlace(s, null).Type is Ty.Record { Names: not null }) {
            return Once(BindPlace(s, null), name => new Comparison(Cmp.Ne, Part(name, Ty.U32, 1, 1, -1), Constant(Ty.U32, 0)));
        }
        if (s.Kind != SyntaxKind.Invoke || Quiet().BindPlace(s, null).Type is not Ty.Maybe || BindPlace(s, null) is not { Type: Ty.Maybe maybe } answer) {
            return null;
        }
        var (store, name) = Keep(answer);
        return After(store, Answer(name, maybe).There);
    }

    /// <summary>Returns the optional enum type of a variable, member, or element expression, or null otherwise.</summary>
    Ty.Enum? KeptIn(Syntax s) => s.Kind == SyntaxKind.Group && s.Nodes.Count == 1 ? KeptIn(s.Nodes[0])
        : s.Kind is SyntaxKind.Name or SyntaxKind.Select or SyntaxKind.Element && !IsNone(s) ? Quiet().BindPlace(s, null).Type is Ty.Enum { Optional: true } kept ? kept : null : null;

    /// <summary>Checks that a <c>u64x4</c> operation has a direct CPU lowering (clamps and integer casts expand per lane).</summary>
    Expr Quick(Expr e, Syntax s) {
        static bool Four(Expr e) => e.Type.Pir is { Kind: Kind.U64, Lanes: 4 };
        static bool Half(Expr e) => e.Range.High <= uint.MaxValue;
        var product = e is Operate { Op: Arith.Mul, Mode: not Mode.Sat };
        var quick = e switch {
            Operate o => !Four(o) || o.Mode != Mode.Sat && o.Op switch {
                Arith.Add or Arith.And or Arith.Or or Arith.Xor => true,
                Arith.Shl or Arith.Shr => o.B is Literal { Type.Pir.IsVector: false },
                Arith.Mul => Half(o.A) && Half(o.B),
                Arith.Sub or Arith.Div or Arith.Rem or Arith.Min or Arith.Max or Arith.Rotl or Arith.Rotr => false,
            },
            Apply a => !Four(a.A) || a.Op == UnaryOp.Not,
            Cast c => !Four(c) && !Four(c.A) || c.Type.Pir is { IsInt: true } && c.A.Type.Pir is { IsInt: true },
            _ => true,
        };
        if (quick || where == Where.Shader) return e;
        if (Acts(s)) {
            return Bad("T034", s.Span, new("Cannot split `u64x4` operation across lanes because it contains a call") {
                Note = "Expanding to four lanes would repeat the call.",
                Help = "Save the call result with `let` first.",
            }, Stand(s.Span, Zero(e.Type)));
        }
        return Bad("T034", s.Span, product
            ? new("Cannot prove that `u64x4` multiply operands are below `2^32` in every lane") {
                Help = "Narrow or check the operands, or multiply lane by lane.",
            }
            : new("`u64x4` does not support this operation directly on CPU") {
                Help = "Apply the operation to each lane separately.",
            }, Stand(s.Span, $"({string.Join(", ", Enumerable.Range(0, 4).Select(k => Laned(s, k)))})"));
    }

    /// <summary>Formats one lane of a vector expression as source text.</summary>
    string Laned(Syntax s, int lane) {
        if (s.Kind == SyntaxKind.Group && s.Nodes.Count == 4) {
            return s.Nodes[lane].Text;
        }
        // Select the lane in both arms and keep the scalar condition intact.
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

    /// <summary>Binds a value or addressable memory place (for member access, indexing, assignment, or <c>&amp;</c>).</summary>
    Expr BindPlace(Syntax s, Ty? want, bool writable = false) {
        if (Lost(s.Span)) {
            untold.Add(s.Span);
            return UnknownValue;
        }
        // Only the state root acquires write access; indices and other arguments keep their own context.
        var saved = writing;
        if (where == Where.Tick && (writable || want is Ty.View { Writes: true }) && RootOf(s, slices: true) is { Kind: SyntaxKind.Name } root
            && Find(root.Text) is { Kind: VariableKind.State, Type.InPlace: true }) {
            writing = root.Span;
        }
        // Propagate declared ranges through grouping and conditionals, not into formula operands.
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
            Local(taken, of.Span);
            // `d.swim.ticks_left` of what `if let d = shown(ducks[n])` found.
            if (s is { Kind: SyntaxKind.Select, Nodes: [{ Kind: SyntaxKind.Select } script] } && s.Token(TokenKind.Name) is { } asks && s.TextOf(asks) is "ticks_left" or "running" && NamesScript(script)) {
                return Sample(s, script, from) is { } stands && ScriptSymbol.Is(stands.Type) ? ScriptShown(s, s, stands, s.TextOf(asks)) : UnknownValue;
            }
            return Sample(s, s, from) is { } part ? ShownAt(s.Span, s.Span, part) : UnknownValue;
        }
        // Fold untyped integer expressions before testing whether the target holds the result.
        if (s.Kind is SyntaxKind.Group or SyntaxKind.Unary or SyntaxKind.Binary or SyntaxKind.Invoke && Numbers(s) == Bare.Whole
            && Ungroup(s) is not ({ Kind: SyntaxKind.Number } or { Kind: SyntaxKind.Unary, Nodes: [{ Kind: SyntaxKind.Number }] }) && Exactly(s) is { } made) {
            if (want?.Pir is { } to && (to.IsFixed || to.IsFloat) && Inexact(s, to.Element) is { } lost) return lost;
            return Number(s, want, made.Sign < 0, BigInteger.Abs(made).ToString(CultureInfo.InvariantCulture));
        }
        // A conditional can prevent folding. Preserve integer division and check for a lost remainder before converting.
        if (want?.Pir is { } goes && (goes.IsFixed || goes.IsFloat) && s is { Kind: SyntaxKind.Binary, Operator: { } by } && Numbers(s) == Bare.Whole
            && ArithOf(by.Kind) is { } of0 && of0 is not (Arith.Add or Arith.Sub or Arith.Mul)) {
            var e = Bind(s, null);
            return e.Type.IsUnknown ? e : Remainderless(e, goes.Element, s.Span, of0 == Arith.Div ? s.Nodes[0] : s) ?? AsNumber(e, goes.Element, s.Span);
        }
        if (where == Where.Shader && s.Kind is SyntaxKind.Select or SyntaxKind.Element && Asking(RootOf(s)) is { } input) {
            return Bad("E005", s.Span, new($"Cannot read live state field `{input.Name}` directly in a shader") {
                Help = $"Wrap it in `shown({s.Text})`.",
            }, Replace(s.Span, $"shown({s.Text})"));
        }
        switch (s.Kind) {
            case SyntaxKind.Number: return Number(s, want, false);
            case SyntaxKind.Text: return String(s, want);
            case SyntaxKind.Match: return MatchValue(s, want);
            case SyntaxKind.Block when where == Where.Constant && want is not null: return BlockValue(s, want);
            case SyntaxKind.Block:
                return Bad("T022", s.Span, new(where == Where.Constant ? "A constant whose value is a block says its type" : "A block has a value only in a constant") {
                    Help = where == Where.Constant ? "Write the type after the name, as in `const square: u32 = { ... }`." : "Write its statements before, and the value in its place.",
                }, Stand(s.Span, "0"));
            case SyntaxKind.Name: return Named(s, want);
            case SyntaxKind.ArrayType or SyntaxKind.ViewType: return Bad("T011", s.Span, new("Expected a value, but found a type") {
                    Help = "Pass a value or construct an instance of this type.",
                }, Stand(s.Span, "0"));
            case SyntaxKind.List when where == Where.Constant && want is Ty.View { IsRun: true } run: return Run(s, run);
            case SyntaxKind.List when s.Nodes.Count == 0 && where is not (Where.Shader or Where.Constant) && want is Ty.View { One: false, Count: null } none: return View(none, Constant(Ty.Ptr, 0), Number(0));
            case SyntaxKind.List: return want is { IsUnknown: true } ? UnknownValue : want is null ? Bad("T011", s.Span, new("Cannot infer an array type for this list") {
                    Help = "For a table, declare `const table: [u32; 2] = [1, 2]`. For a vector, use parentheses.",
                }, Stand(s.Span, "0"))
                : want is Ty.Population ? Bad("T011", s.Span, new("A population is not written as a list") { Help = "Use `clear()` to remove all members, and `add(...)` for each new one." }, Stand(s.Span, "0"))
                : Bad("T011", s.Span, new($"Expected `{want}`, but found an array literal") {
                    Help = want.Pir is { IsVector: true } ? "Use parentheses `(...)` for a vector." : null,
                }, Stand(s.Span, want.Pir is { IsVector: true } ? $"({s.Text[1..^1]})" : Zero(want)));
            case SyntaxKind.Group: return s.Nodes.Count == 1 ? Bind(s.Nodes[0], want) : Tuple(s, want);
            case SyntaxKind.Unary: return Unary(s, want);
            case SyntaxKind.Binary: return Binary(s, want, Mode.Proved);
            case SyntaxKind.Conditional: return Conditional(s, want);
            case SyntaxKind.Instead: return Instead(s, want);
            case SyntaxKind.Dotted: return Dotted(s, want);
            case SyntaxKind.Select when want is Ty.Enum known && TypeNamed(s.Nodes[0]) is Ty.Enum named && (named == known || where == Where.Shader && (named.Name, named.Home) == (known.Name, known.Home)) && s.Token(TokenKind.Name) is { } shorter:
                diagnostics.Fix("T037", source, s.Span, new($"Redundant enum qualifier `{known}`") {
                    Help = $"Write `.{s.TextOf(shorter)}` instead.",
                }, Replace(s.Span, $".{s.TextOf(shorter)}"));
                return ValueOf(known, s.TextOf(shorter), shorter.Span, s.Span);
            case SyntaxKind.Select: return Selected(s, want);
            case SyntaxKind.Element: return Element(s);
            case SyntaxKind.Part: return PartOf(s);
            case SyntaxKind.Invoke: return Call(s, want);
            default: return UnknownValue;
        }
    }

    // ---- Literals

    /// <summary>True when an untyped decimal placeholder edit should suggest <c>float32</c> instead of <c>fixed64</c>.</summary>
    bool InFloats => where == Where.Shader || current.Parameters.Select(p => p.Type).Append(current.Result).Any(t => t.Pir is { IsFloat: true });

    /// <summary>True when an expression just checked lacked an inferred type so callers avoid propagating guesses.</summary>
    bool open;

    /// <summary>Returns <c>i32</c> for untyped integer expressions, or reports T039 for untyped decimals and vectors.</summary>
    Ty Alone(params Syntax[] terms) {
        return terms.Max(Numbers) == Bare.Whole ? terms.Select(TypeNamedIn).FirstOrDefault(t => t is not null) ?? Ty.I32 : Unsettled(terms);
    }

    /// <summary>
    /// Returns the integer type that a known number in <paramref name="s"/> names, or null: <c>greatest(u32) - 1</c> alone is a <c>u32</c>, and the length of a table a <c>u64</c> as
    /// any other length. The condition of a conditional says nothing about its value.
    /// </summary>
    Ty? TypeNamedIn(Syntax s) => EndOf(s) ?? (IsTableLength(s) ? Ty.U64 : null) ?? s.Nodes.Skip(s.Kind == SyntaxKind.Conditional ? 1 : 0).Select(TypeNamedIn).FirstOrDefault(t => t is not null);


    /// <summary>Returns whether <paramref name="s"/> is a literal number or names a constant without a type.</summary>
    bool IsNumber(Syntax s) => s.Kind == SyntaxKind.Number || Known(s) is not null;

    /// <summary>Collects literals and untyped constants that can determine an expression's numeric type (skipping conditional conditions).</summary>
    IEnumerable<Syntax> BareNumbers(Syntax s) => IsNumber(s) || IsBits(s) ? [s] : s.Nodes.Skip(s.Kind == SyntaxKind.Conditional ? 1 : 0).SelectMany(BareNumbers);

    /// <summary>Name span and initializer of an unannotated <c>let</c>/<c>var</c> holding only untyped literals.</summary>
    (Span Name, Syntax Value)? nameless;
    Span? untyped;

    /// <summary>Returns whether the expression is built from untyped numbers, ignoring conditions.</summary>
    bool IsBare(Syntax s) => IsNumber(s) ? Flexible(s) : Alike(s)?.All(IsBare) == true;

    /// <summary>Returns the lane count of an untyped numeric expression.</summary>
    static int LanesOf(Syntax s) => s.Kind switch {
        SyntaxKind.Group when s.Nodes.Count > 1 => s.Nodes.Sum(LanesOf),
        SyntaxKind.Conditional when s.Nodes.Count == 3 => s.Nodes.Skip(1).Max(LanesOf),
        _ => Alike(s)?.Select(LanesOf).DefaultIfEmpty(1).Max() ?? 1,
    };

    /// <summary>Reports T039 for untyped literals whose type cannot be inferred from context. In a shader a fraction can only be a <c>float32</c>.</summary>
    Ty Unsettled(IReadOnlyList<Syntax> terms, Ty? otherwise = null) {
        if (where == Where.Shader && terms.SelectMany(BareNumbers).Any(n => Numbers(n) == Bare.Fraction)) return Ty.Float32;
        var likely = InFloats ? Ty.Float32 : otherwise ?? Ty.Fixed64;
        open = true;
        var numbers = terms.Where(Flexible).SelectMany(BareNumbers).ToList();
        if (numbers.Count == 0) {
            foreach (var term in terms) {
                Unwrapped(() => Bind(term, null));
            }
            return likely;
        }
        var at = numbers.FindIndex(n => Numbers(n) == Bare.Fraction) is >= 0 and var i ? numbers[i] : numbers[0];
        if (nameless is { } let && numbers.Count > 1 && BareNumbers(let.Value).Select(n => n.Span).ToList() is var its && numbers.TrueForAll(n => its.Contains(n.Span))) {
            // A single annotation can settle several literals in this initializer.
            if (untyped != let.Name) {
                untyped = let.Name;
                likely = LanesOf(let.Value) is > 1 and <= 4 and var lanes ? new Ty.Plain(PType.Vec(likely.Pir!.Kind, lanes)) : likely;
                var name = Text(let.Name);
                Error("T039", let.Name, new($"Cannot infer type for `{name}`") {
                    Help = $"Add a type annotation, such as `{name}: {likely}`.",
                }, StandAt(let.Name.End, $": {likely}"));
            }
            return Ty.Unknown;
        }
        var what = at.Kind == SyntaxKind.Number ? "literal" : "constant";
        if (chosen is { Name.Length: > 0 } c && (c.Kind.IsFixed || c.Kind == Kind.Float32) && (otherwise is null || otherwise.Pir?.Kind == c.Kind)) {
            Error("T039", at.Span, new($"Cannot infer type for {what} `{at.Text}`") {
                Help = $"Wrap it in `{c.Name}(...)`, for example `{c.Name}({at.Text})`.",
            }, Stand(at.Span, $"{c.Name}({at.Text})"));
            return new Ty.Plain(PType.Of(c.Kind));
        }
        Error("T039", at.Span, new($"Cannot infer type for {what} `{at.Text}`") {
            Help = at.TakesSuffix ? $"Add a type suffix, for example `{at.Text}{likely}`." : $"Give it a type here, for example `{likely}({at.Text})`.",
        }, WithType(at, $"{likely}"));
        return likely;
    }

    /// <summary>Proposes a type using a suffix where allowed, otherwise a conversion.</summary>
    Edit WithType(Syntax number, string type) => number.TakesSuffix ? StandAt(number.Span.End, type) : Stand(number.Span, $"{type}({number.Text})");

    /// <summary>Peer expression providing contextual type for an untyped literal.</summary>
    Syntax? met;
    /// <summary>The other operand of an untyped literal.</summary>
    Syntax? facing;

    /// <summary>Proposes widening a unit64 expression. A fixed64 factor preserves the exact product until storage.</summary>
    Edit Wider(Syntax s) => Factors(s).Where(f => f.Kind == SyntaxKind.Number && Flexible(f)).ToList() is [var bare, ..]
        ? WithType(bare, "fixed64") : Stand(s.Span, $"fixed64({s.Text})");

    static IEnumerable<Syntax> Factors(Syntax s) => s is { Kind: SyntaxKind.Group, Nodes.Count: 1 } or { Kind: SyntaxKind.Binary, Operator: { Kind: TokenKind.Star } } or { Kind: SyntaxKind.Unary, Operator: { Kind: TokenKind.Minus } }
        ? s.Nodes.SelectMany(Factors) : [s];

    Expr Number(Syntax s, Ty? want, bool negative, string? told = null) {
        if (want is { IsUnknown: true }) {
            if (Refused || IsBeside) {
                return UnknownValue;
            }
            want = null;
        }
        var written = told ?? s.Letter ?? s.Text;
        var digitsEnd = Tokens.DigitsOf(written);
        var (text, said) = (written[..digitsEnd], Plains.GetValueOrDefault(written[digitsEnd..]));
        if (said is null && digitsEnd < written.Length) {
            // Invalid suffix error was already reported by the lexer.
            return UnknownValue;
        }
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        var whole = hex || !text.Contains('.');
        // Defer non-numeric context mismatch to the caller rather than reporting a bogus literal type.
        var type = said?.Pir ?? (want?.Pir is { } w && w.IsNumeric ? w.Element : (want is null ? Alone(s) : whole ? Ty.I32 : InFloats ? Ty.Float32 : Ty.Fixed64).Pir!);
        if (hex) {
            var digits = new string([.. text.Skip(2).TakeWhile(char.IsAsciiHexDigit)]);
            // A leading zero keeps the number positive.
            text = BigInteger.Parse("0" + digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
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
                if (ft == Kind.Unit64) return Bad("T002", s.Span, new($"{Quoted(hex ? (negative ? "-" : "") + written[..digitsEnd] : text, "This number")} rounds outside the range of `unit64`") {
                    Note = "`unit64` holds values from `-2` inclusive to `2` exclusive.",
                    Help = "Use a value in range or switch to `fixed64`.",
                }, met is { } other ? Wider(other) : Stand(s.Span, negative ? "2" : "1.9999999999999999998"));
                var limit = (Formats.Fixed.Max(ft) >> Formats.Fixed.Bits(ft)).ToString(CultureInfo.InvariantCulture) + (1m - 1m / Formats.Fixed.Scale(ft)).ToString(".################", CultureInfo.InvariantCulture);
                return Bad("T002", s.Span, new($"{Quoted(hex ? (negative ? "-" : "") + written[..digitsEnd] : text, "This number")} is outside the range of `{ty}` after rounding") {
                    Note = $"`{ty}` holds `-{limit}..={limit}`.",
                    Help = $"Use a value within `-{limit}..={limit}` or a wider type.",
                }, Stand(s.Span, told is not null && negative ? "-" + limit : limit));
            }
        }
        if (type.IsFloat) {
            return new Literal(ty, new UInt128[] { (uint)BitConverter.SingleToInt32Bits(float.Parse(text, CultureInfo.InvariantCulture)) });
        }
        if (!whole) {
            var rounded = Math.Round(decimal.TryParse(text, CultureInfo.InvariantCulture, out var d) ? d : 0).ToString(CultureInfo.InvariantCulture);
            return Bad("T003", s.Span, new($"Expected an integer literal for `{ty}`, but found `{text}`") {
                Help = facing is { } peer && Quoted(peer.Text, "") is { Length: > 0 }
                    ? $"Convert the other operand, as in `{(where == Where.Shader ? "float32" : "fixed64")}({(peer.Kind == SyntaxKind.Group ? peer.Text[1..^1] : peer.Text)})`, if the fractional part matters."
                    : $"Use a {(where == Where.Shader ? "floating-point" : "fixed-point")} type if the fractional part matters.",
            }, Stand(s.Span, rounded.TrimStart('-')));
        }
        var range = Range.Of(type);
        if (text.Length > MostDigits || !BigInteger.TryParse(text, CultureInfo.InvariantCulture, out var n) || n < range.Low || n > range.High) {
            var limit = BigInteger.Abs(negative ? range.Low : range.High).ToString(CultureInfo.InvariantCulture);
            return Bad("T002", s.Span, new(text.Length > MostDigits ? $"Integer literal is too long for `{ty}`" : $"{Quoted(hex ? (negative ? "-" : "") + written[..digitsEnd] : text, "This integer")} is outside the range of `{ty}`") {
                Note = $"`{ty}` holds `{range.Low}..={range.High}`.",
                Help = $"Use a value within `{range.Low}..={range.High}` or a wider integer type.",
            }, Stand(s.Span, told is not null && negative && !range.Low.IsZero ? "-" + limit : limit));
        }
        return Constant(ty, n);
    }

    Expr Bad(string code, Span span, Message message, params Edit[] fix) {
        Error(code, span, message, fix);
        return UnknownValue;
    }

    /// <summary>The most characters of a whole number: one of 256 bits has 78 digits, and a sign.</summary>
    const int MostDigits = 80;

    /// <summary>Creates a scalar constant literal from a raw integer, fixed-point raw value, or boolean (0 or 1).</summary>
    static Literal Constant(Ty type, BigInteger value) => new(type, Literals.Words(type.Scalar!, value)) { Range = Range.Exactly(value) };

    /// <summary>Interns a UTF-8 string literal in a content-addressed module table (empty strings yield null pointer).</summary>
    Expr Text(string text) {
        if (text.Length == 0) { return Constant(Ty.Ptr, 0); }
        Did(new KeptBody.Deed.Interned(text));
        if (!strings.TryGetValue(text, out var name)) {
            var bytes = System.Text.Encoding.UTF8.GetBytes(text);
            name = $"{TextName}{Digest.Of(bytes).ToString()[..16]}";
            strings.Add(text, name);
            module.Tables.Add(new Table(name, PType.Of(Kind.U8), bytes.Select(b => (UInt128)b).ToArray()));
        }
        return new SymbolAddress(name);
    }

    Expr String(Syntax s, Ty? want) {
        var text = s.Tree.ValueAt(s.First)!;
        if (want == Ty.Ptr) {
            Node(s.Span, "it takes the address of text");
            return Text(text + "\0");  // Pointer arguments include the NUL terminator. A view carries the UTF-8 byte count instead.
        }
        current.Effect |= Effect.Sim;
        return View(new Ty.View(Byte, false), Text(text), Number(System.Text.Encoding.UTF8.GetByteCount(text)));
    }

    /// <summary>Records a node-only operation (raw memory, host, or foreign calls), rejecting it in simulation and shaders.</summary>
    /// <summary>Why code that asks for the processor stays out of simulation.</summary>
    const string AsksWhich = "it asks which processor this is", AsksStates = "it asks which processor state the OS enables";
    /// <summary>What an author who asks for the processor is to do instead.</summary>
    const string AnyProcessor = "Write the plain operation. Each kind of processor gets code of its own for it, with the same result.";

    void Node(Span span, string what, bool beyond = false) {
        if (where is Where.Tick or Where.Migrate) {
            Outermost("E002", span);
            Error("E002", span, new($"Simulation cannot run this operation because {what}") {
                Help = what is AsksWhich or AsksStates ? AnyProcessor : "Move this work outside simulation.",
            }, Stand(span, "0"));
        } else if (where == Where.Shader) {
            Outermost("E003", span);
            Error("E003", span, new($"A shader cannot run this operation because {what}") {
                Note = "This operation requires node code.",
                Help = "Compute the value outside the shader.",
            }, Stand(span, "0"));
        }
        current.Node ??= what;
        current.Beyond ??= beyond ? (span, what) : null;
    }

    /// <summary>Retracts nested node-only diagnostics superseded by an enclosing one at <paramref name="span"/>.</summary>
    void Outermost(string code, Span span) {
        if (node is { } told && told != span && span.Start <= told.Start && told.End <= span.End) {
            diagnostics.Retract(code, source, told);
            untold.RemoveAll(u => told.Start <= u.Start && u.End <= told.End);
        }
        node = span;
    }
    Span? node;

    /// <summary>Checks that a value's leaf types are permitted in simulation (no floats) or shaders (<c>bool</c>, <c>i32</c>, <c>u32</c>, <c>float32</c>).</summary>
    void Held(Ty type, Span span, Span? mend, Func<PType, string> fix) {
        Touch(type, span, current);
        var shader = where == Where.Shader;
        if (mend is not { } at || !shader && where is not (Where.Tick or Where.Migrate) || span.Start <= refused.Start && refused.End <= span.End
            || type.Leaves.FirstOrDefault(l => shader ? !l.OnGpu : l.IsFloat) is not { } leaf) {
            return;
        }
        refused = span;
        Error(shader ? "E003" : "E001", span, shader ? new($"Type `{leaf}` is not supported in shaders") {
                Note = "Use `bool`, 32-bit or 64-bit integers, `fixed64`, `unit64`, `float32` or vectors of these.",
                Help = "Convert the value to a supported shader type or read it with `shown(...)`.",
            }
            : new($"Cannot use floating-point type `{leaf}` in simulation") {
                Note = Floating,
                Help = "Use `fixed64`, or move this calculation into a graphics pass.",
            }, Stand(at, fix(leaf)));
    }

    const string Floating = "Simulation excludes floating-point numbers so results stay bit-identical across machines.";

    /// <summary>Last span reported by <see cref="Held"/>, used to suppress nested duplicate errors.</summary>
    Span refused = Span.At(-1);

    // Look through operations whose result and operands share a number type, before folding any operand.
    enum Bare { Whole, Fraction, Typed }

    /// <summary>The integer type whose end <c>greatest</c> or <c>least</c> names in <paramref name="s"/>, or null.</summary>
    Ty.Plain? EndOf(Syntax s) => s.Kind == SyntaxKind.Invoke && s.Nodes.Count > 0 && s.Nodes[0] is { Kind: SyntaxKind.Name, Text: "greatest" or "least" } name && !functions.ContainsKey(name.Text) && !constants.ContainsKey(name.Text)
        && ArgumentsOf(s) is [{ Name: null, Value: var of }] && NumberNamed(of) is { Type: { IsInt: true, IsVector: false } } type ? type : null;

    /// <summary>Whether <paramref name="s"/> is <c>length</c> of a constant table: a number that is known here.</summary>
    bool IsTableLength(Syntax s) => IsLength(s) && !functions.ContainsKey("length") && ArgumentsOf(s) is [{ Value: var table }]
        && (table.Kind == SyntaxKind.Name && !locals.ContainsKey(table.Text) && constants.TryGetValue(table.Text, out var own) && !Untyped(own) || Others(table) is not null);

    /// <summary>Whether <paramref name="s"/> is the width of a type, <c>bits(u32)</c>: a number that is known here.</summary>
    static bool IsBits(Syntax s) => s.Kind == SyntaxKind.Invoke && s.Nodes.Count > 0 && s.Nodes[0] is { Kind: SyntaxKind.Name, Text: "bits" };

    /// <summary>Whether <paramref name="s"/> cuts its operand to a width, which a type named in it supplies: <c>~greatest(u8)</c>, <c>wrap(greatest(u8) + 1)</c>.</summary>
    bool CutsToNamedType(Syntax s) => (s.Kind == SyntaxKind.Unary && s.Operator is { Kind: TokenKind.Tilde }
        || s.Kind == SyntaxKind.Invoke && s.Nodes.Count > 0 && s.Nodes[0] is { Kind: SyntaxKind.Name, Text: "wrap" or "sat" }) && TypeNamedIn(s) is not null;

    Bare Numbers(Syntax s) => s.Kind switch {
        SyntaxKind.Unary or SyntaxKind.Invoke when CutsToNamedType(s) => Bare.Typed,
        SyntaxKind.Number when s.Letter is not null => Bare.Whole,
        SyntaxKind.Number => Tokens.DigitsOf(s.Text) < s.Text.Length ? Bare.Typed : s.Text.Contains('.') ? Bare.Fraction : Bare.Whole,
        SyntaxKind.Name or SyntaxKind.Select => Known(s) is { } k ? k.Whole ? Bare.Whole : Bare.Fraction : Bare.Typed,
        SyntaxKind.Dotted => Bare.Whole,
        SyntaxKind.Invoke when s.Nodes.Count > 0 && (s.Nodes[0].Kind == SyntaxKind.Dotted || IsBits(s)) => Bare.Whole,
        SyntaxKind.Invoke when EndOf(s) is not null || IsTableLength(s) => Bare.Whole,
        SyntaxKind.Group when s.Nodes.Count > 1 => s.Nodes.Max(Numbers) == Bare.Typed ? Bare.Typed : Bare.Fraction,
        SyntaxKind.Group or SyntaxKind.Unary or SyntaxKind.Binary when s.Nodes.Count > 0 && !s.Has("not") => s.Nodes.Max(Numbers),
        SyntaxKind.Conditional when s.Nodes.Count == 3 => s.Nodes.Skip(1).Max(Numbers),
        SyntaxKind.Invoke when ShortClamp(s) => Bare.Typed,
        SyntaxKind.Invoke when s.Nodes.Count > 0 && s.Nodes[0].Kind == SyntaxKind.Name && s.Nodes[0].Text is "min" or "max" or "abs" or "clamp" or "wrap" or "sat"
            => ArgumentsOf(s).Select(a => Numbers(a.Value)).DefaultIfEmpty(Bare.Typed).Max(),
        _ => Bare.Typed,
    };

    /// <summary>Returns whether an untyped numeric expression contains a decimal literal.</summary>
    bool Divided(Syntax s) => Numbers(s) == Bare.Fraction && (IsNumber(s) || s.Nodes.Any(Divided));

    bool Flexible(Syntax s) => Numbers(s) != Bare.Typed;

    /// <summary>Returns child expressions sharing the same numeric type, or null otherwise.</summary>
    static IEnumerable<Syntax>? Alike(Syntax s) => s.Kind switch {
        SyntaxKind.Group or SyntaxKind.Unary when s.Nodes.Count > 0 && !s.Has("not") => s.Nodes,
        SyntaxKind.Binary when s.Operator is { Kind: TokenKind.Plus or TokenKind.Minus or TokenKind.Star or TokenKind.Slash } => s.Nodes,
        SyntaxKind.Conditional when s.Nodes.Count == 3 => s.Nodes.Skip(1),
        SyntaxKind.Invoke when s.Nodes.Count > 0 && s.Nodes[0] is { Kind: SyntaxKind.Name, Text: "min" or "max" or "abs" or "clamp" } => ArgumentsOf(s).Select(a => a.Value),
        _ => null,
    };

    /// <summary>Returns child expressions sharing a numeric type, including the vector argument of <c>sum</c>.</summary>
    IEnumerable<Syntax>? Summands(Syntax s) => CalleeOf(s) == Called.Sum ? ArgumentsOf(s).Select(a => a.Value) : Alike(s);

    /// <summary>Looks for a product of a typed expression and an integer or untyped factor.</summary>
    bool Scales(Syntax s) => Summands(s)?.ToList() is { } parts
        && (s is { Kind: SyntaxKind.Binary, Operator.Kind: TokenKind.Star } && !parts.All(Flexible) && parts.Any(p => Flexible(p) || Counts(p)) || parts.Any(Scales));

    /// <summary>Tests for at least one typed integer and only integers or untyped numbers among like operands.</summary>
    bool Counts(Syntax s) => s.Kind == SyntaxKind.Name ? (Find(s.Text)?.Type ?? Own(s))?.Pir is { IsInt: true }
        : Alike(s)?.ToList() is { } parts ? parts.Any(Counts) && parts.All(p => Flexible(p) || Counts(p)) : !Flexible(s) && Own(s)?.Pir is { IsInt: true };

    /// <summary>Returns whether an expression contains a <c>fixed64</c> operand.</summary>
    bool HoldsFixed64(Syntax s) {
        if (Flexible(s)) return false;
        if (Summands(s) is not { } parts) return Own(s)?.Pir?.Kind == Kind.Fixed64;
        if (s.Kind != SyntaxKind.Conditional) return parts.Any(HoldsFixed64);
        // Narrow flow per branch because an arm may depend on its condition.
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

    /// <summary>Supplies missing fixed64 context when a scaled product and a fixed64 occur among like operands.</summary>
    Ty? Shared(Ty? want, params IEnumerable<Syntax> parts) => want is null && parts.Any(Scales) && parts.Any(HoldsFixed64) ? Ty.Fixed64 : want;

    static Ty ElementOf(Ty type) => type.Pir is { IsVector: true } v ? new Ty.Plain(v.Element) : type;

    /// <summary>Checks a parenthesized vector tuple or synthetic vertex-output tuple.</summary>
    Expr Tuple(Syntax s, Ty? want, bool clamp = false) {
        if (want is Ty.Record { Name: Given } given) {
            if (s.Nodes.Count != given.Members.Count) {
                return Bad("T018", s.Span, new($"Stage expects {given.Members.Count} output values, but found {s.Nodes.Count}") {
                    Note = $"Expected {string.Join(", ", given.Members.Select(m => $"`{m.Name}: {m.Type}`"))}.",
                    Help = $"Return a tuple of {given.Members.Count} matching output values.",
                }, Stand(s.Span, $"({string.Join(", ", given.Members.Select(m => Zero(m.Type)))})"));
            }
            var each = s.Nodes.Zip(given.Members, (n, m) => Unwrapped(() => Fit(n, m.Type))).ToArray();
            return each.Any(e => e.Type.IsUnknown) ? UnknownValue : new Build(given, each);
        }
        if (want is Ty.Record { Positional: true } row) return RecordValue(s, row);
        var target = want?.Pir is { IsVector: true } v ? v : null;
        want = Shared(want, s.Nodes);
        var element = want?.Pir is { } t && (t.IsVector || t.IsNumeric) ? new Ty.Plain(t.Element) : null;
        if (element is null) {
            // Prefer a fixed-point lane over an integer lane outside floating-point contexts.
            foreach (var n in s.Nodes) {
                var own = Own(n);
                if (own?.Pir is { } p && (element is null || !p.IsInt)) {
                    element = new Ty.Plain(p.Element);
                    if (!p.IsInt) break;
                }
                // Propagate an earlier error to suppress cascading untyped-literal errors.
                if (own is { IsUnknown: true }) want = own;
            }
            if (element?.Pir is { IsInt: true } && s.Nodes.Any(n => Flexible(n) && Divided(n))) element = (Ty.Plain)(InFloats ? Ty.Float32 : Ty.Fixed64);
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
            // A lane is a place of the vector's type, and may be given several lanes at once.
            var e = clamp ? ClampTo(s, n, lane) : TakesWhole(lane) && !(Own(n)?.Pir is { IsVector: true }) ? Fit(n, lane.Bare) : Bind(n, lane);
            if (e.Type.IsUnknown) {
                return UnknownValue;
            }
            e = AsNumber(e, element.Type, n.Span);
            if (e.Type.IsUnknown) return UnknownValue;
            if (e.Type.Pir is null) {
                return Bad("T001", n.Span, new($"A tuple holds numbers, but {Quoted(n.Text, "this value")} is `{e.Type}`") {
                    Help = "Give each value a `let` of its own, or make a struct that holds them.",
                }, Apart(s) ?? Stand(n.Span, "0"));
            }
            if (e.Type.Pir is not { } p || p.Element != element.Type) {
                return Bad("T001", n.Span, new($"Vector element expects `{element}`, but found `{e.Type}`"), Convert(n.Span, e.Type, element, n.Text));
            }
            parts.Add(e);
            lanes += p.Lanes;
        }
        var need = target?.Lanes ?? lanes;
        if (want is Ty.Record r) {
            return Bad("T001", s.Span, new($"Expected struct `{r.Name}`, but found a tuple") {
                Help = "Construct the struct with named members.",
            }, Stand(s.Span, Zero(r)));
        }
        if (lanes != need || lanes is < 2 or > 4) {
            var goal = Math.Clamp(need, 2, 4);
            return Bad("T004", s.Span, new($"{(target is null ? "Vector" : $"`{want}`")} expects {(target is null ? "2 to 4" : need)} lanes, but found {lanes}") {
                    Help = $"Supply {(target is null ? "2 to 4" : need)} elements in this tuple.",
                },
                lanes < goal ? StandAt(s.Span.End - (s.Text.EndsWith(')') ? 1 : 0), string.Concat(Enumerable.Repeat(s.Nodes.Count == 0 ? "0, " : ", 0", goal - lanes)).TrimEnd(' ', ',')) : Stand(s.Span, Zero(new Ty.Plain(PType.Vec(element.Type.Kind, goal)))));
        }
        // There are no vectors of long numbers or of addresses. A tuple of them is a struct, so that `let (a, b) = (x, y)` takes it apart as any other.
        if (element.Type.IsWide || element.Type.Kind == Kind.Ptr) return new Build(new Ty.Record($"({string.Join(", ", parts.Select(_ => element))})", [.. parts.Select((_, i) => ("xyzw"[i..(i + 1)], (Ty)element))]), parts.ToArray());
        var vector = Vector(new Ty.Plain(PType.Vec(element.Type.Kind, lanes)), parts);
        if (!element.Type.IsFixed) return vector;
        if (parts.FirstOrDefault(p => p.LongNumber is not null) is { } longPart) return vector with { LongNumber = longPart.LongNumber };
        if (!parts.Any(p => p.Exact is not null)) return vector;
        var pack = Formula.Join(null, [.. parts.Select(Formula.Of)]);
        return vector with { Exact = pack };
    }

    /// <summary>The statement whose value is taken apart, as in <c>let (a, b) = (x, y)</c>.</summary>
    Syntax? unpacked;

    /// <summary>Writes that statement as one for each name, where <paramref name="tuple"/> is its value.</summary>
    Edit? Apart(Syntax tuple) {
        if (unpacked is not { } all || all.Child(SyntaxKind.Block) is not null || all.Nodes[^1].Span != tuple.Span || all.Child(SyntaxKind.Bindings) is not { } names || names.Nodes.Count != tuple.Nodes.Count) return null;
        var word = all.Kind == SyntaxKind.Var ? "var" : "let";
        var margin = new string(' ', source.Position(all.Span.Start).Column - 1);
        return new Edit(all.Span, string.Join($"\n{margin}", names.Nodes.Zip(tuple.Nodes, (name, value) => $"{word} {name.Text} = {value.Text}")));
    }

    /// <summary>Infers an expression's intrinsic type silently without reporting diagnostics; returns null if untyped.</summary>
    Ty? Own(Syntax s) {
        if (Flexible(s)) return null;
        if (chain is not var (first, types) || s.First != first) return Asked();
        return types.TryGetValue((s.End, choosing), out var known) ? known : types[(s.End, choosing)] = Asked();

        Ty? Asked() {
            var quiet = Quiet();
            var value = quiet.Bind(s, null);
            var type = value is ShownStruct seen ? seen.Place.Type : value.Type;
            return quiet.open ? null : type;
        }
    }

    /// <summary>Returns whether either untyped integer literal is negative.</summary>
    bool EitherNegative(Syntax a, Syntax b) => new[] { a, b }.Any(s => Quietly(s, Ty.I128) is Literal { Range.High.Sign: < 0 });

    Expr Quietly(Syntax s, Ty? want) => Quiet().Bind(s, want);

    /// <summary>
    /// True while the arguments of a generic call say their types. Operands of two whole types say none, so that the version is chosen by the others:
    /// a sum meets in the wider type only where nothing hangs on it.
    /// </summary>
    bool choosing;

    /// <summary>True when running inside a side-effect-free speculative checker.</summary>
    bool quietly;

    /// <summary>Creates a speculative checker sharing this module's declarations with isolated diagnostics.</summary>
    Checker Quiet(Diagnostics? to = null) {
        var quiet = new Checker(module.Syntax, to ?? new Diagnostics(), doors, module.Previous, null, broken) {
            where = where, flow = flow.Clone(), wrapping = wrapping, reachesOs = reachesOs, chosen = chosen, leftOpen = leftOpen,
            ahead = failing is null ? null : [], failing = failing, quietly = to is null, alone = alone, unshown = unshown, widest = widest, chain = chain, ownState = ownState, tried = showing || tried, choosing = choosing, cuts = cuts, scripts = scripts,
        };
        // Share signature so decimal inference knows whether `float32` is in scope, but use a fresh function object to isolate calls and effects.
        quiet.current.Result = current.Result;
        quiet.current.Parameters.AddRange(current.Parameters);
        (quiet.module.Answers, quiet.answered, quiet.recorder) = (module.Answers, answered, recorder);
        foreach (var (k, v) in declared) { quiet.declared[k] = v; }
        foreach (var (k, v) in beside) { quiet.beside[k] = v; }
        foreach (var (k, v) in types) { quiet.types[k] = v; }
        foreach (var (k, v) in module.Declarations) { quiet.module.Declarations[k] = v; }
        quiet.making.UnionWith(making);
        quiet.read.UnionWith(reading);
        quiet.reading.UnionWith(reading);
        foreach (var (k, v) in stands) { quiet.stands[k] = v; }
        foreach (var (k, v) in derived) { quiet.derived[k] = v; }
        foreach (var (k, v) in constants) { quiet.constants[k] = v; }
        foreach (var (k, v) in constantValues) { quiet.constantValues[k] = v; }
        foreach (var (k, v) in tables) { quiet.tables[k] = v; }
        foreach (var (k, v) in tableTypes) { quiet.tableTypes[k] = v; }
        foreach (var (k, v) in levels) { quiet.levels[k] = v; }
        foreach (var (k, v) in wide) { quiet.wide[k] = v; }
        foreach (var (k, v) in strings) { quiet.strings[k] = v; }
        foreach (var (k, v) in functions) { quiet.functions[k] = v; }
        foreach (var (k, v) in generics) { quiet.generics[k] = v; }
        foreach (var (k, v) in externals) { quiet.externals[k] = v; }
        foreach (var (k, v) in locals) { quiet.locals[k] = v; }
        foreach (var (k, v) in shownAs) { quiet.shownAs[k] = v; }
        quiet.module.Fields.AddRange(module.Fields);
        quiet.module.Inputs.AddRange(module.Inputs);
        quiet.module.Numbers.AddRange(module.Numbers);
        // Inference needs earlier kernel result types. Leave drawn null so a trial records no snapshot reads.
        if (where == Where.Shader) quiet.module.Passes.AddRange(module.Passes.Where(p => p.Kernel is not null && p != drawn));
        quiet.module.Cells.AddRange(module.Cells);
        quiet.module.Imports.AddRange(module.Imports);
        return quiet;
    }

    static Expr Vector(Ty.Plain type, List<Expr> parts) {
        if (parts.All(p => p is Literal)) {
            var range = parts.Select(p => p.Range).Aggregate((a, b) => a.Join(b));
            return new Literal(type, parts.SelectMany(p => ((Literal)p).Lanes).ToArray()) { Range = range };
        }
        return new Build(type, parts.ToArray()) { Range = parts.Select(p => p.Range).Aggregate((a, b) => a.Join(b)) };
    }

    // ---- Names and members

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
                return Bad("N007", s.Span, where == Where.Migrate ? new("`old` requires a field name from the previous state") {
                        Help = "Access a previous field as `old.<field>`.",
                    }
                    : new("Cannot use `old` outside a `migrate` block") {
                        Help = "Remove `old` or move this logic into a `migrate` block.",
                    }, Stand(s.Span, "0"));
        }
        if (where == Where.Constant && counting?.Of(name) is { } now) {
            Noted(s.Span, "local", $"{now.At.Start}", name, Uses.Reads);
            return Constant(Ty.U32, now.Now);
        }
        if (Find(name) is { } v) {
            return stands.TryGetValue(v, out var stood) ? Stood(s, v, stood) : ReadOf(v, s.Span);
        }
        if (chosen is { Span.Length: > 0 } version && version.Span == name) {
            return want is { IsBroken: true } ? UnknownValue : Used(s, Known(s)!, want);
        }
        if (name == PictureSize) {
            if (where != Where.Shader) {
                return Bad("E001", s.Span, new($"Cannot use `{PictureSize}` outside a shader pass") {
                    Help = "Pass the dimensions as a parameter from the pass.",
                }, Stand(s.Span, "0"));
            }
            drawn?.Sized = true;  // Speculative checks leave `drawn` null.
            return new ScreenSize();
        }
        if (name == HostHash || constants.ContainsKey(name)) {
            var value = name == HostHash ? UnknownValue : Constant(name, s.Span);
            Noted(s.Span, name == HostHash ? null : "", name, null, Uses.Reads);
            if (want is { IsBroken: true }) {
                return UnknownValue;
            }
            if (value.Type is Ty.Exact exact) return Used(s, exact, want);
            // A table of numbers is read as a view of them, as `cave[y]` is one of a row.
            if (where is not (Where.Shader or Where.Constant) && want is null or Ty.View && name != HostHash && TableView(s) is { } own) return View(own.Type, own.At, own.Length);
            return name == HostHash || tables.ContainsKey(name) || wide.ContainsKey(name)
                ? Bad("T011", s.Span, new($"Cannot use table `{name}` as a value") {
                    Help = $"Index an element, for example `{name}{First(s)}`.",
                }, StandAt(s.Span.End, First(s)))
                : where == Where.Shader && !unshown && !value.Type.IsUnknown && !Fits(value.Type) ? Unseen(s, value.Type) : value;
        }
        if (declared.TryGetValue(name, out var other)) {
            return Bad("N008", s.Span, new($"Expected a value, but `{name}` is {other.What}"), functions.TryGetValue(name, out var f) && f.Parameters.Count == 0 ? Insert(s.Span.End, "()") : Stand(s.Span, "0"));
        }
        var near = Nearest.To(name, Visible());
        if (name == "none" && want is { IsUnknown: true }) {
            return UnknownValue;  // Target type error already reported.
        }
        if (name == "none" && want is Ty.Record { Names: not null }) {
            return Nobody(want);
        }
        if (name == "none") {
            if (want is { IsBroken: true } || current.Result.IsBroken) {
                return UnknownValue;  // Enclosing type error may have been an optional.
            }
            return Bad("N001", s.Span, new("`none` needs an optional type here") {
                Note = "`none` is valid only where an optional type `T?` is expected.",
                Help = "Give the binding an optional type or use `if let` to test an optional value.",
            }, Stand(s.Span, "0"));
        }
        // A `match` names its variants without a dot, and other places with one.
        if ((want is Ty.Enum known ? known.Find(name) is not null ? $"{known}" : null : want is { Pir.IsNumeric: true } ? null : Naming(name, s.Span) is [var only] ? only : null) is { } choice) {
            return Bad("N001", s.Span, new($"Cannot find `{name}` in this scope") {
                Name = name,
                Note = $"`{name}` is a variant of `{choice}`.",
                Help = $"Write `.{name}`.",
            }, Replace(s.Span, $".{name}"));
        }
        return Bad("N001", s.Span, new($"Cannot find `{name}` in this scope") {
            Name = name,
            Help = StateNamed(name) ? "The fields of the state go by their own names here. Leave out `state.`." : near is null ? "Check the spelling and where the name is declared." : $"Did you mean `{near}`?",
        }, near is null ? Stand(s.Span, "0") : Replace(s.Span, near));
    }

    const string PictureSize = "screen_size";

    IEnumerable<string> Visible() => locals.Keys.Concat(constants.Keys).Concat(where is Where.Shader ? [PictureSize] : [])
        .Concat(where is Where.Tick ? module.Fields.Select(f => f.Variable.Name).Concat(module.Inputs.Select(i => i.Name)) : [])
        .Concat(where is Where.Tick or Where.Shader ? module.Numbers.Select(n => n.Variable.Name) : []);

    Variable? Find(string name) => locals.TryGetValue(name, out var v) ? v
        : module.Fields.FirstOrDefault(f => f.Variable.Name == name)?.Variable ?? module.Inputs.FirstOrDefault(i => i.Name == name)
            ?? (constants.ContainsKey(name) ? null : module.Numbers.FirstOrDefault(n => n.Variable.Name == name).Variable);

    /// <summary>Whether a place is one number that a variable holds alone.</summary>
    static bool IsWhole(Place p) => p is { Leaf: 0, Lane: < 0 } && (p.Count == 1 || p.Type.Pir is { IsWide: true } && p.Root.Type is Ty.Plain);

    static Place Whole(Variable v) => new(v, 0, v.Type.Leaves.Count(), -1, v.Type);

    Expr ReadOf(Variable v, Span span) {
        Local(v, span);
        if (v.Type.IsUnknown) {
            return UnknownValue;
        }
        if (v.Type is Ty.Behaviour) {
            return Bad("T045", span, new($"`{v.Name}` can only be called or handed on") {
                Note = "Behaviour exists while compiling. No variable, member, result or array holds it.",
                Help = $"Call it, as in `{v.Name}(...)`, or give it to a parameter of the same type.",
            }, Stand(span, "0"));
        }
        if (shownAs.TryGetValue(v, out var place)) {
            Local(v, span);
            return ShownAt(span, span, place);
        }
        if (v.Type is Ty.View { One: true, Element: var one, Writes: var writes }) {
            return Through(one, new Retyped(Ty.Ptr, new Read(Whole(v)) { At = span }), !writes);
        }
        // In `migrate` a population has the members that were carried over already, and gives names only by itself.
        if (v.Kind == VariableKind.State && v.Type.InPlace && (where == Where.Tick || writing == span || where == Where.Migrate && v.Type.IsPeopled)) {
            var script = ScriptSymbol.Is(v.Type);
            Noted(span, "", script ? v.Name : "state", script ? null : v.Name, Uses.Reads);
            return Through(v.Type, new StateAddress(v), writing != span && where != Where.Migrate);
        }
        if (v.Kind is VariableKind.State or VariableKind.Input && where != Where.Tick || v.Kind == VariableKind.Number && where is not (Where.Tick or Where.Shader)) {
            return OutOfReach(v, span);
        }
        if (v.Kind == VariableKind.Number) {
            Noted(span, "", v.Name, null, Uses.Reads);
            if (where == Where.Shader && !Fits(v.Type)) {
                return Bad("E003", span, new($"Type `{v.Type}` is not supported in shaders") {
                    Note = "Use `bool`, 32-bit or 64-bit integers, `fixed64`, `unit64`, `float32` or vectors of these.",
                    Help = $"Wrap it in `shown({v.Name})`.",
                }, Replace(span, $"shown({v.Name})"));
            }
        }
        if (v.Kind is VariableKind.State or VariableKind.Input) {
            var field = v.Kind == VariableKind.State && !ScriptSymbol.Is(v.Type);
            Noted(span, "", field ? "state" : v.Name, field ? v.Name : null, Uses.Reads);
        }
        if (v.Kind == VariableKind.Input && v.Type.InPlace) {
            return Through(v.Type, new Read(new Place(v, 0, 1, -1, Ty.Ptr)), true);
        }
        if (v.Kind == VariableKind.Local && !flow.Assigned(v)) {
            return Bad("A001", span, new($"Variable `{v.Name}` may be read before assignment") {
                Places = v.Span.Length > 0 ? [(v.Span, "declared here")] : [],
                Help = "Assign it on every path reaching this read.",
            }, StandAt(v.Span.End + DeclaredTypeLength(v), $" = {Zero(v.Type)}"));
        }
        return v.Type is not Ty.Ref r ? ReadPlace(Whole(v)) : new Read(Whole(v)) { At = span } is var at && module.Raw ? Remembered(r.Target, at, span) : Through(r.Target, at, false);
    }

    /// <summary>Returns the character length of a variable's type annotation past its identifier.</summary>
    int DeclaredTypeLength(Variable v) => declaredTypes.TryGetValue(v, out var end) ? end - v.Span.End : 0;

    readonly Dictionary<Variable, int> declaredTypes = [];

    /// <summary>Creates a raw-memory read expression (node-only).</summary>
    Expr Remembered(Ty type, Expr at, Span span) {
        Node(span, "it reads memory");
        return new MemoryRead(type, at);
    }

    /// <summary>The address of member <paramref name="i"/> of a struct at <paramref name="at"/>, <paramref name="offset"/> bytes on.</summary>
    static Expr To(Expr at, Ty.Record r, int i, long offset) => Past(at, offset) is Advance step && offset > 0 && r.IsOpen ? step with { Over = r, Member = i } : Past(at, offset);

    static Expr Past(Expr at, long bytes) => bytes == 0 ? at : new Advance(at, Constant(Ty.U64, bytes));

    Expr ReadPlace(Place p) {
        var range = Rederived(p);
        var read = new Read(p);
        return p.Type.Pir is null ? read : read with { Range = range };
    }

    /// <summary>The name of the parameter through which a function reaches the state of its module, or null.</summary>
    string? OwnParameter() => where == Where.Function && OwnState() is { } own ? current.Parameters.Find(p => p.Type is Ty.Ref { Target: var target } && target == own)?.Name : null;

    /// <summary>Reports an out-of-scope access to state, inputs, or module number inputs.</summary>
    Expr OutOfReach(Variable v, Span span) {
        var what = v.Kind == VariableKind.State ? "state" : "an input";
        switch (where) {
            case Where.Migrate when v.Kind == VariableKind.State:
                return Bad("N009", span, new($"Cannot access state field `{v.Name}` directly in `migrate`") {
                    Help = "Read a previous field through `old` using its previous name.",
                }, StandAt(span.Start, "old."));
            case Where.Shader when v.Kind == VariableKind.State:
                return Bad("E005", span, new($"Cannot read live state field `{v.Name}` directly in a shader") {
                    Help = v.Type.InPlace ? "Pass a scalar or member with `shown(...)`." : $"Wrap it in `shown({v.Name})`.",
                }, v.Type.InPlace ? Stand(span, "0") : Replace(span, $"shown({v.Name})"));
            case Where.Function: {
                var open = current.Syntax.Child(SyntaxKind.Parameters)?.Token(TokenKind.OpenParen);
                if (v.Kind == VariableKind.State && OwnParameter() is { } own) {
                    return Bad("N009", span, new($"Function cannot access state field `{v.Name}` directly") {
                        Name = $"{v.Name} in {current.Name}",
                        Help = $"Write `{own}.{v.Name}`.",
                    }, Replace(span, $"{own}.{v.Name}"));
                }
                if (open is { } start && v.Type is Ty.Population { Field: var field }) {
                    return Bad("N009", span, new($"Function cannot access state field `{v.Name}` directly") {
                        Name = $"{v.Name} in {current.Name}",
                        Help = $"Add the parameter `{v.Name}: {field}` and pass `{v.Name} = {v.Name}`. To change its members, write `&{field}` and pass `&{v.Name}`.",
                    }, StandAt(start.End, $"{v.Name}: {field}{(current.Parameters.Count > 0 ? ", " : "")}"));
                }
                if (open is { } o && v.Type is not Ty.Record) {
                    return Bad("N009", span, new($"Function cannot access {(v.Kind == VariableKind.State ? "state field" : "input")} `{v.Name}` directly") {
                        Name = $"{v.Name} in {current.Name}",
                        Help = v.Type is Ty.Array ? $"Add the parameter `{v.Name}: {v.Type}` and pass `{v.Name} = {v.Name}`. To change elements, write `&{v.Type}` and pass `&{v.Name}`."
                            : $"Add the parameter `{v.Name}: {v.Type}` and pass `{v.Name} = {v.Name}`.{(v.Kind == VariableKind.State ? " To change the field, return its new value." : "")}",
                    }, StandAt(o.End, $"{v.Name}: {v.Type}{(current.Parameters.Count > 0 ? ", " : "")}"));
                }
                break;
            }
            case not Where.Migrate when v.Kind == VariableKind.Number:
                return Bad("N009", span, new($"Cannot use module number input `{v.Name}` here") {
                    Note = "Lengths, ranges, and constants must be shared across all instances.",
                    Help = $"Use a constant upper bound here, and branch on `{v.Name}` in `begin` or `tick`.",
                },
                    Stand(span, v.Type is Ty.Plain { IsWhole: true } ? $"{v.Type.Domain.High}" : Zero(v.Type)));
            // Every other place is refused below.
            case Where.Constant or Where.Tick or Where.Migrate or Where.Function or Where.Shader:
                break;
            default:
                throw new UnreachableException($"`{where}` names no place");
        }
        return Bad("N009", span, new($"Cannot access {(v.Kind == VariableKind.State ? "state field" : "input")} `{v.Name}` here") {
            Note = $"Read {(v.Kind == VariableKind.Number ? "number inputs" : what)} directly in `begin` or `tick`.",
        }, Stand(span, Zero(v.Type)));
    }

    int passBodyAt;

    Expr Selected(Syntax s, Ty? want) {
        if (s.Nodes.Count == 0 || s.Token(TokenKind.Name) is not { } member) {
            return UnknownValue;
        }
        var name = s.TextOf(member);
        if (s.Nodes[0] is { Kind: SyntaxKind.Name, Text: "old" } && where == Where.Migrate) {
            return Old(name, member.Span);
        }
        if (making.Count > 0 && s.Nodes[0].Text is var own && making.Contains(own) && module.Declarations[own].Kind == SyntaxKind.Enum) {
            return Bad("N006", s.Span, new($"Cyclic value definition in enum `{own}`") {
                Help = "Supply an explicit integer constant.",
            }, Stand(s.Span, "0"));
        }
        if (TypeNamed(s.Nodes[0]) is { } type) {
            return ValueOf(type, name, member.Span, s.Span);
        }
        if (ModuleNamed(s.Nodes[0])) {
            return Imported(s.Nodes[0].Text, s.Nodes[0].Span, Stand(s.Span, "0")) is { } face ? Exported(face, name, member.Span, s, want) : UnknownValue;
        }
        if (AsksNobody(s, name)) {
            return OfNobody(s, name, member);
        }
        var from = BindPlace(s.Nodes[0], null);
        return Member(from, name, member.Span, s.Span);
    }

    /// <summary>Resolves a named type such as <c>Seat</c> or <c>Vk.SubmitInfo2</c>; returns null if not a type.</summary>
    Ty? TypeNamed(Syntax s) => s.Kind switch {
        SyntaxKind.Name => TypeNoted(s.Span, Own(s.Text, s.Span)),
        SyntaxKind.Select when s.Nodes is [{ Kind: SyntaxKind.Name } module] && s.Token(TokenKind.Name) is { } n && IsImport(module.Text) && doors.To(module.Text) is { } face => TypeNoted(n.Span, face.Type(s.TextOf(n))),
        _ => null,
    };

    /// <summary>The type that a call of <paramref name="callee"/> makes, or null if it makes none or its arguments say which: a struct with a type or lanes left open.</summary>
    Ty? TypeCalled(Syntax callee) => callee.Kind == SyntaxKind.Name && module.Declarations.TryGetValue(callee.Text, out var s) && s.Child(SyntaxKind.Where) is not null || OpenNamed(callee) is not null ? null : TypeNamed(callee);

    Ty? TypeNoted(Span at, Ty? type) {
        if (type is not null) {
            Noted(at, type, null, Uses.Types);
        }
        return type;
    }

    /// <summary>Records a reference to a local or imported constant table and returns its element type.</summary>
    Ty Tabled(Syntax s, string table, Span access) {
        var own = s.Kind == SyntaxKind.Name;
        if (own && s.Text == HostHash) Node(access, "it reads `host_interface_hash`");
        Noted(own ? s.Span : s.Token(TokenKind.Name)!.Value.Span, own ? s.Text == HostHash ? null : "" : s.Nodes[0].Text, own ? s.Text : s.TextOf(s.Token(TokenKind.Name)!.Value), null, Uses.Reads);
        return tableTypes.TryGetValue(table, out var type) ? type : new Ty.Plain(tables[table].Element);
    }

    /// <summary>True while reading a constant expression for shader <c>shown(...)</c> (allows non-GPU types).</summary>
    bool unshown;
    Expr Unshown(Func<Expr> read) {
        unshown = true;
        var value = read();
        unshown = false;
        return value;
    }

    /// <summary>Returns whether <paramref name="s"/> names an imported or known external module.</summary>
    bool ModuleNamed(Syntax s) => s.Kind == SyntaxKind.Name && s.Text is var name && (IsImport(name) && doors.To(name) is not null || (doors.Has(name) && name != module.Name && (!declared.TryGetValue(name, out var what) || what.What == "an import")));

    /// <summary>Resolves an enum shorthand such as <c>.shelf</c> using the expected enum type.</summary>
    Expr Dotted(Syntax s, Ty? want) {
        var name = s.Token(TokenKind.Name)!.Value;
        if (want is Ty.Enum e) {
            return ValueOf(e, s.TextOf(name), name.Span, s.Span);
        }
        if (want is { IsUnknown: true }) {
            return UnknownValue;
        }
        var could = Naming(s.TextOf(name), s.Span);
        return Bad("T037", s.Span, want is null or Ty.Plain { Type.IsNumeric: true } ? new($"Cannot infer enum type for `{s.Text}`") {
                Help = want is not null ? "Use a value of the expected numeric type." : could.Count == 1 ? $"Qualify it as `{could[0]}{s.Text}`." : "Write the intended enum name before the dot.",
            }
            : new($"Expected `{want}`, but found shorthand `{s.Text}` for an enum variant"),
            want?.Pir is { IsNumeric: false } || could.Count == 0 ? Stand(s.Span, want is null ? "0" : Zero(want)) : new Edit(Span.At(s.Span.Start), could[0], could.Count > 1 || want is not null ? Trust.Placeholder : Trust.Fix));
    }

    /// <summary>The enums, of this module and of others, that have a variant <paramref name="variant"/>.</summary>
    List<string> Naming(string variant, Span at) => [.. module.Declarations.Where(d => d.Value.Kind == SyntaxKind.Enum).Select(d => (Text: d.Key, Type: Own(d.Key, at))).Concat(doors.Shown.Select(t => (Text: $"{t}", Type: (Ty?)t)))
        .Where(x => x.Type is Ty.Enum of && of.Find(variant) is not null).Select(x => x.Text).Distinct()];

    /// <summary>Whether a name stands for the state where its fields go by their own names.</summary>
    bool StateNamed(string name) => name == "state" && where is Where.Tick or Where.Migrate && module.Fields.Count > 0;

    /// <summary>Returns whether <paramref name="s"/> is a qualified enum variant such as <c>At.shelf</c>.</summary>
    bool Lengthy(Syntax s) => s.Kind == SyntaxKind.Select && s.Nodes.Count == 1 && TypeNamed(s.Nodes[0]) is Ty.Enum || s.Kind == SyntaxKind.Invoke && s.Nodes.Count > 0 && Lengthy(s.Nodes[0]);

    /// <summary>Resolves a named enum variant or flag-set flag.</summary>
    Expr ValueOf(Ty type, string name, Span span, Span all) {
        if (type is not Ty.Enum e) {
            return type.IsUnknown ? UnknownValue : Bad("N008", all, new($"Cannot access `{name}` on type `{type}`") {
                Help = "Access the member on a value of this type.",
            }, Stand(all, "0"));
        }
        if (e.Find(name) is { } value) {
            Noted(span, e, name, Uses.Reads);
            if (value.Of is { } of) {
                return Bad("T039", all, new($"Variant `.{name}` requires a `{of}` payload") {
                    Help = $"Write `.{name}(value)`, or test the variant with `match`.",
                }, Stand(Span.At(all.End), $"({Zero(of)})"));
            }
            if (e.Holds) {
                return Worded(e, e.Worded(value, []));
            }
            return new Literal(e, new[] { Literals.Bits(e.Whole, value.Number) }) { Range = Range.Exactly(value.Number) };
        }
        var near = Nearest.To(name, e.Values.Select(v => v.Name));
        return Bad("N010", span, new($"{(e.Set ? "Flag set" : "Enum")} `{e}` has no {(e.Set ? "flag" : "variant")} `{name}`") {
            Name = name,
            Help = near is null ? null : $"Did you mean `{near}`?",
        }, near is null ? Stand(all, Zero(e)) : Replace(span, near));
    }

    /// <summary>Resolves an exported constant from an imported module.</summary>
    Expr Exported(Doors.Door face, string name, Span span, Syntax s, Ty? want) {
        var all = s.Span;
        if (face.Constant(name) is { } c) {
            Noted(span, face.Module, name, null, Uses.Reads);
            if (c.Type is Ty.Exact exact) return Used(s, exact, want);
            if (c.Type is Ty.Table && where is not (Where.Shader or Where.Constant) && want is null or Ty.View && TableView(s) is { } other) return View(other.Type, other.At, other.Length);
            return c.Type is Ty.Table ? Bad("T011", all, new($"Cannot use table `{face.Module}.{name}` as a value") {
                    Help = $"Index an element, for example `{face.Module}.{name}[0]`.",
                }, StandAt(all.End, "[0]"))
                : where == Where.Shader && !unshown && !Fits(c.Type) ? Bad("E003", all, new($"Type `{c.Type}` is not supported in shaders") {
                    Note = "Use `bool`, 32-bit or 64-bit integers, `fixed64`, `unit64`, `float32` or vectors of these.",
                    Help = $"Wrap it in `shown({s.Text})`.",
                }, Replace(all, $"shown({s.Text})")) : Rebuilt(c.Type, new(c.Values), c.Type.HoldsView ? Unpacked(c.Values.Skip(c.Type.Leaves.Sum(l => l.Lanes))) : null);
        }
        if (name != "tick" && face.Function(name) is { } f) {
            return Bad("N008", all, new($"Expected a value, but `{face.Module}.{name}` is a function") {
                Help = "Call it with arguments.",
            }, f.Parameters.Count == 0 ? Insert(all.End, "()") : Stand(all, "0"));
        }
        return face.Type(name) is { } type ? Bad("N008", all, new($"Expected a value, but `{type}` is a type"), Stand(all, Zero(type))) : NotExported(face, name, span, "constant", Stand(all, "0"));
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
            return Bad("N001", span, new($"Previous state has no field `{name}`") {
                Name = name,
                Help = near is null ? null : $"Did you mean `{near}`?",
            }, near is null ? Stand(new Span(span.Start - 4, span.End), "0") : Stand(span, near));
        }
        Noted(span, "", "state", name, Uses.Reads);
        var v = new Variable(name, Ty.FromLayout(fields[i].Type, name), VariableKind.Old, span, i);
        if (v.Type.InPlace) {
            return Through(v.Type, new StateAddress(v), true);
        }
        return v.Type.IsUnknown ? UnknownValue : ReadPlace(Whole(v));
    }

    // Cache per-record member offsets once per check because large shared blocks are accessed repeatedly.
    readonly Dictionary<Ty.Record, Dictionary<string, (Ty Type, int Offset)>> placements = new(ReferenceEqualityComparer.Instance);

    Expr Member(Expr from, string name, Span span, Span all) {
        if (from.Type.IsUnknown) {
            return from;
        }
        if (from is ShownStruct { Place: var whole }) {
            return Inside(whole, name, span) is { } inside ? ShownAt(all, all, inside)
                : Bad("E007", span, new($"`{whole.Type}` has no member `{name}`") {
                    Note = $"Members are {string.Join(", ", ((Ty.Record)whole.Type).Members.Select(m => $"`{m.Name}`"))}.",
                }, Stand(all, "0"));
        }
        if (from.Type is Ty.Owner o) {
            if (doors.To(o.Module) is not { } face) {
                return UnknownValue;
            }
            return face.Type("State") is Ty.Record shown ? Member(Through(shown, from, true), name, span, all)
                : Bad("N010", span, new($"Module `{o.Module}` does not export its state") {
                    Help = $"Call one of its functions, or add `export state` in `{o.Module}`.",
                }, Stand(all, "0"));
        }
        if (from is MemoryRead { Type: Ty.Population people } all_) {
            return CountOf(all_, people, name, span, all);
        }
        if (from.Type is Ty.Record r) {
            if (ScriptSymbol.Is(r) && !(name == ScriptSymbol.Answer && r.Find(name) >= 0)) {
                return ScriptMember(from, r, name, span, all);
            }
            if (r.Find(name) >= 0) {
                Noted(span, r, name, Uses.Reads);
            }
            if (r.Facts.Count > 0 && r.Find(name) is >= 0 and var told && from is Read or MemoryRead { Viewed: true }) return Told(r, told, i => MemberOf(from, r, i));
            if (from is MemoryRead place) {
                if (!placements.TryGetValue(r, out var members)) {
                    var (_, _, offsets) = Measure.Struct((StructType)r.InMemory(), LayoutRule.State);
                    placements[r] = members = r.Members.Zip(offsets).ToDictionary(p => p.First.Name, p => (p.First.Type, p.Second), StringComparer.Ordinal);
                }
                if (members.TryGetValue(name, out var member)) {
                    if (member.Type is { Packs: true, InPlace: false }) {
                        Packed(member.Type, span);
                        return UnknownValue;
                    }
                    var past = To(place.At, r, r.Find(name), member.Offset);
                    var part = place.Viewed ? Through(member.Type, past, place.Only) : Remembered(member.Type, past, span);
                    return place.Of is { } of && part is MemoryRead within ? within with { Of = of } : part;
                }
            }
            var i = r.Find(name);
            if (i < 0) {
                var names = r.Members.Select(m => m.Name).ToList();
                var near = Nearest.To(name, names);
                return Bad("N010", span, new($"`{r.Name}` has no member `{name}`") {
                    Owner = r.Name,
                    Name = name,
                    Note = $"Members are {string.Join(", ", names.Select(n => $"`{n}`"))}.",
                    Help = near is null ? null : $"Did you mean `{near}`?",
                },
                    near is not null ? Replace(span, near) : names.Count > 0 ? Stand(span, names[0]) : Stand(all, "0"));
            }
            var leaf = r.Members.Take(i).Sum(m => m.Type.Leaves.Count());
            var type = r.Members[i].Type;
            return Part(from, type, leaf, type.Leaves.Count(), -1);
        }
        if (from.Type.Pir is { IsVector: true } v) {
            var lane = name is "x" or "y" or "z" or "w" ? "xyzw".IndexOf(name[0]) : -1;
            if (lane < 0 || lane >= v.Lanes) {
                return Bad("N010", span, new($"Vector `{from.Type}` has no lane `{name}`") {
                    Owner = $"{from.Type}",
                    Name = name,
                    Note = $"Lanes are {string.Join(", ", "xyzw"[..v.Lanes].Select(c => $"`{c}`"))}.",
                }, Stand(span, "x"));
            }
            var scalar = ((Ty.Plain)from.Type).Lane;
            return from is MemoryRead vector ? LaneRead(vector, scalar, lane, span) : Part(from, scalar, 0, 1, lane);
        }
        if (from.Type == Ty.Host) {
            return Bad("N008", all, new($"Host entry `{name}` requires a call"), StandAt(all.End, "()"));
        }
        if (from.Type is Ty.Enum { Optional: true } kept) {
            return Bad("T032", span, new($"Cannot access member `{name}` on optional value `{kept}`") {
                Help = $"Unwrap it first with `if let x = {Text(new Span(all.Start, span.Start - 1))} {{ ... }}`.",
            }, Stand(all, "0"));
        }
        if (from.Type is Ty.Open open) {
            return Unsaid(open, span, $"`{open}` has no member `{name}` here", all);
        }
        return Bad("N010", span, new($"Type `{from.Type}` has no member `{name}`") { Owner = $"{from.Type}" }, Stand(all, Text(new Span(all.Start, span.Start - 1))));
    }

    /// <summary>A member of a struct that is read from a name or from memory, without what the struct says of it.</summary>
    Expr MemberOf(Expr from, Ty.Record r, int i) {
        var type = r.Members[i].Type;
        return from is MemoryRead place ? Through(type, To(place.At, r, i, Measure.Struct((StructType)r.InMemory(), LayoutRule.State).Offsets[i]), place.Only)
            : Part(from, type, r.Members.Take(i).Sum(m => m.Type.Leaves.Count()), type.Leaves.Count(), -1);
    }

    Expr Part(Expr from, Ty type, int leaf, int count, int lane) {
        if (from is Read { Place: var p }) {
            return ReadPlace(new Place(p.Root, p.Leaf + leaf, count, lane, type));
        }
        if (from is Literal l && lane >= 0) {
            return new Literal(type, new[] { l.Lanes[lane] }) { Range = Known(type, l.Lanes[lane]) };
        }
        var pick = new Pick(type, from, leaf, count, lane);
        // In a constant a member of a struct that is made there is what was written for it.
        if (where == Where.Constant && lane < 0 && Inside(pick) is { } written && IsConstant(written) && written.Type.Bare == type.Bare) return written;
        if (lane < 0 && type.IsText && from is Build && Inside(pick) is Build shown && rowTexts.ContainsKey(shown)) return shown;  // Not out of a sequence, whose steps it needs.
        return (lane >= 0 && from.Type.Pir is not null ? pick with { Range = from.Range } : pick) is var made && type.Scalar is { IsFloat: false } && Inside(made) is { } part && part.Type == type ? made with { Range = part.Range } : made;

        // What a value that is built where it is read holds at this part: `shapes[k].at.y` has the range of the numbers written there.
        static Expr? Inside(Expr e) {
            if (Unled(e) is not Pick p) return Unled(e);
            if (Inside(p.From) is not Build { Parts: var parts } of) return null;
            if (of.Type.Pir is { IsVector: true } v) return p.Lane >= 0 && parts.Count == v.Lanes ? parts[p.Lane] : null;
            var before = 0;
            foreach (var one in parts) {
                var leaves = one.Type.Leaves.Count();
                if (p.Leaf < before + leaves) {
                    return p.Leaf == before && p.Count == leaves && p.Lane < 0 ? Inside(one) : Inside(new Pick(p.Type, one, p.Leaf - before, p.Count, p.Lane));
                }
                before += leaves;
            }
            return null;
        }
    }

    static Range Known(Ty type, UInt128 bits) => type.Scalar is { IsFloat: false } t ? Range.Exactly(Literals.Value(t, bits)) : default;

    Expr Element(Syntax s) {
        if (where == Where.Shader && s.Nodes is [{ Kind: SyntaxKind.Name } id, _] && !locals.ContainsKey(id.Text)
            && module.Passes.FirstOrDefault(p => p.Name == id.Text) is { Kernel: { } kernel } sourcePass) {
            if (sourcePass == drawn) return Bad("E003", id.Span, new($"`{id.Text}` is still being computed") {
                Help = "Read an earlier pass or a state field with `latest`.",
            }, Stand(s.Span, Zero(kernel.Result)));
            var index = Index(s, sourcePass.Elements);
            if (index.Type.IsUnknown) return UnknownValue;
            Noted(id.Span, "", sourcePass.Name, null, Uses.Reads);
            return new ElementRead(sourcePass, index, kernel.Result) { Range = kernel.Result.Domain };
        }
        if (where == Where.Shader && Constants(s) is { } shown) {
            return shown.Type.IsUnknown ? UnknownValue : Fits(shown.Type) ? ShownAt(s.Span, s.Span, shown) : Unseen(s, shown.Type);
        }
        if (s.Nodes.Count < 2) {
            return UnknownValue;
        }
        // One element of a table of tables is read as one element of its rows laid end to end; a row by itself is a view.
        var cell = CellOf(s);
        var of = cell ?? s.Nodes[0];
        var name = cell is null && LevelsOf(of) is not null ? "" : of.Kind == SyntaxKind.Name ? of.Text : "";
        if ((ResolveTable(name, of.Span) ?? (cell is null && LevelsOf(of) is not null ? null : ImportedTable(of))) is not { } table) {
            if ((cell is not null || LevelsOf(of) is null) && ResolveWide(of) is var (table_, rows)) {
                return Row(s, of, table_, rows);
            }
            if (cell is null && LevelsOf(of) is not null && TableView(of) is { } lines) {
                return ElementOf(s, lines);
            }
            var from = BindPlace(s.Nodes[0], null);
            if (from is MemoryRead { Type: Ty.Array array, Viewed: false } place && failing is null) {
                return Indexed(s, place, array);
            }
            if (from is MemoryRead { Type: Ty.Population of_ } home) {
                return MemberOf(s, home, of_);
            }
            if (See(from) is { } view) {
                return ElementOf(s, view);
            }
            if (from.Type is Ty.Plain { Type.IsVector: true } vector) {
                return LaneOf(s, from, vector);
            }
            return from.Type.IsUnknown ? from : Bad("T020", s.Span, new($"Cannot index value of type `{from.Type}`") {
                Note = "Indexing requires a table, array, view, or vector.",
            }, Stand(s.Span, s.Nodes[0].Text));
        }
        var at = CellIndex(s, of, table.Values.Count);
        if (at.Type.IsUnknown) return at;
        var ty = Tabled(of, table.Name, s.Span);
        if (where == Where.Constant && at is Literal known && table.Values is var all) {
            var bits = all[(int)known.Range.Low];
            return new Literal(ty, new[] { bits }) { Range = table.Element.IsFloat ? default : Range.Exactly(Literals.Value(table.Element, bits)) };
        }
        current.OutsideGpu ??= (s.Span, "a table");
        return Cell(table, ty, at);
    }

    /// <summary>The element <paramref name="at"/> of a table of numbers, in the range of all that it holds.</summary>
    static Expr Cell(Table table, Ty type, Expr at) {
        var read = new TableRead(type, table.Name, at);
        return table.Element.IsFloat ? read : read with { Range = table.Values.Select(v => Range.Exactly(Literals.Value(table.Element, v))).Aggregate((a, b) => a.Join(b)) };
    }

    /// <summary>A binding can defer member reads. A comparison or choice needs a value of the actual struct type.</summary>
    Expr SampleValue(Expr e, Span span) => e is ShownStruct seen ? Coerce(e, seen.Place.Type, span) : e;

    /// <summary>Read the index once and keep the struct only if each member keeps its stored type.</summary>
    Expr Whole(Span span, ShownPlace place) {
        var steps = new List<Statement>();
        var value = ReadMembers(Steady(place, steps));
        return steps.Count == 0 || value.Type.IsUnknown ? value : new Sequence(steps.ToArray(), value);

        Expr ReadMembers(ShownPlace at) {
            if (at.Type is Ty.Record r) {
                var members = r.Members.Select(m => ReadMembers(Inside(at, m.Name, span)!)).ToArray();
                return members.Any(m => m.Type.IsUnknown) ? UnknownValue : new Build(r, members);
            }
            var read = ShownAt(span, span, at);
            if (read.Type.IsUnknown || read.Type.Bare == at.Type.Bare) return read;
            return Bad("E007", span, new($"Reading `{place.Type}` changes a member from `{at.Type}` to `{read.Type}`") {
                Help = "Use `latest` to keep 64-bit values exact, or read the members separately.",
            }, Stand(span, Zero(place.Type)));
        }
    }

    /// <summary>Tests for a non-enum type with only shader-compatible leaves.</summary>
    static bool Fits(Ty type) => type is not Ty.Enum && type.Leaves.All(l => l.OnGpu);

    /// <summary>Reports a shader error for a constant whose type must be read through <c>shown(...)</c>.</summary>
    Expr Unseen(Syntax s, Ty type) =>
        Bad("E003", s.Span, new($"Type `{type}` is not supported in shaders") {
            Note = "Use `bool`, 32-bit or 64-bit integers, `fixed64`, `unit64`, `float32` or vectors of these.",
            Help = $"Wrap it in `shown({s.Text})`.",
        }, Replace(s.Span, $"shown({s.Text})"));

    /// <summary>The indices of a table's first element: one, or one for each level.</summary>
    string First(Syntax s) => string.Concat(Enumerable.Repeat("[0]", LevelsOf(s) is var (_, sizes) ? sizes.Length : 1));

    /// <summary>The table of tables that <c>level[y][x]</c> reads with an index for each of its levels, or null.</summary>
    Syntax? CellOf(Syntax s) {
        var (of, depth) = (s, 0);
        while (of is { Kind: SyntaxKind.Element, Nodes: [var from, _] }) (of, depth) = (from, depth + 1);
        return depth > 1 && of.Kind is SyntaxKind.Name or SyntaxKind.Select && LevelsOf(of) is var (_, sizes) && sizes.Length == depth ? of : null;
    }

    /// <summary>The index of the element that <paramref name="s"/> reads of <paramref name="of"/>: its own, or that of a cell in rows laid end to end.</summary>
    Expr CellIndex(Syntax s, Syntax of, int count) {
        if (s.Nodes[0] == of || LevelsOf(of) is not var (_, sizes)) {
            return Index(s, count);
        }
        return At(s, sizes.Length - 1);

        Expr At(Syntax part, int level) {
            var row = level == 0 ? null : At(part.Nodes[0], level - 1);
            if (row?.Type.IsUnknown == true) return row;
            var at = Index(part, sizes[level]);
            if (at.Type.IsUnknown) return at;
            at = In(at, Ty.U32);
            if (row is null) return at;
            if (row is Literal && at is Literal) return Constant(Ty.U32, row.Range.Low * sizes[level] + at.Range.Low);
            Expr start = row is Literal ? Constant(Ty.U32, row.Range.Low * sizes[level]) : new Operate(Ty.U32, Arith.Mul, Mode.Proved, row, Constant(Ty.U32, sizes[level])) { Range = row.Range.Through(n => n * sizes[level]) };
            return new Operate(Ty.U32, Arith.Add, Mode.Proved, start, at) { Range = Range.Arith(Arith.Add, start.Range, at.Range) };
        }
    }

    /// <summary>Reads one element from a columnar table of vectors or structs.</summary>
    Expr Row(Syntax s, Syntax of, string name, Wide table) {
        var at = CellIndex(s, of, table.Count);
        if (at.Type.IsUnknown) return at;
        Tabled(of, name, s.Span);
        if (where == Where.Constant && at is Literal known) {
            return Rebuilt(table.Element, new(table.At((int)known.Range.Low)), PoolOf(name));
        }
        current.OutsideGpu ??= (s.Span, "a table");
        return Row(name, table, at);
    }

    /// <summary>The row <paramref name="at"/> of a columnar table: a value of a read of each column.</summary>
    Expr Row(string name, Wide table, Expr at) =>
        Once(at, i => {
            var (columns, first) = (new Queue<Table>(table.Columns), 0);
            Expr Number(Ty type) {
                var c = columns.Dequeue();
                first++;
                var read = new TableRead(type, c.Name, i);
                return c.Element.IsFloat || c.Element.Kind == Kind.Bool ? read : read with { Range = c.Values.Select(v => Range.Exactly(Literals.Value(c.Element, v))).Aggregate((a, b) => a.Join(b)) };
            }
            Expr Words(Ty type, PType wide) {
                var all = table.Columns.Skip(first).Take(PType.WideWords).ToArray();
                var range = Enumerable.Range(0, table.Count).Select(row => Range.Exactly(Literals.Number(wide, all.Select(c => c.Values[row]).ToArray()))).Aggregate((a, b) => a.Join(b));
                return new Build(type, all.Select(_ => Number(Ty.U64)).ToArray()) { Range = range };
            }
            // Where the run of this row begins among the bytes of all, and its length.
            Expr Pointed(Ty.View type) => View(type, new Advance(new SymbolAddress(table.Pool!.Name), Number(new Ty.Plain(columns.Peek().Element))), In(Number(new Ty.Plain(columns.Peek().Element)), Ty.U64));
            Expr Texted(Expr view, int column) {
                rowTexts[view] = new(name, column, i);
                return view;
            }
            Expr Whole(Ty type) => type switch {
                { IsUnknown: true } => UnknownValue,  // Element error already reported; no column emitted.
                { IsText: true } => Texted(Pointed((Ty.View)type), first - 2),
                { IsRun: true } => Pointed((Ty.View)type),
                Ty.Record r => new Build(r, r.Members.Select(m => Whole(m.Type)).ToArray()),
                Ty.Plain { Type.IsVector: true } v => Enumerable.Range(0, v.Type.Lanes).Select(_ => Number(v.Lane)).ToArray() is var lanes
                    ? new Build(v, lanes) { Range = v.Type.IsFloat ? default : lanes.Select(l => l.Range).Aggregate((a, b) => a.Join(b)) } : UnknownValue,
                Ty.Enum { Held: null } e => new Build(e, e.WordTypes.Select(w => Number(new Ty.Plain(w))).ToArray()),
                Ty.Plain { Type: { IsWide: true } wide } => Words(type, wide),
                _ => Number(type),
            };
            return Whole(table.Element);
        });

    /// <summary>Indexes a memory-backed array with a proved in-bounds offset.</summary>
    Expr Indexed(Syntax s, MemoryRead place, Ty.Array array) {
        var at = Index(s, array.Count);
        return at.Type.IsUnknown ? at : Remembered(array.Element, Stepped(place.At, at, new Ty.View(array.Element, false)), s.Span);
    }

    Expr Index(Syntax s, int count) {
        asked = true;
        var at = Unwrapped(() => Bind(AsItIs(s.Nodes[1]), Ty.U32));
        if (at.Type.IsUnknown) {
            return at;
        }
        if (at.Type.Scalar is not { IsInt: true } t) {
            return Bad("T001", s.Nodes[1].Span, new($"Index expects an integer, but found `{at.Type}`"), at.Type is Ty.Enum e ? Convert(s.Nodes[1].Span, e, e.Number, s.Nodes[1].Text) : Stand(s.Nodes[1].Span, "0"));
        }
        var last = count - 1;
        if (failing is not null && !at.Range.Meet(new(0, last)).IsEmpty) {
            return Within(at, new Range(0, last));
        }
        if (!at.Range.Within(new Range(0, last))) {
            var text = s.Nodes[1].Text;
            return Bad("R005", s.Nodes[1].Span, at.Range.Low > last || at.Range.High < 0
                ? new($"Index {Bounds.Show(t.Kind, at.Range.Low, at.Range.High)} is outside `{s.Nodes[0].Text}`") {
                    Note = $"Valid indices are {Bounds.Show(t.Kind, 0, last)}.",
                    Help = $"Use an index in `0..={last}`.",
                }
                : new($"Cannot prove that index {Quoted(text, "here")} is inside `{s.Nodes[0].Text}`") {
                    Note = $"The inferred range is {Bounds.Show(t.Kind, at.Range.Low, at.Range.High)}. Valid indices are {Bounds.Show(t.Kind, 0, last)}.",
                    Help = Guard(text, "<", $"{count}", at),
                },
                Stand(s.Nodes[1].Span, at.Type.Pir!.Width > 32 || s.Nodes[1].Kind == SyntaxKind.Binary ? "0" : t.IsSigned ? $"clamp({text}, 0, {last})" : $"min({text}, {last})"));
        }
        return t.Width > 64 ? In(at, Ty.U64) : at;
    }

    /// <summary>Binds a memory-backed place expression (for address-taking or assignment), or returns null otherwise.</summary>
    MemoryRead? PlaceOf(Syntax s) => InMemory(s) && Unwrapped(() => BindPlace(s, null)) is MemoryRead m ? m : null;

    /// <summary>Returns the root expression underneath member accesses, indexing, and optional slices.</summary>
    static Syntax RootOf(Syntax s, bool slices = false) {
        var root = s;
        // A slice can be writable as a view target, but never as a direct assignment root.
        while ((root.Kind is SyntaxKind.Select or SyntaxKind.Element || slices && root.Kind == SyntaxKind.Part) && root.Nodes.Count > 0) {
            root = root.Nodes[0];
        }
        return root;
    }

    bool InMemory(Syntax s) {
        var root = RootOf(s);
        return root.Kind == SyntaxKind.Name ? locals.TryGetValue(root.Text, out var v) && (v.Type is Ty.Ref or Ty.View || v.Type.HoldsView && Indexes(s)) : root.Kind == SyntaxKind.Invoke && TypeCalled(root.Nodes[0]) is Ty.Record;
    }

    /// <summary>Whether a place is or lies in an element, as <c>bag.items[i].count</c> does: of a struct that is a value, that is where its views begin.</summary>
    static bool Indexes(Syntax s) => s.Kind == SyntaxKind.Element || s.Kind == SyntaxKind.Select && s.Nodes.Count > 0 && Indexes(s.Nodes[0]);

    /// <summary>Returns whether a place or type expression depends on an earlier error.</summary>
    bool Unsaid(Syntax s) => s.Kind == SyntaxKind.Name && (declared.ContainsKey(s.Text) || Find(s.Text) is not null) ? locals.TryGetValue(s.Text, out var v) && v.Type.IsUnknown : Unwrapped(() => BindPlace(s, null)).Type.IsUnknown;

    /// <summary>Returns whether a place expression starts with an unresolved identifier (reporting N001 once).</summary>
    bool Nothing(Syntax s) => RootOf(s) is { Kind: SyntaxKind.Name } root && Find(root.Text) is null && !declared.ContainsKey(root.Text) && Unwrapped(() => Bind(root, null)).Type.IsUnknown;

    T Unwrapped<T>(Func<T> bind) => WithWrapping(false, bind);

    /// <summary>Binds without wrapping while keeping pending lane operations at exact width.</summary>
    T Carried<T>(Func<T> bind) {
        var saved = wrapping;
        wrapping = false;
        var value = bind();
        wrapping = saved;
        return value;
    }
    T WithWrapping<T>(bool wrap, Func<T> bind) {
        var saved = (wrapping, lanesLater, cuts);
        (wrapping, lanesLater, cuts) = (wrap, false, false);
        var value = bind();
        (wrapping, lanesLater, cuts) = saved;
        return value;
    }

    /// <summary>Creates a reference to an enum variant's payload in memory and enables lifetime tracking.</summary>
    HeldPlace Held(Expr at, Ty.Enum of, Ty.Value name, Span span, string text) {
        ends = true;
        return new HeldPlace(new Ty.Ref((Ty.Record)name.Of!), Past(at, of.Placed.Room), of, text, span);
    }

    /// <summary>True if the current function binds a reference into an enum payload (enables <see cref="HeldPlaces"/>).</summary>
    bool ends;

    // ---- Operators

    /// <summary>Takes a reference to <paramref name="inner"/>, or a view of it that writes.</summary>
    /// <param name="s">What says so: <c>&amp;x</c>, or the <c>x</c> of <c>x.f(...)</c>.</param>
    /// <param name="writer">The function <c>f</c> that would change <c>x</c>, or null.</param>
    Expr Address(Syntax s, Syntax inner, Ty? want, string? writer = null) {
        Expr No(string code, Message why) => Bad(code, s.Span, writer is null ? why : new($"`{writer}` changes what stands before its dot, and {Quoted(inner.Text, "this expression")} cannot be changed here") {
            Note = $"{why.Problem}.", Help = why.Help ?? why.Note,
        }, Stand(s.Span, inner.Text));
        // Bind once because an index expression may contain calls already run by an `else`.
        var held = where is (Where.Tick or Where.Migrate) && RootOf(inner) is { Kind: SyntaxKind.Name } root && Find(root.Text) is { Kind: VariableKind.State } field ? field : null;
        var passed = inner.Kind is SyntaxKind.Name or SyntaxKind.Part or SyntaxKind.Select or SyntaxKind.Element && !(inner.Kind == SyntaxKind.Name && !locals.ContainsKey(inner.Text) && held is not { Type.InPlace: true }) ? Unwrapped(() => BindPlace(inner, null, writable: true)) : PlaceOf(inner);
        if (passed is MemoryRead { Type: Ty.Population } crowd) {
            Turned(inner, Uses.Addresses);
            return !crowd.Only ? OneOf(crowd, true) : No("N011", new($"Cannot change `{inner.Text}`, which is only read here") { Help = "Give the parameter the type `&" + ((Ty.Population)crowd.Type).Field + "`." });
        }
        if (passed is not null && See(passed) is { } seen) {
            Turned(inner, Uses.Addresses);
            return seen.Type.Writes ? passed.Type is Ty.View ? passed : View(seen.Type, After(seen.First, seen.At), seen.Length) : No("N011", new($"Cannot take writable reference to read-only view `{seen.Type}`") {
                Help = "Pass the view without `&` to a read-only parameter, or supply writable storage.",
            });
        }
        if ((InMemory(inner) || held is not null || RootOf(inner).Kind == SyntaxKind.Invoke) && passed is MemoryRead { Type: Ty.Record target } place) {
            if (place.Only) {
                // A name for it, to read.
                return target.InPlace && want is not Ty.Ref ? OneOf(place, false, s.Span) : No("N011", new($"Cannot take writable reference to `{inner.Text}` through a read-only view") {
                    Help = target.InPlace ? $"It is only read here. Give what it comes from a type with `&`, such as `&{target}`." : "Use a writable view (`&[T]`) to obtain a mutable reference.",
                });
            }
            Turned(inner, Uses.Addresses);
            if (place.Of is { } lives) {
                ends = true;
                return new HeldPlace(new Ty.Ref(target), place.At, lives, inner.Text, s.Span);
            }
            return new Retyped(new Ty.Ref(target), place.At);
        }
        if (passed is MemoryRead { Type: Ty.Enum { Holds: true } kept, Only: var only } m) {
            if (only) {
                return No("N011", new($"Cannot take writable reference to `{inner.Text}` through a read-only view") {
                    Help = "Use a writable view (`&[T]`) to obtain a mutable reference.",
                });
            }
            if (!kept.Optional) {
                return No("T026", new($"Cannot take reference to payload enum `{kept}` directly") {
                    Help = $"Use `match &{inner.Text} {{ ... }}` to bind a reference to a variant payload.",
                });
            }
            if (kept.Some.Of is not Ty.Record there) {
                return No("T026", new($"Cannot take reference to non-struct optional payload `{kept.Some.Of}`") {
                    Help = $"Read the value directly and assign `{inner.Text}` whole.",
                });
            }
            Turned(inner, Uses.Addresses);
            return Once(m.At, at => new Build(new Ty.Maybe(new Ty.Ref(there)), new Expr[] { Held(at, kept, kept.Some, s.Span, inner.Text), new Comparison(Cmp.Ne, m with { Type = kept.Number, At = at }, Constant(kept.Number, 0)) }));
        }
        if (held is { Type: Ty.Enum { Holds: true } }) {
            return No("T026", new($"Cannot take reference to payload in state field `{held.Name}` this way") {
                Help = $"Pass `{inner.Text}` by value and assign `{held.Name}` whole.",
            });
        }
        if (held is { Type: Ty.Record { InPlace: false } }) {
            return No("T026", new($"Cannot take reference to by-value struct `{inner.Text}`") {
                Note = "This state field holds the struct by value.",
                Help = $"Assign its members, as in `{inner.Text}.{((Ty.Record)held.Type).Members[0].Name} = ...`, or pass `{inner.Text}` by value and assign the returned struct to `{held.Name}`.",
            });
        }
        if (IsOwnState(s)) {
            return Bad("T036", s.Span, new("`&state` can only be passed to a function taking `&State`") {
                Help = "Pass `&state` directly as the `&State` argument of a local function call.",
            }, Stand(s.Span, "0"));
        }
        if (inner.Kind == SyntaxKind.Name && Find(inner.Text) is { Type: Ty.Record } copied && CopyOf(copied, null) is { There.Length: > 0 } from) {
            return No("T026", new($"Cannot take reference `&` to `{inner.Text}`, {from.What}") { Help = $"{from.There}." });
        }
        return Unsaid(inner) ? UnknownValue : No("T026", new($"Cannot take reference `&` to {Quoted(inner.Text, "this expression")}") {
            Note = "For a struct reference, use a struct in memory, such as an array element.",
        });
    }

    Expr Unary(Syntax s, Ty? want, bool saturate = false) {
        if (s.Nodes.Count == 0 || s.Operator is not { } op) {
            return UnknownValue;
        }
        var inner = s.Nodes[0];
        if (s.Has("not")) {
            var b = Fit(inner, Ty.Bool);
            return b.Type.IsUnknown ? b : b is Literal l ? Constant(Ty.Bool, 1 - (BigInteger)l.Lanes[0]) : new Apply(Ty.Bool, UnaryOp.Not, b);
        }
        if (op.Kind == TokenKind.Ampersand) return Address(s, inner, want);
        if (op.Kind == TokenKind.Minus && inner.Kind == SyntaxKind.Number) {
            return Number(inner, want, true);
        }
        if (op.Kind == TokenKind.Tilde && Typeless(s, "~", want) is { } none) {
            return none;
        }
        var a = Bind(inner, op.Kind == TokenKind.Tilde && Flexible(inner) ? TypeNamedIn(inner) ?? want : want);
        if (a.Type.IsUnknown) {
            return a;
        }
        if (op.Kind == TokenKind.Tilde && a.Type is Ty.Enum { Set: true } bits) {
            return a is Literal known ? Bits(bits, (UInt128)Range.Of(bits.Whole with { Kind = Unsigned(bits.Whole.Kind) }).High ^ known.Lanes[0]) : new Apply(a.Type, UnaryOp.Not, a);
        }
        if (op.Kind == TokenKind.Tilde) {
            return a.Type.Pir is { IsInt: true } ? InOwnWidth(s, inner, "~", new Apply(a.Type, UnaryOp.Not, a))
                : Bad("T006", s.Span, new($"Bitwise `~` expects an integer or flag set, but found `{a.Type}`") {
                    Help = a.Type == Ty.Bool ? $"Use `not {inner.Text}` for boolean negation." : null,
                }, Stand(s.Span, a.Type == Ty.Bool ? $"not {inner.Text}" : inner.Text));
        }
        if (a.Type.Pir is not { } t || !t.IsNumeric) {
            return Bad("T006", s.Span, new($"Unary `-` expects a numeric operand, but found `{a.Type}`"), Stand(s.Span, inner.Text));
        }
        if (t.IsInt) {
            var zero = Constant(new Ty.Plain(t.Element), 0);
            if (saturate && !t.IsSigned) return Least(s, Arith.Min, a, zero, inner, inner);
            if (!saturate && asItIs.ContainsKey(s)) {
                asItIs[s] = Said(inner, a);  // Record the target type when negation is the whole exact-width expression.
            }
            return Arithmetic(Arith.Sub, zero, saturate ? Symmetric(a, inner) : a, inner.Span, inner.Span, s.Span, Mode.Proved, !saturate && asItIs.ContainsKey(s));
        }
        var neg = new Apply(a.Type, UnaryOp.Neg, a);
        return t.IsFixed ? LongNumber(a) ?? Exact(neg, Formula.Of(a).Unary(false), inner.Span, a.Type) : neg;
    }

    static Kind Unsigned(Kind k) => k switch {
        Kind.I8 => Kind.U8, Kind.I16 => Kind.U16, Kind.I32 => Kind.U32, Kind.I64 => Kind.U64,
        Kind.Bool or Kind.U8 or Kind.U16 or Kind.U32 or Kind.U64 or Kind.U128 or Kind.I128 or Kind.U256 or Kind.I256 or Kind.Fixed64 or Kind.Fixed32 or Kind.Unit64 or Kind.Snorm16 or Kind.Float16 or Kind.Float32 or Kind.Open or Kind.Ptr => k,
    };

    /// <summary>Creates a flag-set constant literal from its bit pattern.</summary>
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

    internal static Cmp? CompareOf(TokenKind k) => k switch {
        TokenKind.Equal => Cmp.Eq, TokenKind.NotEqual => Cmp.Ne, TokenKind.Less => Cmp.Lt, TokenKind.LessEqual => Cmp.Le, TokenKind.Greater => Cmp.Gt, TokenKind.GreaterEqual => Cmp.Ge,
        _ => null,
    };

    /// <summary>
    /// Binds two operands when the second supplies the first's expected type, evaluating side effects in source order.
    /// </summary>
    /// <remarks>
    /// Probes the second operand in a quiet checker when the first contains names or calls, avoiding premature flow facts from the second operand.
    /// </remarks>
    (Expr A, Expr B) Backwards(Syntax one, Syntax second, Ty? want, Func<Ty, Expr> first) {
        if (!quietly && !Unnamed(one)) {
            var quiet = Quiet();
            (quiet.asItIs, quiet.spine) = (new(asItIs), [.. spine]);
            if (quiet.Bind(second, want).Type is { IsUnknown: false } type) {
                return (first(type), Bind(second, want));
            }
        }
        var known = Bind(second, want);
        return (known.Type.IsUnknown ? UnknownValue : first(known.Type), known);
    }

    static bool Unnamed(Syntax s) => s.Kind != SyntaxKind.Name && s.Nodes.All(Unnamed);

    (Expr A, Expr B) Pair(Syntax l, Syntax r, Ty? want, Arith? operation = null, bool asItIs = false) {
        var product = operation == Arith.Mul;
        Ty Hint(Ty t) => product && t.Pir?.Kind == Kind.Unit64 && want?.Pir?.Kind == Kind.Fixed64 ? Ty.Fixed64 : ElementOf(t);
        var (left, right) = (Numbers(l), Numbers(r));
        var wanted = want;
        if (!product) want = Shared(want, l, r);
        if (Lengthy(l) != Lengthy(r) && left == Bare.Typed && right == Bare.Typed) {
            return Lengthy(r) ? Bind(l, want) is var of ? (of, of.Type.IsUnknown ? UnknownValue : Bind(r, of.Type)) : default : Backwards(l, r, want, type => Bind(l, type));
        }
        if (left == Bare.Typed && right == Bare.Typed && Open(l) != Open(r)) {
            return Open(r) ? Bind(l, product ? null : want) is var of ? (of, of.Type.IsUnknown ? UnknownValue : Bind(r, Hint(of.Type))) : default : Backwards(l, r, product ? null : want, type => Bind(l, Hint(type)));
        }
        Expr Factor(Syntax s, Ty hint, Syntax? other = null) {
            // Integer coefficients outside the unit64 range stay exact in the formula until storage.
            while (s is { Kind: SyntaxKind.Group, Nodes.Count: 1 }) s = s.Nodes[0];
            // Use the expected fixed-point type beside an integer, defaulting to fixed64.
            if (hint.Pir is { IsInt: true } && Divided(s) && where != Where.Shader && !InFloats && (wanted is null || wanted.Pir is { IsFixed: true }))
                hint = wanted is null ? Ty.Fixed64 : ElementOf(wanted);
            else if (hint.Pir is { IsInt: true } && Divided(s) && InFloats) hint = Ty.Float32;
            // In exact-width contexts, untyped integer constants keep their exact mathematical value.
            if (asItIs && hint is Ty.Plain { IsWhole: true } whole && Exactly(s) is { } made) {
                var exact = Range.Exactly(made);
                return (exact.Within(Range.Of(whole.Pir!)) ? whole : Wider(whole.Pir!.Kind.IsSigned, Ty.U256.Pir!, exact)) is { } held ? Constant(held, made)
                    : Bad("T002", s.Span, new($"Constant expression `{made}` does not fit in {Range.MostWidth} bits") {
                        Help = $"Reduce the constant value so it fits in a {Range.MostWidth}-bit integer.",
                    }, Stand(s.Span, "0"));
            }
            if (asItIs && hint is Ty.Plain { IsWhole: true } && s is { Kind: SyntaxKind.Conditional, Nodes: [_, var one, var two] } && Exactly(one) is { } x && Exactly(two) is { } y) {
                var ends = Range.Exactly(x).Join(Range.Exactly(y));
                hint = ends.Within(Range.Of(hint.Pir!)) ? hint : Wider(hint.Pir!.Kind.IsSigned, Room(hint.Pir), ends) ?? hint;
            }
            if (operation is Arith.Mul or Arith.Div && hint.Pir?.Kind == Kind.Unit64 && Exactly(s) is { } n && (n >= 2 || n < -2) && BigInteger.Abs(n) < BigInteger.One << 127)
                return Inexact(s, hint.Pir.Element) ?? Constant(Ty.Unit64, n.Sign < 0 ? long.MinValue : long.MaxValue) with { Exact = Formula.Number(n, 1) };
            var (saved, faced) = (met, facing);
            // Products accept fixed64 alongside unit64, so widen the literal factor directly.
            (met, facing) = (product ? s : other, other);
            var value = Bind(s, hint);
            (met, facing) = (saved, faced);
            return value;
        }
        if (left != Bare.Typed && right != Bare.Typed) {
            var type = want ?? Alone(l, r);
            return (Factor(l, type), Factor(r, type));
        }
        if (left != Bare.Typed) {
            // The count of a shift says nothing of the number that is shifted: in `1 << n` that takes the wider type of the place.
            var shifted = operation == Arith.Shl && !choosing && want is Ty.Plain { IsWhole: true, Type.IsVector: false } place ? place.Bare : null;
            return Backwards(l, r, shifted is null ? want : null, type => Factor(l, shifted is { Pir: { } wide } && type.Pir is { IsInt: true } count && wide.Width > count.Width ? shifted : Hint(type), r));
        }
        // A mixed product's result type does not determine either factor's literal type.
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
                if (arith is not (Arith.Shl or Arith.Shr)) WidenEach(l, r, a, b);
                if (arith == Arith.Shl && Numbers(s) == Bare.Whole && a.Type.Pir is { IsInt: true } held && b is Literal { Range.Low: var by } && by >= 0 && by < Range.MostWidth
                    && !new Range(a.Range.Low << (int)by, a.Range.High << (int)by).Within(Range.Of(held))) {
                    return Bad("T002", s.Span, new($"Shift result has an inferred upper bound of `{a.Range.High << (int)by}`, which overflows `{a.Type}`") {
                        Help = "Use a smaller shift or value, or use a wider integer type.",
                    }, Stand(s.Span, l.Text));
                }
                if (asItIs.ContainsKey(s)) {
                    var (x, y) = (Said(l, a), Said(r, b));
                    asItIs[s] = x is null || y is null || x == y ? x ?? y : Ty.Unknown;
                }
                var was = widening;
                widening = spine.Contains(s.Span) ? s.Span : null;
                try {
                    return Arithmetic(arith, a, b, l.Span, r.Span, s.Span, mode, asItIs.ContainsKey(s), arith == Arith.Mul ? want : null);
                } finally {
                    widening = was;
                }
            }
            return arith == Arith.Shl ? InOwnWidth(s, l, "<<", Made()) : Made();
        }
        if (CompareOf(op.Kind) is { } cmp) {
            if (where == Where.Shader && (IsNone(l) || IsNone(r)) && cmp is (Cmp.Eq or Cmp.Ne) && Unwrapped(() => Bind(IsNone(l) ? r : l, null)) is Sampled { Place.Type: Ty.Enum { Optional: true } } asked) {
                return cmp == Cmp.Ne ? Present(asked) : new Apply(Ty.Bool, UnaryOp.Not, Present(asked));
            }
            if (where != Where.Shader && cmp is Cmp.Eq or Cmp.Ne && IsNone(l) != IsNone(r) && Find("none") is null && Unwrapped(() => Arrived(IsNone(l) ? r : l)) is { } gives) {
                return cmp == Cmp.Ne || gives.Type.IsUnknown ? gives : new Apply(Ty.Bool, UnaryOp.Not, gives);
            }
            if ((IsNone(l) || IsNone(r)) && Find("none") is null && Unsaid(IsNone(l) ? r : l)) {
                return UnknownValue;  // Operand error may have been an optional value.
            }
            if (l.Kind == SyntaxKind.Text && r.Kind != SyntaxKind.Text) {
                (l, r) = (r, l);  // Text takes its length from what stands on the other side.
                cmp = cmp.Mirrored;
            }
            // Two vectors are equal if every lane is, and differ if any lane does. A tuple beside a struct is no vector.
            bool Row(Syntax tuple, Syntax beside) => tuple is { Kind: SyntaxKind.Group, Nodes.Count: > 1 } && Unwrapped(() => Own(beside)) is Ty.Record;
            if (cmp is Cmp.Eq or Cmp.Ne && (Laned(l) || Laned(r)) && !Row(l, r) && !Row(r, l)) return AskedOfLanes(s, cmp == Cmp.Eq ? "all" : "any", s, cmp == Cmp.Eq);
            if (where != Where.Shader && (KeptIn(l) ?? KeptIn(r)) is { InPlace: true } array) {
                var other = IsNone(l) ? r : l;
                return cmp is not (Cmp.Eq or Cmp.Ne) || !IsNone(l) && !IsNone(r) ? Bad("T011", s.Span, new($"Cannot compare `{array}` whole") {
                        Help = "Unwrap it with `if let` and compare its elements, or compare it with `none`.",
                    }, Stand(s.Span, "false"))
                    : BindPlace(other, null) is MemoryRead there ? cmp == Cmp.Ne ? Present(there) : new Apply(Ty.Bool, UnaryOp.Not, Present(there)) : UnknownValue;
            }
            // An optional result beside a value is equal to it where it is there and equal: `previous_prime(n = 3) == 2`.
            if (where != Where.Shader && cmp is Cmp.Eq or Cmp.Ne && !IsNone(l) && !IsNone(r) && (Answered(l) ? l : Answered(r) ? r : (Syntax?)null) is { } maybe) {
                var other = maybe == l ? r : l;
                var (store, name) = Keep(BindPlace(maybe, null));
                var of = (Ty.Maybe)name.Type;
                var (there, value) = Answer(name, of);
                // Both are compared as the bare type: what stands beside the result need not lie in the range that it declares.
                value = value with { Type = value.Type.Bare };
                var beside = Bind(other, of.Of.Bare);
                var said = maybe == l ? Compared(Cmp.Eq, value, beside, l, r, s) : Compared(Cmp.Eq, beside, value, l, r, s);
                if (said.Type.IsUnknown) return said;
                Expr equal = new Logic(true, there, said);
                return After(store, cmp == Cmp.Eq ? equal : new Apply(Ty.Bool, UnaryOp.Not, equal));
            }
            // Compare optional values, including comparisons against `none`, directly.
            if (where != Where.Shader) {
                Spine(l);
                Spine(r);
            }
            var (a, b) = (KeptIn(l) ?? KeptIn(r)) is { } kept ? Unwrapped(() => (Bind(l, kept), Bind(r, kept))) : Unwrapped(() => Pair(AsItIs(l), AsItIs(r), null, null, where != Where.Shader));
            WidenEach(l, r, a, b);
            return Compared(cmp, a, b, l, r, s);
        }
        var and = s.Has("and") || op.Kind == TokenKind.Ampersand;
        // For doubled logical operators (`&&`, `||`), the parser already reported the error and the intended operator is unknown.
        Expr Asked(Syntax of) => !Doubled(s) ? Fit(of, Ty.Bool) : Bind(of, null) is var asked && asked.Type == Ty.Bool ? asked : UnknownValue;
        var left = Asked(l);
        Doubt(l);
        var saved = flow;
        flow = flow.Clone();
        Narrow(left, and);
        var right = Behind(() => Asked(r));
        flow = saved.Past(flow);
        return left.Type.IsUnknown || right.Type.IsUnknown ? UnknownValue : new Logic(and, left, right);
    }

    /// <summary>
    /// Tracks arithmetic subexpressions evaluated without intermediate overflow (value is the shared operand type,
    /// null if untyped, or <see cref="Ty.Unknown"/> if operand types conflict).
    /// </summary>
    Dictionary<Syntax, Ty?> asItIs = [];

    /// <summary>Returns the operand type contributed by <paramref name="s"/> (null for untyped literals).</summary>
    Ty? Said(Syntax s, Expr e) => s is { Kind: SyntaxKind.Group, Nodes.Count: 1 } ? Said(s.Nodes[0], e)
        // A deferred `let` binding preserves its declared operand type regardless of evaluation width.
        : s.Kind == SyntaxKind.Name && Find(s.Text) is { } v && stands.TryGetValue(v, out var stood) ? stood.Type.Bare
        : asItIs.TryGetValue(s, out var known) ? known : Numbers(s) == Bare.Typed ? (e.Type as Ty.Plain)?.Bare ?? e.Type : null;

    /// <summary>Checks that integer <paramref name="e"/> fits <paramref name="type"/> and converts it, branching to the active <c>else</c> if it does not fit.</summary>
    Expr Held(Expr e, Ty type) {
        var ends = Range.Of(type.Pir!);
        if (!PastWide(e)) return In(Within(e, ends), type);
        var (exact, words) = Counted(e, ahead!);
        if (e.Range.Low < ends.Low) Fail(new Comparison(Cmp.Ge, exact, Constant(type, ends.Low)));
        if (e.Range.High > ends.High) Fail(new Comparison(Cmp.Le, exact, Constant(type, ends.High)));
        // Of a number that fits, the lowest words are the whole. A formula counts in steps, as `x * 3` does in steps of 3.
        var (all, step) = (Range.Of(Ty.U256.Pir!), e.Exact!.Unit.N);
        Expr lowest = new Build(Ty.U256, [.. Enumerable.Range(0, PType.WideWords).Select(i => Part(words, Ty.U64, i, 1, -1))]) { Range = all };
        if (!step.IsOne) lowest = new Operate(Ty.U256, Arith.Mul, Mode.Wrap, lowest, Cyclic(step, (Ty.Plain)Ty.U256)) { Range = all };
        return new Cast(type, ConvertOp.Wrap, lowest) { Range = e.Range.Meet(ends) };
    }

    /// <summary>Checks that integer <paramref name="e"/> lies in <paramref name="ends"/>, branching to the active <c>else</c> if it does not.</summary>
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

    /// <summary>Reports T039 when an operator needs an integer width and no operand supplies one.</summary>
    Expr? Typeless(Syntax s, string what, Ty? want) {
        static bool Dots(Syntax s) => s.Kind == SyntaxKind.Dotted || s.Nodes.Any(Dots);
        if (Numbers(s) != Bare.Whole || Dots(s)) {
            return null;
        }
        var number = BareNumbers(s).First();
        var type = want?.Pir is { IsInt: true } t ? t.Element.ToString() : number.Letter is not null ? "u8" : "u64";
        // In a function over several types the place has the type that stands for them: `T(117)` holds for each, and `117u64` for one.
        if (chosen is { Name.Length: > 0 } c && want?.Pir is { IsInt: true, IsVector: false } own && own.Kind == c.Kind) {
            return Bad("T039", s.Span, new($"`{what}` requires a concrete integer type") {
                Help = $"Give an operand the type that the function is written over, for example `{c.Name}({number.Text})`.",
            }, Stand(number.Span, $"{c.Name}({number.Text})"));
        }
        return Bad("T039", s.Span, new($"`{what}` requires a concrete integer type") {
            Help = number.TakesSuffix ? $"Add a type suffix to an operand, for example `{number.Text}{type}`." : $"Give an operand a type, for example `{type}({number.Text})`.",
        }, WithType(number, type));
    }

    /// <summary>Reports T001 when untyped integer division drops a remainder in a fixed-point or floating-point context.</summary>
    Expr? Inexact(Syntax s, PType expected) {
        if (Lossy(s) is not { } lost) return null;
        if (Known(lost) is { } k) return Used(lost, k, new Ty.Plain(expected));
        var (l, r) = (lost.Nodes[0], lost.Nodes[1]);
        var (a, b) = (Exactly(l)!.Value, Exactly(r)!.Value);
        var cure = expected.Kind == Kind.Unit64 ? Stand(l.Span, $"fixed64({l.Text})") : IsDecimal(l) ? StandAt(l.Span.End, ".0") : IsDecimal(r) ? StandAt(r.Span.End, ".0") : Stand(l.Span, $"{(expected.IsFloat ? "float32" : "fixed64")}({l.Text})");
        return Bad("T001", lost.Span, new($"Expected `{expected}`, but {Quoted(lost.Text, "this")} is integer division") {
            Note = $"Integer division produces `{BigInteger.Divide(a, b)}` and drops the remainder `{a % b}`.",
            Help = "For a fractional quotient, use a decimal operand and a type that holds both operands.",
        }, cure);
    }

    /// <summary>
    /// The rule of <c>spec/lang.md §4</c>, "Exact width": whether <paramref name="s"/>, where it is exact itself, takes its operands exactly too.
    /// The operands of everything else have to fit their types. This is the only place that says so.
    /// </summary>
    bool CarriesExact(Syntax s) => Widens(s) || s.Kind switch {
        SyntaxKind.Group => s.Nodes.Count == 1,
        // A deferred `let` binding propagates exact width to its initializer where read.
        SyntaxKind.Name => Find(s.Text) is { } v && stands.ContainsKey(v),
        SyntaxKind.Binary => s is { Nodes.Count: >= 2, Operator: { } op } && !s.Has("and") && !s.Has("or") && !Doubled(s)
            && ArithOf(op.Kind) is Arith.Add or Arith.Sub or Arith.Mul or Arith.Div or Arith.Rem or Arith.And or Arith.Shr,
        _ => CalleeOf(s) == Called.Sum,
    };

    bool Widens(Syntax s) => s.Kind == SyntaxKind.Conditional ? s.Nodes.Count == 3
        : s.Kind == SyntaxKind.Unary ? s is { Nodes.Count: 1, Operator.Kind: TokenKind.Minus } && !s.Has("not")
        : CalleeOf(s) == Called.BuiltIn && (s.Nodes[0].Text, ArgumentsOf(s).Count) is ("min" or "max", 2) or ("clamp", 3) or ("abs", 1);

    /// <summary>Widens two integers of different widths to a common type in exact-width context and records the target type.</summary>
    (Expr, Expr) Met(Syntax s, Syntax l, Syntax r, Expr a, Expr b) {
        if (!asItIs.ContainsKey(s) || a.Type is not Ty.Plain { IsWhole: true } || b.Type is not Ty.Plain { IsWhole: true }) {
            return (a, b);
        }
        var (x, y) = (Said(l, a), Said(r, b));
        asItIs[s] = x is null || y is null || x == y ? x ?? y : Ty.Unknown;
        return a.Type == b.Type ? (a, b) : Meeting(a, b) is { } both ? (In(a, both), In(b, both)) : (TooWide(s, l), UnknownValue);
    }

    /// <summary>
    /// Gives two numbers of different whole types the one that holds every value of the other: operands, the arms of an <c>if</c>, and what
    /// <c>min</c>, <c>max</c> and <c>clamp</c> take. Where neither does, as with <c>u32</c> and <c>i32</c>, they stay as they are and are refused.
    /// </summary>
    (Expr, Expr) Common(Expr a, Expr b) {
        if (choosing || where == Where.Shader || a.Type is not Ty.Plain { IsWhole: true, Type: { IsVector: false } x } || b.Type is not Ty.Plain { IsWhole: true, Type: { IsVector: false } y } || x == y) return (a, b);
        return Range.Of(y).Within(Range.Of(x)) ? (a, In(b, a.Type.Bare)) : Range.Of(x).Within(Range.Of(y)) ? (In(a, b.Type.Bare), b) : (a, b);
    }

    /// <summary>Refuses exact values that no whole type holds together.</summary>
    Expr TooWide(Syntax s, Syntax first) => Bad("R001", s.Span, new($"The values in {Quoted(s.Text, "this expression")} together need more than 128 bits") {
        Help = "Give one of them a smaller range, or convert it first with `sat` or `wrap`.",
    }, Stand(s.Span, first.Text));

    /// <summary>Marks exact-width subexpressions inside comparisons, indices, slice ends, or before an <c>else</c>.</summary>
    Syntax AsItIs(Syntax s) {
        // Shaders do not support wider integer widths.
        if (where == Where.Shader || !CarriesExact(s)) {
            return s;
        }
        if (s.Kind != SyntaxKind.Group) {
            asItIs.TryAdd(s, null);
        }
        switch (s.Kind) {
            case SyntaxKind.Name:
                break;
            case SyntaxKind.Conditional:
                AsItIs(s.Nodes[1]);
                AsItIs(s.Nodes[2]);
                break;
            case SyntaxKind.Invoke:
                // `sum` hands exact width to its argument itself, since only there the lanes are known.
                foreach (var a in CalleeOf(s) == Called.Sum ? [] : ArgumentsOf(s)) {
                    AsItIs(a.Value);
                }
                break;
            default:
                AsItIs(s.Nodes[0]);
                AsItIs(s.Nodes[^1]);
                break;
        }
        return s;
    }

    /// <summary>
    /// Spans of a comparison's operands and nested <c>+</c>, <c>-</c>, <c>*</c> subexpressions (through parentheses).
    /// These may exceed 128 bits up to <see cref="Formula.ComparedBits"/> as exact formulas consumed only by the comparison.
    /// </summary>
    HashSet<Span> spine = [];
    /// <summary>Span of the comparison-operand <c>+</c>, <c>-</c>, or <c>*</c> node currently being bound, if any.</summary>
    Span? widening;

    void Spine(Syntax s) {
        if (s.Kind == SyntaxKind.Name && Find(s.Text) is { } v && stands.ContainsKey(v)) {
            // A deferred `let` binding propagates comparison-operand status where read.
            spine.Add(s.Span);
        } else if (s.Kind == SyntaxKind.Group && s.Nodes.Count == 1) {
            Spine(s.Nodes[0]);
        } else if (s.Kind == SyntaxKind.Binary && s.Nodes.Count >= 2 && s.Operator is { } op && ArithOf(op.Kind) is Arith.Add or Arith.Sub or Arith.Mul
            && !(s.Has("and") || s.Has("or")) && !Doubled(s)) {
            spine.Add(s.Span);
            Spine(s.Nodes[0]);
            Spine(s.Nodes[^1]);
        }
    }

    /// <summary>Returns whether an integer expression exceeds every 128-bit type as an exact comparison formula.</summary>
    static bool PastWide(Expr e) => e.Exact is not null && e.Type.Pir is { IsInt: true } t && !e.Range.Within(Range.Of(t));

    /// <summary>
    /// Builds an exact integer formula (up to <see cref="Formula.ComparedBits"/> bits) for a comparison operand that exceeds 128 bits.
    /// </summary>
    /// <remarks>Only comparisons may consume this result (lowering compares word by word). Returns null if widening is disallowed.</remarks>
    Expr? Widened(Arith op, Expr a, Expr b, Span all) {
        if (widening != all || op is not (Arith.Add or Arith.Sub or Arith.Mul) || wrapping || where is Where.Shader or Where.Constant
            || a.Type.Pir is not { IsInt: true, IsVector: false } || b.Type.Pir is not { IsInt: true, IsVector: false }) {
            return null;
        }
        var plan = Formula.Binary(op, Formula.Of(a), Formula.Of(b));
        if (!plan.IsComparable) {
            return Bad("R001", all, new($"Cannot fit the exact range of this calculation in {Formula.ComparedBits} bits") {
                Note = $"Inferred range is `{plan.At(1).Low}..={plan.At(1).High}`.",
                Help = "Narrow the operands or split the comparison into smaller ones.",
            }, Stand(all, "0"));
        }
        Outside(all, "arithmetic past 128 bits", Stand(all, $"wrap({Text(all)})"));
        // `PastWide` reads this range, in whole numbers.
        return new Operate(Ty.I128, op, Mode.Proved, a, b) { Exact = plan, Range = plan.At(1) };
    }

    /// <summary>Stores metadata for a deferred <c>let</c> binding: its arithmetic expression, operand type, and interval bounds at declaration.</summary>
    internal sealed record Standing(Syntax Value, Ty Type, Range Bounds) {
        /// <summary>Local holding the exact value (in its working width or limb words past 128 bits), or null if no formula holds it.</summary>
        public Expr? Exact { get; init; }
        /// <summary>Local holding the value wrapped to <see cref="Type"/>.</summary>
        public Expr? Wrapped { get; init; }
    }
    readonly Dictionary<Variable, Standing> stands = [];

    /// <summary>
    /// Returns deferred-binding info if <paramref name="init"/> is an arithmetic expression over literals and names, with their lanes, members and
    /// elements, whose value may overflow its type.
    /// </summary>
    /// <remarks>Returns null when other diagnostics also apply so those errors stay reported at the binding.</remarks>
    Standing? Stands(Syntax init) {
        if (Ring(init) is not { } ring) return null;
        var quiet = Quiet();
        if (quiet.Bind(init, null) is var bound && !quiet.diagnostics.Any && !bound.Type.IsUnknown) return null;
        // A constant subtree such as `32 - 72` in u32 can exceed the type even though each literal fits.
        var constants = Constants(init).ToList();
        if (quiet.diagnostics.All.Any(d => d.Code != "R001" && !(d.Code == "T002" && constants.Any(c => c.Start <= d.Span.Start && d.Span.End <= c.End)))) return null;
        return ring;

        // Subexpressions containing no variable or constant names.
        static IEnumerable<Span> Constants(Syntax n) => n.Kind is SyntaxKind.Group or SyntaxKind.Unary or SyntaxKind.Binary && !Named(n) ? [n.Span] : n.Nodes.SelectMany(Constants);
        static bool Named(Syntax n) => n.Kind == SyntaxKind.Name || n.Nodes.Any(Named);
    }

    /// <summary>Returns interval bounds for an arithmetic expression of one integer type over literals and names, or null otherwise.</summary>
    Standing? Ring(Syntax init) {
        if (where is Where.Shader or Where.Constant || wrapping) return null;
        Ty? type = null;
        Checker? literals = null;
        Range? Of(Syntax n) {
            switch (n.Kind) {
                case SyntaxKind.Group when n.Nodes.Count == 1:
                    return Of(n.Nodes[0]);
                case SyntaxKind.Number:
                    return Literal(n) is { } k ? Range.Exactly(k) : null;
                case SyntaxKind.Unary when n.Nodes.Count == 1 && n.Operator is { Kind: TokenKind.Minus }:
                    return Of(n.Nodes[0]) is { } r ? Range.Arith(Arith.Sub, Range.Exactly(0), r) : null;
                case SyntaxKind.Binary when n.Nodes.Count >= 2 && n.Operator is { } op
                    && ArithOf(op.Kind) is Arith.Add or Arith.Sub or Arith.Mul
                    && !(n.Has("and") || n.Has("or")) && !Doubled(n):
                    return Of(n.Nodes[0]) is { } x && Of(n.Nodes[^1]) is { } y ? Range.Arith(ArithOf(op.Kind)!.Value, x, y) : null;
                case SyntaxKind.Name when Find(n.Text) is { } v && (v.Kind is VariableKind.Local or VariableKind.Parameter || where == Where.Tick)
                    && v.Type is Ty.Plain { IsWhole: true } && Joined(v.Type.Bare) is { } joined:
                    type = joined;
                    return stands.TryGetValue(v, out var inner) ? inner.Bounds : ReadOf(v, n.Span).Range;
                case SyntaxKind.Name when Find(n.Text) is null:
                    // A name of one known number (a constant, or a generic's number of lanes) is a literal.
                    return Literal(n) is { } known ? Range.Exactly(known) : null;
                case SyntaxKind.Select when Flexible(n):
                    return Literal(n) is { } other ? Range.Exactly(other) : null;
                case SyntaxKind.Select or SyntaxKind.Element when Quiet() is var quiet && quiet.Bind(n, null) is { Type: Ty.Plain { IsWhole: true } read } part
                    && !quiet.diagnostics.Any && Joined(read.Bare) is { } both:
                    // A lane, a member or an element is read where the `let` is made, as a name is.
                    type = both;
                    return part.Range;
                default:
                    return null;
            }
        }
        // One element type: a single number may meet vectors of its own element, and then the tree is of the vector type.
        Ty? Joined(Ty t) => type is null || type == t ? t
            : type.Pir!.Element == t.Pir!.Element ? (type.Pir.Lanes >= t.Pir.Lanes ? type : t) : null;
        if (Of(init) is not { } bounds || type is null) return null;
        // A literal takes the type and must fit it.
        if (Literals(init).Any(k => !Range.Exactly(k).Within(Range.Of(type.Pir!)))) return null;
        return new(init, type, bounds);

        BigInteger? Literal(Syntax n) => (literals ??= Quiet()).Bind(n, type ?? Ty.I64) is Literal { Range: var r } && r.Low == r.High ? r.Low : null;
        IEnumerable<BigInteger> Literals(Syntax n) => (n.Kind == SyntaxKind.Number || n.Kind == SyntaxKind.Select && Flexible(n)) && Literal(n) is { } k ? [k] : n.Nodes.SelectMany(Literals);
    }

    /// <summary>
    /// Evaluates a deferred <c>let</c> binding once at declaration for both exact-width and wrapped uses.
    /// </summary>
    /// <remarks>Storing the results in locals keeps chained deferred bindings linear in size; unused values are eliminated as dead code.</remarks>
    Standing Worked(Standing stood) {
        return stood with { Exact = Made(false), Wrapped = Made(true) };

        Expr? Made(bool wrapped) {
            var quiet = Quiet();
            if (quiet.Alone(stood.Value, wrapped) is var tried && (quiet.diagnostics.Any || tried.Type.IsUnknown)) return null;
            var made = Alone(stood.Value, wrapped);
            if (made is Literal) return made;
            var steps = ahead ?? (before ??= []);
            if (PastWide(made)) return Counted(made, steps).Exact;
            var (store, name) = Keep(made);
            steps.Add(store);
            return name;
        }
    }

    /// <summary>Works out a whole number that no type holds, and names its words.</summary>
    (Expr Exact, Read Words) Counted(Expr made, List<Statement> steps) {
        var (store, name) = Keep(new Limbs(made));
        steps.Add(store);
        return (new Retyped(made.Type, name) { Range = made.Range, Exact = made.Exact! with { Op = Form.Read, Leaf = name, Parts = [], Folded = null } }, name);
    }

    /// <summary>Binds an expression standalone, either exact-width for comparisons or wrapped under <c>wrap</c>.</summary>
    Expr Alone(Syntax s, bool wrapped) {
        var (marks, spines) = (asItIs, spine);
        (asItIs, spine) = ([], []);
        try {
            return WithWrapping(wrapped, () => {
                if (!wrapped) Spine(AsItIs(s));
                return Bind(s, null);
            });
        } finally {
            (asItIs, spine) = (marks, spines);
        }
    }

    /// <summary>Returns the expression held by a deferred <c>let</c>, refreshed with flow ranges known at the current point.</summary>
    Expr? Now(Expr? held) => held is Read r ? ReadPlace(r.Place) : held;

    /// <summary>
    /// Resolves a read of a deferred <c>let</c> binding: exact in comparisons, indices, slice ends, or before <c>else</c>;
    /// wrapped under <c>wrap</c>; otherwise proved to fit its type.
    /// </summary>
    Expr Stood(Syntax s, Variable v, Standing stood) {
        Local(v, s.Span);
        if (wrapping && Now(stood.Wrapped) is { } wrapped) return wrapped;
        if (Now(stood.Exact) is { } exact) {
            // A constant part past the type, as `32 - 72` in `u32`, is refused under `wrap`; the exact value wraps all the same.
            if (wrapping && !PastWide(exact)) return new Cast(stood.Type, ConvertOp.Wrap, exact);
            if (asItIs.ContainsKey(s) && (!PastWide(exact) || spine.Contains(s.Span))) return exact;
            if (!PastWide(exact)) {
                if (exact.Range.Within(Range.Of(stood.Type.Pir!))) return In(exact, stood.Type);
            }
        }
        var text = Text(stood.Value.Span);
        return Bad("R001", s.Span, new($"Cannot prove that deferred binding `{v.Name}` fits `{stood.Type}` here") {
            Note = $"`{v.Name}` binds `{text}` with inferred range {Bounds.Show(stood.Type.Pir!.Kind, stood.Bounds.Low, stood.Bounds.High)}.",
            Help = $"Guard `{v.Name}`, wrap it with `wrap({v.Name})`, or compute it in a wider type.",
            Places = [(stood.Value.Span, "bound here")],
        }, Stand(s.Span, $"wrap({v.Name})"));
    }

    /// <summary>Tries 64 bits then 128, preferring the requested signedness at each width, and 256 where <paramref name="most"/> has them. Returns null if none fits.</summary>
    static Ty? Wider(bool signed, PType most, params ReadOnlySpan<Range> all) {
        var whole = all[0];
        foreach (var r in all) whole = whole.Join(r);
        return (signed ? new[] { Ty.I64, Ty.U64, Ty.I128, Ty.U128, Ty.I256, Ty.U256 } : [Ty.U64, Ty.I64, Ty.U128, Ty.I128, Ty.U256, Ty.I256])
            .FirstOrDefault(t => (most.IsWide || !t.Pir!.IsWide) && whole.Within(Range.Of(t.Pir!)));
    }

    /// <summary>Whether what is worked out now goes into a place of 256 bits. Only there, and beside a number that has them, does exact arithmetic grow past 128.</summary>
    bool widePlace;

    /// <summary>The type that says how far exact arithmetic on operands of type <paramref name="t"/> may grow.</summary>
    PType Room(PType t) => widePlace ? Ty.U256.Pir! : t;

    /// <summary>Returns a common integer type holding both operands' ranges, or null if none fits.</summary>
    Ty? Meeting(Expr a, Expr b) => a.Type == b.Type || b.Range.Within(Range.Of(a.Type.Pir!)) ? a.Type : a.Range.Within(Range.Of(b.Type.Pir!)) ? b.Type : Wider(a.Type.Pir!.Kind.IsSigned && b.Type.Pir!.Kind.IsSigned, Room(a.Type.Pir!.IsWide ? a.Type.Pir : b.Type.Pir!), a.Range, b.Range);

    /// <summary>Converts an integer expression to <paramref name="type"/>, which is proved to hold its range.</summary>
    static Expr In(Expr e, Ty type) => e.Type == type ? e : e is Literal ? Constant(type, e.Range.Low)
        // Arithmetic on less than 32 bits is done in the wider type at once: its operands fill a register already, and nothing is cut afterwards.
        : e is Operate { Op: Arith.Add or Arith.Sub or Arith.Mul, Mode: Mode.Proved, Exact: null, Type: Ty.Plain { Type: { IsVector: false, Width: < 32 } from } } o
            && type.Pir is { IsInt: true, IsVector: false, Width: 32 or 64 } to && Range.Of(from).Within(Range.Of(to)) ? o with { Type = type, A = In(o.A, type), B = In(o.B, type) }
        : new Cast(type, e.Type.Pir!.Kind.IsSigned && !type.Pir!.Kind.IsSigned || e.Type.Pir.Width >= type.Pir!.Width ? ConvertOp.Wrap : ConvertOp.Convert, e) { Range = e.Range };

    /// <summary>Returns whether a binary syntax node uses <c>&amp;&amp;</c> or <c>||</c> (already reported as S007).</summary>
    static bool Doubled(Syntax s) => s.Token(TokenKind.Ampersand, 1) is not null || s.Token(TokenKind.Pipe, 1) is not null;

    Expr Compared(Cmp cmp, Expr a, Expr b, Syntax l, Syntax r, Syntax s) {
        (a, b) = (SampleValue(a, l.Span), SampleValue(b, r.Span));
        if (a.Type.IsUnknown || b.Type.IsUnknown) {
            return UnknownValue;
        }
        // Beside an array or a view of fixed length, a view whose length is known only when the code runs is asked for that first.
        Range? Many(Expr e) => Entire(e) is { Count: { } n } ? Range.Exactly(n) : e.Type is Ty.View { One: false } v ? (LengthOf(e) is Read r ? ReadPlace(r.Place) : LengthOf(e))?.Range ?? v.Lengths : null;
        var opens = where != Where.Shader && (Entire(a) ?? Entire(b)) is not null && Many(a) is { } many && Many(b) is { } others && (many != others || Entire(a) is null);
        if (!opens && Lies(a) && cmp is (Cmp.Eq or Cmp.Ne)) {
            return Alike(cmp == Cmp.Eq, a, b, s);
        }
        if ((opens || a.Type is Ty.View { One: false } && b.Type is Ty.View { One: false }) && cmp is Cmp.Eq or Cmp.Ne && where != Where.Shader) {
            return SameViews(cmp == Cmp.Eq, a, b, s);
        }
        if (a.Type is Ty.Plain { IsWhole: true, Type.IsVector: false } && b.Type is Ty.Plain { IsWhole: true, Type.IsVector: false } && where != Where.Shader
            && (PastWide(a) || PastWide(b) || a.Type != b.Type && Meeting(a, b) is null)) {
            // Beyond 128 bits, or when no single 128-bit type holds both operands, compare as exact integer formulas.
            var (p, q) = (Formula.Of(a), Formula.Of(b));
            var step = p.With(q);
            if (!p.IsComparable || !q.IsComparable) {
                return Bad("R001", s.Span, new($"Cannot compare values whose combined range exceeds {Formula.ComparedBits} bits") {
                    Help = "Narrow the operands or split the comparison into smaller steps.",
                }, Stand(s.Span, "false"));
            }
            if (a is Literal && b is Literal) {
                return CompareNumbers(p.In(step).Low, q.In(step).Low);
            }
            // Lowering compares formulas when either side has one; attach formulas to both stored values.
            if (a.Exact is null && b.Exact is null) {
                a = new Retyped(a.Type, a) { Range = a.Range, Exact = p };
            }
            return new Comparison(cmp, a, b);
        }
        if (a.Type is Ty.Plain { IsWhole: true } && b.Type is Ty.Plain { IsWhole: true } && a.Type != b.Type) {
            if (Meeting(a, b) is not { } both) {
                return Bad("R001", s.Span, new("Cannot compare values whose combined range exceeds 128 bits") {
                    Note = $"Combined range is `{BigInteger.Min(a.Range.Low, b.Range.Low)}..={BigInteger.Max(a.Range.High, b.Range.High)}`.",
                    Help = "Narrow the operands so one integer type holds both ranges.",
                }, Stand(s.Span, "false"));
            }
            if (both != a.Type && both != b.Type) {
                Outside(s.Span, "comparisons that require a wider integer type", Stand(s.Span, "false"));
            }
            (a, b) = (In(a, both), In(b, both));
        }
        var (one, other) = (IsStored(a), IsStored(b));
        (a, b) = Numbered(a, b, l.Span, r.Span);
        if (a.Type.IsUnknown || b.Type.IsUnknown) return UnknownValue;
        if (a.Type != b.Type) {
            return Mismatch(a.Type, b.Type, l, r);
        }
        if (a.Type is Ty.Enum e) {
            if (((a as Sampled)?.Place ?? (b as Sampled)?.Place)?.Type is Ty.Enum { Holds: true } whole) {
                // A variant tag alone cannot distinguish two values with different payloads.
                var name = (a as Literal ?? b as Literal) is { } said ? whole.Values.First(v => v.Number == said.Range.Low) : null;
                if (name is not { Of: null }) {
                    return Bad("T039", s.Span, name is null ? new($"Cannot compare payload enum `{whole}` directly here") {
                            Help = "Use `match` to inspect the variant and its payload.",
                        }
                        : new($"Variant `.{name.Name}` carries a `{name.Of}` payload and cannot be compared directly here") {
                            Help = "Use `match` to inspect the variant and its payload.",
                        }, Stand(s.Span, "false"));
                }
            }
            if (cmp is not (Cmp.Eq or Cmp.Ne)) {
                return Bad("T007", s.Operator!.Value.Span, new($"Enum `{e}` has no ordering") {
                    Help = (e.Numbered || e.Set) && !e.Holds ? $"Compare with `==` or `!=`, or convert with `{e.Whole}(...)`." : "Compare variants with `==` or `!=`, or use `match`.",
                }, Stand(s.Operator!.Value.Span, "=="));
            }
            return !showing && !e.Holds && a is Literal x1 && b is Literal y1 ? Constant(Ty.Bool, x1.Lanes[0] == y1.Lanes[0] == (cmp == Cmp.Eq) ? 1 : 0) : new Comparison(cmp, a, b);
        }
        if (a.Type is Ty.Open open) {
            return cmp is Cmp.Eq or Cmp.Ne ? new Comparison(cmp, a, b) : Unsaid(open, s.Operator!.Value.Span, $"Values of `{open}` have no order here", s.Span);
        }
        if (a.Type is Ty.Record { HoldsView: false } record && cmp is Cmp.Eq or Cmp.Ne) {
            // Two structs are equal if every member is, a vector's lanes and a struct's members included.
            var equal = Once(a, x => Once(b, y => Members(record, x, y)));
            return cmp == Cmp.Eq || equal.Type.IsUnknown ? equal : new Apply(Ty.Bool, UnaryOp.Not, equal);
        }
        if (a.Type.Pir is not { IsVector: false } t) {
            return Bad("T007", s.Span, a.Type is Ty.View ? new($"Cannot compare views of type `{a.Type}` directly") {
                    Note = "Views can only be compared whole when both have the same fixed length.",
                    Help = "Compare their lengths and then their elements.",
                }
                : new($"Cannot compare `{a.Type}` values directly") {
                    Help = a.Type.Pir is { IsVector: true } ? "Use `all(...)` if the comparison must hold in every lane, or `any(...)` if one lane is enough. Only `==` and `!=` compare whole vectors." : "Compare individual members.",
                }, a.Type.Pir is null ? Stand(s.Span, "false") : Stand(s.Span, $"all({s.Text})"));
        }
        if (t.Kind is Kind.Bool or Kind.Ptr && cmp is not (Cmp.Eq or Cmp.Ne)) {
            return Bad("T007", s.Operator!.Value.Span, new($"Type `{a.Type}` has no ordering") {
                Help = "Compare with `==` or `!=`.",
            }, Stand(s.Operator!.Value.Span, "=="));
        }
        if (t.Kind == Kind.Ptr) {
            (a, b) = (new Cast(Ty.U64, ConvertOp.Convert, a), new Cast(Ty.U64, ConvertOp.Convert, b));
        }
        if (t.IsFixed) {
            // A constant beside a stored value rounds to that type's step; beside an exact formula it stays exact.
            if (one && b is Literal) b = Stored(b);
            if (other && a is Literal) a = Stored(a);
            if (LongNumber(a, b) is { } error) return error;
            var (x1, y1) = (Formula.Of(a), Formula.Of(b));
            if (cmp is Cmp.Eq or Cmp.Ne) {
                var scale = Formats.Fixed.Scale(t.Kind);
                var why = $"the other value is stored and this formula is not proved to land on a `{t}` step";
                if (x1.Op == Form.Read && y1.BetweenSteps(scale)) return NamePart(r.Span, Own(r) ?? b.Type, why, "R017");
                if (y1.Op == Form.Read && x1.BetweenSteps(scale)) return NamePart(l.Span, Own(l) ?? a.Type, why, "R017");
                if (Misses(x1, y1)) return Never(l, r);
                if (Misses(y1, x1)) return Never(r, l);
            }
            var step = x1.With(y1);
            if (x1.In(step).Width > Formula.MostBits || y1.In(step).Width > Formula.MostBits)
                return NamePart(a.Exact is null ? r.Span : l.Span, a.Type, "this comparison");
            if (where == Where.Constant && a is Literal && b is Literal)
                return CompareNumbers(x1.In(step).Low, y1.In(step).Low);
            if (a.Exact is not null || b.Exact is not null) return new Comparison(cmp, a, b);
        }
        if (!showing && a is Literal x && b is Literal y && !t.IsFloat) {
            return CompareNumbers(x.Numbers.First(), y.Numbers.First());
        }
        return new Comparison(cmp, a, b);

        Expr Members(Ty.Record of, Expr x, Expr y) {
            Expr? all = null;
            var leaf = 0;
            foreach (var m in of.Members) {
                var count = m.Type.Leaves.Count();
                for (var lane = m.Type.Pir is { IsVector: true } v ? v.Lanes - 1 : -1; ; lane--) {
                    var type = lane < 0 ? m.Type : ((Ty.Plain)m.Type).Lane;
                    var one = Compared(Cmp.Eq, Part(x, type, leaf, count, lane), Part(y, type, leaf, count, lane), l, r, s);
                    if (one.Type.IsUnknown) return one;
                    all = all is null ? one : new Logic(true, all, one);
                    if (lane <= 0) break;
                }
                leaf += count;
            }
            return all ?? Constant(Ty.Bool, 1);
        }

        // A fixed-point value that no formula describes: a name, a member, an element, a lane, a call's result, a conversion.
        static bool IsStored(Expr e) => e is not Literal && e.Exact is null && e.Type.Pir is { IsFixed: true };

        // Whether a formula, all of whose values are whole counts of its unit, can never give this constant.
        static bool Misses(Formula formula, Formula constant) => constant.Constant && !constant.Zero && !formula.Constant
            && !(constant.Unit.N * formula.Unit.D % (constant.Unit.D * formula.Unit.N)).IsZero;

        Expr Never(Syntax formula, Syntax constant) {
            var type = Own(formula) ?? a.Type;
            var name = Fresh("part");
            var text = Text(formula.Span).ReplaceLineEndings(" ");
            return Bad("R017", s.Span, new($"{Quoted(text, "This formula")} is exact and never equals `{constant.Text}`") {
                Note = $"`{constant.Text}` lies between two values that the formula can have.",
                Help = $"To compare what would be stored, bind `let {name}: {type} = {text}` and compare `{name}`. Or compare within a tolerance using `abs(...)`.",
            }, statementStart is { } at && at <= formula.Span.Start && where != Where.Constant ? [StandAt(at, $"let {name}: {type} = {text}\n  "), Stand(formula.Span, name)] : [Stand(s.Span, "false")]);
        }

        Expr CompareNumbers(BigInteger p, BigInteger q) =>
            Constant(Ty.Bool, cmp switch { Cmp.Eq => p == q, Cmp.Ne => p != q, Cmp.Lt => p < q, Cmp.Le => p <= q, Cmp.Gt => p > q, Cmp.Ge => p >= q } ? 1 : 0);
    }

    static string Wrap(Syntax s) => s.Kind is SyntaxKind.Binary or SyntaxKind.Unary or SyntaxKind.Conditional ? $"({s.Text})" : s.Text;

    /// <summary>Reports a mismatch, preferring a conversion of the non-enum or lower-ranked operand.</summary>
    Expr Mismatch(Ty a, Ty b, Syntax l, Syntax r) {
        // Single-character string literal beside an integer indicates a character literal in double quotes.
        foreach (var (text, other) in new[] { (l, b), (r, a) }) {
            if (text.Kind == SyntaxKind.Text && text.Tree.ValueAt(text.First) is [<= '\x7F'] && other is Ty.Plain { IsWhole: true, Type.IsVector: false }) {
                var letter = $"'{text.Text[1..^1] switch { "'" => "\\'", "\\\"" => "\"", var inside => inside }}'";
                return Bad("T001", text.Span, new($"Expected a number, but `{text.Text}` is a string literal") {
                    Help = $"Use a character literal in single quotes: `{letter}`.",
                }, Replace(text.Span, letter));
            }
        }
        // Convert a raw number to an enum variant name rather than casting the enum away.
        if (a is Ty.Enum || b is Ty.Enum ? a is not Ty.Enum : Narrower(a, b)) {
            return Bad(a.Pir?.Kind == Kind.Fixed32 ? "T005" : "T001", l.Span, Mismatched(a, l.Text, b, r.Text), Convert(l.Span, a, b, l.Text));
        }
        return Bad(b.Pir?.Kind == Kind.Fixed32 ? "T005" : "T001", r.Span, Mismatched(b, r.Text, a, l.Text), Convert(r.Span, b, a, r.Text));
    }

    /// <summary>Names the operand of each type and the conversions that make an integer operand match.</summary>
    static Message Mismatched(Ty a, string first, Ty b, string second) {
        var message = new Message($"Mismatched operand types: `{a}` and `{b}`");
        if (Quoted(first, "") is not { Length: > 0 } x || Quoted(second, "") is not { Length: > 0 } y) {
            return message;
        }
        string[] ways = [.. new[] { (From: a, To: b, Of: first), (From: b, To: a, Of: second) }
            .Where(w => w.From is Ty.Plain { IsWhole: true, Type.IsVector: false } && w.To is Ty.Plain { Type.IsNumeric: true, Type.IsVector: false })
            .Select(w => $"`{w.To.Pir!.Element.Kind.Name}({(w.Of is ['(', .., ')'] && w.Of.Count(c => c == '(') == 1 ? w.Of[1..^1] : w.Of)})`")];
        return message with { Note = $"{x} is `{a}` and {y} is `{b}`.", Help = ways.Length == 0 ? null : $"Convert one operand, as in {string.Join(" or ", ways)}." };
    }

    static bool Narrower(Ty a, Ty b) {
        static int Rank(Ty t) => t.Pir is not { } p ? 0 : p.Kind switch {
            Kind.Bool => 1, Kind.U8 => 2, Kind.I8 => 3, Kind.U16 => 4, Kind.I16 => 5, Kind.U32 => 6, Kind.I32 => 7, Kind.U64 => 8, Kind.I64 => 9, Kind.U128 => 10, Kind.I128 => 11, Kind.U256 => 12, Kind.I256 => 13, Kind.Fixed32 => 14, Kind.Unit64 => 15, Kind.Fixed64 => 16, Kind.Float32 => 17, Kind.Snorm16 or Kind.Float16 or Kind.Open or Kind.Ptr => 18,
        };
        return Rank(a) < Rank(b);
    }

    /// <summary>Builds a conversion edit (or a loop-counter annotation edit when applicable).</summary>
    Edit Cured(Span span, Ty from, Ty to, ref Message message) {
        var name = Text(span);
        if (Find(name) is { } v && counters.TryGetValue(v, out var at) && to.Scalar is { IsInt: true } && v.Type.Pir is { } has && has != to.Pir) {
            message = message with { Help = $"Give the loop counter a type with `for {name}: {((Ty.Plain)to).Bare} in ...`." };
            return StandAt(at, $": {((Ty.Plain)to).Bare}");
        }
        return Convert(span, from, to, name);
    }

    /// <summary>Maps loop counter variables inferred from untyped literals to their annotation insertion offsets.</summary>
    readonly Dictionary<Variable, int> counters = [];

    static Edit Convert(Span span, Ty from, Ty to, string text) => Named(to, text) is { } name
        ? Stand(span, name) : Stand(span, ConvertText(from, to, text));

    /// <summary>Returns the enum variant name matching a numeric literal, or null if none matches.</summary>
    static string? Named(Ty to, string text) {
        if (to is not Ty.Enum e) {
            return null;
        }
        var hex = text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        return BigInteger.TryParse(hex ? "0" + text[2..] : text, hex ? NumberStyles.HexNumber : NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n) && e.Values.Any(v => v.Number == n) ? e.Spelled(n) : null;
    }

    /// <summary>Formats a possible conversion or a placeholder value of the target type.</summary>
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
            return $"&{r.Target}({text})";  // Pointers must be given an explicit struct type.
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
        if (a.Type == Ty.Ptr && op is Arith.Add or Arith.Sub && b.Type.Scalar is { IsInt: true }) {
            Node(all, "it computes an address");
            return new Advance(a, op == Arith.Add ? b : Back(b));
        }
        if ((a.Type as Ty.Enum ?? b.Type as Ty.Enum) is { Set: true } set && op is Arith.And or Arith.Or or Arith.Xor) {
            foreach (var (e, span) in new[] { (a, left), (b, right) }) {
                if (e.Type != set) {
                    return Bad("T001", span, new($"Operand expects flag set `{set}`, but found `{e.Type}`"), Convert(span, e.Type, set, Text(span)));
                }
            }
            return a is Literal x && b is Literal y ? Bits(set, op switch {
                Arith.And => x.Lanes[0] & y.Lanes[0], Arith.Or => x.Lanes[0] | y.Lanes[0], Arith.Xor => x.Lanes[0] ^ y.Lanes[0],
                Arith.Add or Arith.Sub or Arith.Mul or Arith.Div or Arith.Rem or Arith.Min or Arith.Max or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr
                    => throw new UnreachableException($"`{op}` reached a flag set"),
            }) : new Operate(set, op, Mode.Proved, a, b);
        }
        foreach (var (e, span) in new[] { (a, left), (b, right) }) {
            if (e.Type.Pir is not { IsNumeric: true } p) {
                if (e.Type is Ty.Enum named) {
                    return Bad("T006", span, new($"Arithmetic operator expects a number, but found `{named}`") {
                        Help = named.Set && op == Arith.Add ? "Use `|` to combine flags in a flag set." : null,
                    },
                        named.Set && op == Arith.Add && a.Type == b.Type ? Replace(new Span(left.End, right.Start), " | ") : Convert(span, named, named.Number, Text(span)));
                }
                var word = e.Type == Ty.Bool && op is Arith.And or Arith.Or ? op == Arith.And ? "and" : "or" : null;
                return Bad("T006", span, new($"Operator expects a numeric operand, but found `{e.Type}`") {
                    Help = word is null ? null : $"Use `{word}` for boolean values.",
                },
                    word is null ? Convert(span, e.Type, Ty.I32, Text(span)) : Replace(all, $"{Text(left)} {word} {Text(right)}"));
            }
            if (p.Kind == Kind.Fixed32 && op is Arith.Add or Arith.Sub or Arith.Mul or Arith.Div) {
                return Bad("T005", span, new("`fixed32` does not support `+`, `-`, `*` or `/` directly") {
                    Help = chosen is { Name.Length: > 0 } parameter ? $"Use `{parameter.Name}` for both operands if they should share the generic type." : "Widen `fixed32` operands with `fixed64(...)` and use a compatible result type.",
                }, Stand(span, $"fixed64({Text(span)})"));
            }
        }
        if (asItIs && a.Type is Ty.Plain { IsWhole: true } && b.Type is Ty.Plain { IsWhole: true }) {
            if (PastWide(a) || PastWide(b) || Meeting(a, b) is not { } both) {
                return Widened(op, a, b, all) ?? TooWide(a, b, Range.Arith(op, a.Range, b.Range), all);
            }
            (a, b) = (In(a, both), In(b, both));
        } else if (op is Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr) {
            // A shift's count may be of any whole type.
            if (!choosing && a.Type is Ty.Plain { IsWhole: true, Type: { IsVector: false } x } && b.Type is Ty.Plain { IsWhole: true, Type.IsVector: false } && b.Range.Within(Range.Of(x))) b = In(b, a.Type.Bare);
        } else {
            (a, b) = Common(a, b);
        }
        if (op is Arith.Add or Arith.Sub or Arith.Mul or Arith.Div) {
            (a, b) = Numbered(a, b, left, right, want, asItIs);
            if (a.Type.IsUnknown || b.Type.IsUnknown) return UnknownValue;
        }
        var (ta, tb) = (a.Type.Pir!, b.Type.Pir!);
        if ((ta.Element != tb.Element && !(op == Arith.Mul && Types.Mixed(ta, tb))) || (ta.IsVector && tb.IsVector && ta.Lanes != tb.Lanes)) {
            var other = ta.Element != tb.Element ? (A: new Ty.Plain(tb.Element with { Lanes = ta.Lanes }), B: new Ty.Plain(ta.Element with { Lanes = tb.Lanes })) : (A: b.Type, B: a.Type);
            return Narrower(a.Type, b.Type)
                ? Bad("T001", left, Mismatched(a.Type, Text(left), b.Type, Text(right)), Convert(left, a.Type, other.A, Text(left)))
                : Bad("T001", right, Mismatched(b.Type, Text(right), a.Type, Text(left)), Convert(right, b.Type, other.B, Text(right)));
        }
        var type = new Ty.Plain(Types.Broadcast(ta, tb));
        var t = type.Type.Element;
        if (op is Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rem && !t.IsInt) {
            return Bad("T006", all, new($"Operator `{Text(new Span(left.End, right.Start)).Trim()}` expects integers, but found `{type}`") {
                Help = op == Arith.Rem && t.Kind == Kind.Fixed64 && !type.Type.IsVector ? "Compute the remainder with `a - b * fixed64(floor(a / b))`." : "Use integer operands for this operator.",
            }, op == Arith.Rem && t.Kind == Kind.Fixed64 && !type.Type.IsVector
                ? Stand(all, $"({Text(left)} - ({Text(right)}) * fixed64(floor(({Text(left)}) / ({Text(right)}))))") : Stand(all, Text(left)));
        }
        if (t.IsFloat) {
            return new Operate(type, op, Mode.Proved, a, b);
        }
        if (op is Arith.Div or Arith.Rem && !b.Range.ExcludesZero) {
            // A condition narrows a variable, not a re-evaluated expression (under `else`, temporaries already have names).
            var named = b is Read && Text(right).All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '.');
            return Bad("R002", right, new(b.Range.Low.IsZero && b.Range.High.IsZero ? "Divisor is zero" : $"Cannot prove that divisor {Quoted(Text(right), "here")} is nonzero") {
                Help = b.Range.Low.IsZero && b.Range.High.IsZero || where == Where.Constant ? "Use a nonzero divisor." : tb.IsVector ? "Use a divisor with a range that excludes zero in every lane." : named ? $"Check `{Text(right)} != 0` before dividing, and handle zero separately." : "Bind the divisor to a name and check that name against zero before dividing.",
            },
                tb.IsVector ? Stand(right, Nonzero(tb)) : named ? Stand(right, $"(if {Text(right)} == 0 then 1 else {Text(right)})") : Stand(right, $"max({Text(right)}, 1)"));
        }
        return t.IsFixed ? LongNumber(a, b) ?? FixedArithmetic(op, type, a, b, left, right)
            : IntegerArithmetic(op, type, a, b, left, right, all, mode, asItIs);
    }

    /// <summary>The step of an address that goes back by <paramref name="by"/> bytes. Addresses go around at 64 bits, so that one of any size is what its number wraps to.</summary>
    static Expr Back(Expr by) => new Range(-by.Range.High, -by.Range.Low) is var back && !back.Join(by.Range).Within(Range.Of(PType.Of(Kind.I64)))
        ? new Operate(Ty.U64, Arith.Sub, Mode.Wrap, Constant(Ty.U64, 0), In(by, Ty.U64)) { Range = Range.Of(PType.Of(Kind.U64)) }
        : by is Literal ? Constant(Ty.I64, back.Low) : new Apply(Ty.I64, UnaryOp.Neg, In(by, Ty.I64)) { Range = back };

    Expr TooWide(Expr a, Expr b, Range exact, Span all) {
        var most = widePlace || a.Type.Pir!.IsWide || b.Type.Pir!.IsWide ? Range.MostWidth : 128;
        // Every type of 256 bits is written by the author.
        var larger = most == Range.MostWidth ? null : new[] { Ty.U256, Ty.I256 }.FirstOrDefault(t => exact.Join(a.Range).Join(b.Range).Within(Range.Of(t.Pir!)));
        return Bad("R001", all, new($"Cannot fit the operand and result ranges in one {most}-bit integer type") {
            Note = $"The inferred result range is `{exact.Low}..={exact.High}` (operands span `{BigInteger.Min(a.Range.Low, b.Range.Low)}..={BigInteger.Max(a.Range.High, b.Range.High)}`).",
            Help = larger is null ? "Narrow the operands or split the calculation into smaller steps." : $"Give the result 256 bits, as in `let n: {larger} = {Text(all)}`, or narrow the operands.",
        }, Stand(all, "0"));
    }

    static string Nonzero(PType t) => "(" + string.Join(", ", Enumerable.Repeat("1", t.Lanes)) + ")";

    Expr IntegerArithmetic(Arith op, Ty.Plain type, Expr a, Expr b, Span left, Span right, Span all, Mode mode, bool asItIs = false) {
        var t = type.Type.Element;
        var full = Range.Of(t);
        // An exact-width right shift past the operand width widens to an integer type wide enough for the shift count.
        if (op == Arith.Shr && asItIs && !type.Type.IsVector && b.Range.Low >= 0 && b.Range.High < 127
            && b.Range.High >= Int.Width(Range.IntOf(t)) && Wholes.Select(k => PType.Of(k)).FirstOrDefault(w => w.IsSigned == t.IsSigned && w.Width > b.Range.High) is { } shifted) {
            var wide = new Ty.Plain(shifted);
            return IntegerArithmetic(op, wide, In(a, wide), In(b, wide), left, right, all, mode, asItIs);
        }
        if (op is Arith.Shl or Arith.Shr && !b.Range.Within(new Range(0, Int.Width(Range.IntOf(t)) - 1))) {
            var most = Int.Width(Range.IntOf(t)) - 1;
            return Bad("R004", right, new(b.Range.High < 0 || b.Range.Low > most ? $"Shift count is outside `0..={most}`" : $"Cannot prove that shift count {Quoted(Text(right), "here")} is in `0..={most}`") {
                Note = $"The inferred shift count is {Bounds.Show(b.Type.Pir!.Kind, b.Range.Low, b.Range.High)}.",
                Help = $"Use a count in range, or mask it with `& {most}` if wrapping is intended.",
            }, Stand(right, $"({Text(right)} & {most})"));
        }
        if (lanesLater && mode == Mode.Proved && op is Arith.Add or Arith.Sub or Arith.Mul && Range.Arith(op, a.Range, b.Range) is var later && !later.Within(full)) {
            return new Operate(type, op, Mode.Proved, a, b) { Range = later };
        }
        // Defer signed MIN / -1 and MIN % -1 overflow inside lane reductions; they are rebuilt lane by lane at exact width.
        if (lanesLater && mode == Mode.Proved && op is Arith.Div or Arith.Rem && t.IsSigned && a.Range.Low == full.Low && b.Range.Low <= -1 && b.Range.High >= -1) {
            return new Operate(type, op, Mode.Proved, a, b) { Range = Range.Arith(op, a.Range, b.Range).Join(op == Arith.Div ? Range.Exactly(-full.Low) : Range.Exactly(0)) };
        }
        asItIs &= !wrapping && !type.Type.IsVector && mode == Mode.Proved;
        var flips = op is Arith.Div or Arith.Rem && t.IsSigned && a.Range.Low == full.Low && b.Range.Low <= -1 && b.Range.High >= -1;
        if (flips && !(asItIs && Wider(true, Room(t), a.Range, b.Range, Range.Exactly(-full.Low)) is not null)) {
            return Bad("R003", left, new(a.Range.High == full.Low && b.Range.Low == -1 && b.Range.High == -1 ? $"Signed division overflows `{t}`" : $"Cannot rule out signed division overflow for `{t}`") {
                Note = $"Dividing `{full.Low}` by `-1` exceeds the maximum `{t}` value `{full.High}`.",
                Help = $"Exclude `{full.Low}` as the dividend or `-1` as the divisor.",
            }, Stand(left, $"max({Text(left)}, {full.Low + 1})"));
        }
        var exact = Range.Arith(op, a.Range, b.Range);
        if (op == Arith.Mul && exact.Low < 0 && a == b && Steady(a)) exact = exact with { Low = 0 };
        // `low + (high - low) / k` (k >= 1) with `low <= high` stays within `[low, high]` (for example, binary-search midpoints).
        if (op is Arith.Add or Arith.Div or Arith.Shr && !type.Type.IsVector && Middle(new Operate(type, op, Mode.Proved, a, b) { Range = exact }) is var (from, to, less)) {
            exact = exact.Meet(new(from.Range.Low, to.Range.High - less));
        }
        if (op == Arith.Sub) exact = exact.Meet(Apart(a, b));
        if (op is Arith.Add or Arith.Sub or Arith.Mul && !type.Type.IsVector && Terms(new Operate(type, op, Mode.Proved, a, b)) is ({ Length: > 0 } names, var plus) && Sum.Of(names) is var sum
            && (flow.KnowsSums || sum.Names.Count < names.Length)) {
            var said = flow.Total(sum);
            exact = exact.Meet(new(said.Low + plus, said.High + plus));
        }
        if (op == Arith.Sub && !t.IsSigned && !type.Type.IsVector) {
            if (exact is { Low.Sign: < 0, High.Sign: >= 0 } && Proves(b, 0, a)) exact = exact with { Low = 0 };
            if (exact is { Low.Sign: 0, High.Sign: > 0 } && Proves(b, 1, a)) exact = exact with { Low = 1 };
        }
        if (asItIs && (flips || !exact.Within(full))) {
            if (Wider(t.IsSigned, Room(t), a.Range, b.Range, flips ? exact.Join(Range.Exactly(-full.Low)) : exact) is not { } wide) {
                return Widened(op, a, b, all) ?? TooWide(a, b, exact, all);
            }
            var (p, q) = (In(a, wide), In(b, wide));
            var made = p is Literal && q is Literal ? IntegerArithmetic(op, (Ty.Plain)wide, p, q, left, right, all, mode) : new Operate(wide, op, Mode.Proved, p, q) { Range = exact };
            return exact.Within(full) ? In(made, type) : made;
        }
        var checkedOp = op is Arith.Add or Arith.Sub or Arith.Mul;
        if (checkedOp && mode == Mode.Proved) {
            mode = wrapping ? Mode.Wrap : Mode.Proved;
            if (mode == Mode.Proved && !exact.Within(full)) {
                var word = op switch {
                    Arith.Add => "sum", Arith.Sub => "difference", Arith.Mul => "product",
                    Arith.Div or Arith.Rem or Arith.Min or Arith.Max or Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr or Arith.Rotl or Arith.Rotr
                        => throw new UnreachableException($"`{op}` is not a checked operation"),
                };
                var (kind, vector) = (t.Element.Kind, type.Type.IsVector);
                // Before an `else` only the whole value may fail. Offer as code only what compiles: the part under a typed `let` of its own with an `else`,
                // or `sat` or `wrap` in its place. A part in a wider type would clash with its neighbours.
                var inside = failing is not null && !vector && where != Where.Shader;
                // Stopping at 0 suits countdown timers; past the upper end only the author knows the intent.
                if (op == Arith.Sub && !t.IsSigned && exact.High <= full.High) {
                    return Bad("R001", all, new(exact.High < 0 ? $"Difference is negative and cannot fit `{t}`" : $"Cannot prove that {Quoted(Text(all), "this difference")} is nonnegative") {
                        Note = $"The inferred difference is {Bounds.Show(kind, exact.Low, exact.High)}. `{t}` starts at `0`.",
                        Help = where == Where.Shader ? "Guard the subtraction or use `wrap(...)` if wrapping is intended." : vector || exact.High < 0 || where == Where.Constant ? $"Change the operands or use `{As("sat")}` to stop at `0`." : $"{Signed()}Use `{As("sat")}` to stop at `0`, or guard the subtraction. {Guard(Text(left), ">=", Text(right), a, b)}",
                    }, Stand(all, $"sat({Text(all)})"));
                    // `sat` and a guard both give up the negative results, which may be what the author wants.
                    string Signed() => Widened(true) is { } exactly ? $"If it may be negative, write `{exactly}`. " : "";
                }
                return Bad("R001", all, new(exact.Low > full.High || exact.High < full.Low ? $"The {word} is outside the range of `{t}`" : $"Cannot prove that {Quoted(Text(all), $"this {word}")} fits `{t}`") {
                    Note = $"The inferred {word} is {Bounds.Show(kind, exact.Low, exact.High)}, and `{t}` holds `{full.Low}..={full.High}`.",
                    Help = where == Where.Shader ? "Narrow the operands or use `wrap(...)` if wrapping is intended."
                        : t.IsFixed || Quoted(Text(all), "") is "" ? "Narrow the operands or choose how to handle overflow with `sat(...)` or `wrap(...)`."
                        : inside ? $"Before `else`, only the outer expression may overflow its type. Bind the {word} with its own `else`: `let {word}: {t} = {Text(all)} else {{ ... }}`, use `sat({Text(all)})` or `wrap({Text(all)})`, or compute in a wider type."
                        : $"{(Widened(t.IsSigned) is { } exactly ? $"For the exact {word}, write `{exactly}`. " : "")}Use `{As("wrap")}` to wrap, `{As("sat")}` to saturate at {(exact.Low >= full.Low ? $"`{full.High}`" : "the type limits")}, or narrow the operands.",
                }, Stand(all, $"wrap({Text(all)})"));
            }
            string As(string function) => InFull(all, sum => $"{function}({sum})");
            // The same line with operands of a type that holds both and the result. A bare number takes the other one's type.
            string? Widened(bool signed) {
                // What `a += b` assigns to has the type `t`, so a wider sum does not go in.
                if (where == Where.Constant || type.Type.IsVector || !t.IsInt || summing && compound is { Compound: { } added } && added.Span == all || (signed ? new[] { Ty.I32, Ty.I64 } : [Ty.U64]).FirstOrDefault(w => new[] { a.Range, b.Range, exact }.All(r => r.Within(Range.Of(w.Pir!)))) is not { } wide) {
                    return null;
                }
                string? One(Span of) => Text(of) is var text && text.All(char.IsAsciiDigit) ? text : System.Text.RegularExpressions.Regex.IsMatch(text, @"^[\w.]+(\[\w+\])?$") ? $"{wide}({text})" : null;
                // Lanes and folded steps pass one span for both sides; then there are no two operands to write.
                return left.End <= right.Start && One(left) is { } x && One(right) is { } y ? $"{x} {(op == Arith.Add ? "+" : op == Arith.Sub ? "-" : "*")} {y}" : null;
            }
        }
        if (exact.Within(full)) {
            mode = Mode.Proved;  // Proved in range, so no wrap or saturate needed.
        } else if (op == Arith.Shl) {
            mode = Mode.Wrap;  // A left shift keeps the low bits (spec/arithmetic.md §3), so only a fitting result claims a proof.
        }
        var range = exact.Within(full) ? exact : mode == Mode.Sat ? exact.Saturate(full) : full;
        if (a is Literal x && b is Literal y) {
            var it = Range.IntOf(t);
            var form = mode switch { Mode.Proved => "", Mode.Wrap => ".wrap", Mode.Sat => ".sat" };
            var (ps, qs) = (x.Numbers.ToList(), y.Numbers.ToList());
            var values = Enumerable.Range(0, type.Type.Lanes).Select(i => {
                var (p, q) = (ps[ps.Count == 1 ? 0 : i], qs[qs.Count == 1 ? 0 : i]);
                return op switch {
                    Arith.Add => Int.Arith(it, "add" + form, p, q), Arith.Sub => Int.Arith(it, "sub" + form, p, q), Arith.Mul => Int.Arith(it, "mul" + form, p, q),
                    Arith.Div => Int.Div(it, p, q), Arith.Rem => Int.Rem(it, p, q), Arith.And => p & q, Arith.Or => p | q, Arith.Xor => p ^ q,
                    Arith.Shl => Int.Shl(it, p, (int)q), Arith.Shr => Int.Shr(it, p, (int)q),
                    Arith.Min or Arith.Max or Arith.Rotl or Arith.Rotr => throw new UnreachableException($"`{op}` has no operator to fold"),
                };
            }).ToList();
            var one = new Ty.Plain(t);
            return values.Count == 1 ? Constant(type, values[0]) : Vector(type, [.. values.Select(v => (Expr)Constant(one, v))]);
        }
        if (op == Arith.Div && t.IsSigned && b.Range.Low <= 0 && b.Range.High >= -1) {
            Outside(all, "signed division when the divisor range includes `-1` and `0`", Stand(right, $"max({Text(right)}, 1)"));
        }
        if (op == Arith.Rem && t.IsSigned && !(a.Range.Low >= 0 && b.Range.Low > 0)) {
            // GPUs disagree on signed remainder for negative operands, but agree on integer division.
            var same = $"wrap({Text(left)} - {Text(left)} / {Text(right)} * {Text(right)})";
            Outside(all, "integer remainder with possibly negative operands", a is Read or Literal && b is Read or Literal ? Replace(all, same) : Stand(all, same));
        }
        return new Operate(type, op, checkedOp || op == Arith.Shl ? mode : Mode.Proved, a, b) { Range = range };
    }

    Expr Conditional(Syntax s, Ty? want) {
        if (s.Nodes.Count < 3) {
            return UnknownValue;
        }
        var low = arms;
        arms = null;
        var condition = Unwrapped(() => Fit(s.Nodes[0], Ty.Bool));
        Doubt(s.Nodes[0]);
        List<Statement>? ifTrue = ahead is null ? null : [], ifFalse = ahead is null ? null : [];
        Expr Arm(Syntax arm, bool truth, Ty? type) {
            var saved = flow;
            flow = flow.Clone();
            Narrow(condition, truth);
            var value = Behind(() => SampleValue(low is null ? Bind(arm, type) : Low(arm, low), arm.Span), truth ? ifTrue : ifFalse);
            flow = saved.Past(flow);
            return value;
        }
        var (l, r) = (s.Nodes[1], s.Nodes[2]);
        var (left, right) = (Flexible(l), Flexible(r));
        want = Shared(want, s);
        if (left && right) want ??= Alone(l, r);
        Expr a, b;
        // Where the `if` is exact, a bare whole arm keeps its own value and meets the other below, as an operand of `min` does.
        var meets = asItIs.ContainsKey(s);
        if ((left || l.Kind == SyntaxKind.Text) && !right && r.Kind != SyntaxKind.Text) {
            b = Arm(r, false, want);
            a = Arm(l, true, b.Type.IsUnknown ? want ?? b.Type : Own(l, b.Type));
        } else {
            a = Arm(l, true, want);
            b = Arm(r, false, (right || r.Kind == SyntaxKind.Text) && !(a.Type.IsUnknown && want is not null) ? Own(r, a.Type) : want);
        }
        // Where the `if` is exact, a bare whole arm that the other's type cannot hold keeps its own value, and they meet below as `min`'s do.
        Ty? Own(Syntax bare, Ty t) => meets && t.Pir is { IsInt: true } it && (bare.Kind != SyntaxKind.Text) && !Divided(bare)
            && Quietly(bare, null) is { Type.IsUnknown: false } alone && !alone.Range.Within(Range.Of(it.Element)) ? null : Beside(bare, t);
        // A decimal arm beside an integer can take its type from a fixed-point result.
        Ty Beside(Syntax bare, Ty t) => t.Pir is { IsInt: true } && Divided(bare) ? InFloats ? Ty.Float32 : want?.Pir is { IsFixed: true } ? want : Ty.Fixed64 : t;
        if (condition.Type.IsUnknown || a.Type.IsUnknown || b.Type.IsUnknown) {
            return UnknownValue;
        }
        WidenEach(l, r, a, b);
        (a, b) = Met(s, l, r, a, b);
        (a, b) = Common(a, b);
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
        return Either(a.Type.Pir is null ? chosen : chosen with { Range = a.Range.Join(b.Range) });
    }

    /// <summary>
    /// Checks <c>a else b</c>: the value is <c>b</c> where <c>a</c> is <c>none</c>, or where a check inside it fails that a block after <c>else</c> would guard.
    /// Of <c>a else b else c</c> each is evaluated only where those before it gave no value.
    /// </summary>
    /// <param name="place">Whether the value goes into a place of type <paramref name="want"/>. Then <c>b</c> is also taken where <c>a</c> does not fit it.</param>
    Expr Instead(Syntax s, Ty? want, bool place = false) => s.Nodes.Count < 2 ? UnknownValue : Rather(s, Alternatives(s), 0, want, place);

    Expr Rather(Syntax s, List<Syntax> all, int at, Ty? want, bool place) {
        var l = all[at];
        var missing = new Break();
        bool Misses(Statement x) => x is Branch { Else: [var only] } && ReferenceEquals(only, missing);
        var (outer, saved, exact) = ((ahead, failing, fallback, asked), flow, lanesLater);
        var shader = where == Where.Shader;
        List<Statement> steps = [];
        if (!shader) {
            flow = saved.Clone();
            (ahead, failing, fallback) = (steps, new Statement[] { missing }, null);
        }
        var alone = false;
        Expr value;
        if (!shader && CarriesExact(Ungroup(l))) {
            value = place ? Fit(l, want!) : Attempt(l, want);
        } else {
            lanesLater &= shader;
            var first = BindPlace(l, want);
            // An optional value in whose operands nothing can fail needs one test, and no local that is written twice.
            alone = (first.Type is Ty.Maybe maybe ? maybe.Of : first.Type is Ty.Enum { Optional: true } stored ? stored.Some.Of : null) is { } holds
                && !steps.Any(Misses) && (!place || Same(holds, want!));
            value = alone || shader ? Opened(first) : Finished(first, l);
            if (place && !alone) value = Placed(value, l, want!);
        }
        ((ahead, failing, fallback, asked), lanesLater) = (outer, exact);
        if (value.Type.IsUnknown) {
            flow = saved.Past(flow);
            return value;
        }
        if (alone) {
            return Afterwards(steps, Unless(value));
        }
        flow = saved.Past(flow);
        if (!steps.Any(Misses)) {
            return Bad("T032", s.Span, new($"{Quoted(l.Text, "The value")} before `else` has no check that can fail") {
                Help = "Remove the `else` and what follows it.",
            }, Replace(new Span(l.Span.Start, s.Span.End), l.Text));
        }
        if (value.Type.InPlace) {
            return Bad("T011", l.Span, new($"`{value.Type}` cannot be copied by value") {
                Note = "An array must stay in place.", Help = "Access the members or elements directly.",
            }, Stand(s.Span, "0"));
        }
        flow = saved.Clone();
        var other = Rest(value.Type);
        flow = saved.Past(flow);
        if (other.Type.IsUnknown) {
            return UnknownValue;
        }
        // If the last alternative may be `none`, so may the whole.
        if (other.Type is Ty.Maybe) value = new Build(other.Type, value.Type is Ty.View ? new[] { value } : [value, Constant(Ty.Bool, 1)]);
        var both = value.Type.Pir is null ? default : value.Range.Join(other.Range);
        // What can be worked out at any time is there first, and the value takes its place; anything else runs only where a check fails.
        var kept = Changing("kept", value.Type);
        var there = other.Eager ? null : Changing("there", Ty.Bool);
        var statements = new List<Statement> { there is null ? new Store(Whole(kept), other) : new Declare(kept) };
        var (row, instead) = value.Type is Ty.Ref or Ty.View { One: true } ? (RowOf(value), there is null ? RowOf(other) : null) : (null, null);
        if (row is not null || instead is not null) {
            (var begin, several[kept]) = NoRow();
            statements.Add(instead is null ? begin : new Store(Whole(several[kept]), instead));
        }
        if (there is not null) statements.Add(new Store(Whole(there), Constant(Ty.Bool, 0)));
        statements.AddRange(Guarded(0));
        if (value.Type.Pir is { IsFloat: false }) flow.Become(Whole(kept), both);
        var taken = ReadPlace(Whole(kept));
        var made = there is null ? taken : Either(new Choose(value.Type, ReadPlace(Whole(there)), taken, other));
        return new Sequence(statements.ToArray(), value.Type.Pir is null ? made : made with { Range = both }) { Range = value.Type.Pir is null ? made.Range : both };

        // The alternatives after this one: a value of `type`, or an optional one if the last may be `none`.
        Expr Rest(Ty type) => Behind(() => {
            var r = all[at + 1];
            if (at + 2 < all.Count) {
                var next = Rather(s, all, at + 1, type, true);
                return next.Type is Ty.Maybe m && Same(m.Of, type) ? next : Coerce(next, type, r.Span);
            }
            if (shader || CarriesExact(Ungroup(r))) {
                return Fit(r, type);
            }
            var exact = lanesLater;
            lanesLater = false;
            var last = BindPlace(r, type);
            var e = Opened(last) is { Type: Ty.Maybe maybe } open && Same(maybe.Of, type) ? open : Placed(Finished(last, r), r, type);
            lanesLater = exact;
            return e;
        });

        // One test decides between an optional value and the alternatives.
        Expr Unless(Expr given) {
            if (given is Sampled { Place: { Type: Ty.Enum { Optional: true } optional } from } stored) {
                var inside = ShownAt(l.Span, l.Span, Inside(from, optional.Some));
                if (inside is Sampled { Place: not null }) {
                    return Bad("E007", l.Span, new($"Cannot unwrap optional payload `{optional.Some.Of}` with `else` here") {
                        Help = "Use `if let` instead.",
                    }, Stand(s.Span, "0"));
                }
                var instead = inside.Type.IsUnknown ? inside : Rest(inside.Type);
                return instead.Type.IsUnknown ? UnknownValue : new Choose(inside.Type, Present(stored), inside, instead);
            }
            var maybe = (Ty.Maybe)given.Type;
            var (store, name) = Keep(given);
            var (present, answer) = Answer(name, maybe);
            var before = flow;
            flow = flow.Clone();
            var rest = Rest(maybe.Of);
            flow = before.Past(flow);
            if (rest.Type.IsUnknown) {
                return UnknownValue;
            }
            if (rest.Type is Ty.Maybe) {
                return After(store, new Choose(maybe, present, name, rest));
            }
            var chosen = new Choose(maybe.Of, present, answer, rest);
            return After(store, maybe.Of.Pir is null ? chosen : chosen with { Range = answer.Range.Join(rest.Range) });
        }

        // A local that is written twice, so that nothing takes it for what it was first (`derived`).
        Variable Changing(string name, Ty type) {
            var v = new Variable(name, type, VariableKind.Local, l.Span) { Mutable = true };
            flow.Assign(v);
            return v;
        }

        // Each check guards the steps after it, and the last of them the value.
        List<Statement> Guarded(int from) {
            var list = new List<Statement>();
            for (var i = from; i < steps.Count; i++) {
                if (Misses(steps[i])) {
                    list.Add((Branch)steps[i] with { Then = Guarded(i + 1).ToArray(), Else = Seq<Statement>.Empty });
                    return list;
                }
                list.Add(steps[i]);
            }
            list.Add(new Store(Whole(kept), value));
            if (row is not null) list.Add(new Store(Whole(several[kept]), row));
            if (there is not null) list.Add(new Store(Whole(there), Constant(Ty.Bool, 1)));
            return list;
        }
    }

    /// <summary>The parts of <c>a else b else c</c>, in order and without parentheses around them.</summary>
    static List<Syntax> Alternatives(Syntax s) => Ungroup(s.Nodes[0]) is var first && first.Kind == s.Kind && first.Nodes.Count == 2 ? [.. Alternatives(first), Ungroup(s.Nodes[1])] : [first, Ungroup(s.Nodes[1])];

    // ---- Flow narrowing

    /// <summary>
    /// Returns whether an expression produces the same value on repeated evaluation within one expression
    /// (reads, tracked memory reads, literals, conversions, and arithmetic over them).
    /// </summary>
    /// <remarks>Multiplying two equal steady expressions forms a nonnegative square.</remarks>
    static bool Steady(Expr e) => e switch {
        Read or Literal => true,
        MemoryRead { Holds: not null } => true,
        Cast c => Steady(c.A),
        Operate o => Steady(o.A) && Steady(o.B),
        Apply u => Steady(u.A),
        _ => false,
    };
    /// <summary>
    /// The ends that a middle lies between: <c>low + (high - low) / k</c>, <c>low + (high - low) &gt;&gt; s</c> or, of numbers that are not negative,
    /// <c>(low + high) / 2</c>, where <c>low &lt;= high</c> is proved. It is below the upper end where <c>low &lt; high</c> and the way is parted at all.
    /// </summary>
    (Expr Low, Expr High, int Less)? Middle(Expr e) {
        while (Unled(e) is Cast { Op: ConvertOp.Convert or ConvertOp.Wrap, A.Type: Ty.Plain { IsWhole: true } } c && c.A.Range.Within(Range.Of(c.Type.Pir!))) e = c.A;
        static (Expr Of, bool Parts)? Part(Expr e) => Unled(e) switch {
            Operate { Op: Arith.Div, B: var k } d when Unled(k) is Literal { Range.Low: { Sign: > 0 } by } => (d.A, by > 1),
            Operate { Op: Arith.Shr, B: var k } d when Unled(k) is Literal { Range.Low: { Sign: >= 0 } by } => (d.A, by > 0),
            _ => null,
        };
        (Expr, Expr, int)? Between(Expr low, Expr high, bool parts) => Steady(Unled(low)) && Steady(Unled(high)) && Proves(low, 0, high) ? (low, high, parts && Proves(low, 1, high) ? 1 : 0) : null;
        if (Part(e) is ({ Range.Low.Sign: >= 0 } whole, true) && Unled(whole) is Operate { Op: Arith.Add, Mode: Mode.Proved, A: { Range.Low.Sign: >= 0 } a, B: { Range.Low.Sign: >= 0 } b }
            && (Unled(e) is Operate { Op: Arith.Div, B: var by } ? Unled(by).Range.Low == 2 : Unled(((Operate)Unled(e)).B).Range.Low == 1)) {
            return Between(a, b, true) ?? Between(b, a, true);
        }
        if (Unled(e) is not Operate { Op: Arith.Add, Mode: Mode.Proved } sum) return null;
        (Expr, Expr, int)? One(Expr low, Expr part) => Part(part) is var (spread, parts) && Unled(spread) is Operate { Op: Arith.Sub, A: var high, B: var from } && Unled(from) == Unled(low) ? Between(low, high, parts) : null;
        return One(sum.A, sum.B) ?? One(sum.B, sum.A);
    }

    /// <summary>Maps each immutable integer <c>let</c> to its initializer expression so reads can re-derive tighter bounds from narrowed inputs.</summary>
    readonly Dictionary<Variable, Expr> derived = [];

    /// <summary>
    /// Returns the known range for <paramref name="p"/>, intersecting with the recomputed range of an immutable integer <c>let</c>'s initializer
    /// using current flow facts (monotonic: ranges only narrow).
    /// </summary>
    Range Rederived(Place p, int depth = 0) {
        var known = flow.Of(p);
        return depth < 6 && IsWhole(p) && derived.TryGetValue(p.Root, out var made) ? known.Meet(Again(made, depth + 1)) : known;
    }

    Range Again(Expr e, int depth) => e.Type.Scalar is not { IsInt: true, IsVector: false } ? e.Range : e.Range.Meet(Unled(e) switch {
        Read { Place: var p } when p.Root is { Mutable: false, Kind: VariableKind.Local or VariableKind.Parameter } => Rederived(p, depth),
        Cast { Op: ConvertOp.Convert, A: var a } when a.Type.Scalar is { IsInt: true, IsVector: false } => Again(a, depth),
        Operate { Mode: Mode.Proved, Op: Arith.Add or Arith.Sub or Arith.Mul or Arith.Div or Arith.Rem } o => Range.Arith(o.Op, Again(o.A, depth), Again(o.B, depth)),
        _ => e.Range,
    });

    /// <summary>Narrows tracked value ranges and difference constraints from a boolean condition.</summary>
    void Narrow(Expr condition, bool truth) {
        switch (condition) {
            case Logic l when l.And == truth:
                Narrow(l.A, truth);
                Narrow(l.B, truth);
                break;
            case Apply { Op: UnaryOp.Not } n:
                Narrow(n.A, !truth);
                break;
            case Read { Place: var p } when p.Type == Ty.Bool && IsWhole(p):
                Tell(p.Root, Range.Exactly(truth ? 1 : 0));
                break;
            case Sequence q:  // What runs first leaves the value as it is.
                Narrow(q.Then, truth);
                break;
            case Lanewise l:
                Narrow(l.Each, truth);
                // What holds in every lane is known of a vector as a whole.
                if (l.All == truth && l.A.Type.Pir is { IsFloat: false }) {
                    Compared(l.Op, l.A, l.B);
                }
                break;
            case Comparison c when c.A.Type.Scalar is { IsFloat: false }:
                Compared(c.Op, c.A, c.B);
                break;
        }

        void Compared(Cmp op, Expr x, Expr y) {
            op = truth ? op : op.Inverse;
            if (x.Type.Pir!.IsFixed || y.Type.Pir!.IsFixed) {
                if (InSteps(x, y) is var (one, other)) Compare(op, one, other);
                NarrowExact(op, x, y);
                return;
            }
            Compare(op, x, y);
            var (a, b) = (x.Range, y.Range);
            if (a.IsEmpty || b.IsEmpty) {
                Refine(x, Range.Nothing);
                Refine(y, Range.Nothing);
                return;
            }
            var (low, high) = (Range.Any.Low, Range.Any.High);
            switch (op) {
                case Cmp.Lt: Refine(x, new(low, b.High - 1)); Refine(y, new(a.Low + 1, high)); break;
                case Cmp.Le: Refine(x, new(low, b.High)); Refine(y, new(a.Low, high)); break;
                case Cmp.Gt: Refine(x, new(b.Low + 1, high)); Refine(y, new(low, a.High - 1)); break;
                case Cmp.Ge: Refine(x, new(b.Low, high)); Refine(y, new(low, a.High)); break;
                case Cmp.Eq: Refine(x, b); Refine(y, a); break;
                case Cmp.Ne: Exclude(x, b); Exclude(y, a); break;
                default: throw new UnreachableException($"`{op}` names no comparison");
            }
        }
    }

    /// <summary>Returns the place whose facts are tracked for a local variable or a memory read, or null if there is none.</summary>
    internal static Place? Named(Expr e) => Unled(e) is Read { Place: var p } ? p : Unled(e) is MemoryRead { Holds: { } held } ? Whole(held) : Unled(e) is Sampled { Holds: { } sampled } ? Whole(sampled) : null;

    /// <summary>How far back through `let`s made from `let`s a fact is followed.</summary>
    const int MostDerived = 6;

    /// <summary>Whether an expression reads only names that cannot change, so that it gives now what it gave where it was made.</summary>
    static bool Lasting(Expr e) => e switch {
        Literal => true,
        Read { Place.Root: { Mutable: false, Kind: VariableKind.Local or VariableKind.Parameter } } => true,
        Cast c => Lasting(c.A),
        Operate o => Lasting(o.A) && Lasting(o.B),
        _ => false,
    };

    /// <summary>The numbers of <paramref name="all"/>, none negative, that leave a remainder in <paramref name="rest"/> when divided by <paramref name="per"/>: from the least to the greatest.</summary>
    static Range Remainders(Range all, BigInteger per, Range rest) {
        var (low, high) = (all.Low / per * per, all.High / per * per);
        var (least, most) = (all.Low - low, all.High - high);
        return new(least < rest.Low ? low + rest.Low : least > rest.High ? low + per + rest.Low : all.Low,
            most > rest.High ? high + rest.High : most < rest.Low ? high - per + rest.High : all.High);
    }

    void Refine(Expr e, Range r, int depth = 0) {
        // A sum is known by its names, so that the same sum is known again, whatever constant is added to it.
        if (Unled(e) is Operate && Terms(e) is ({ Length: > 1 } names, var added)) {
            var sum = Sum.Of(names);
            if (r.High < e.Range.High) flow.Know(sum, r.High - added);
            if (r.Low > e.Range.Low) flow.Know(-sum, added - r.Low);
        }
        if (Named(e) is { } p) {
            flow.Know(p, flow.Of(p).Meet(r));
            if (IsWhole(p)) Tell(p.Root, flow.Of(p));
            // What is learned of a `let` that cannot change is learned of what it was made from, where that cannot have changed either or has not:
            // a store to the number that it was read from ends what is known of the two.
            if (IsWhole(p) && derived.TryGetValue(p.Root, out var made) && depth < MostDerived
                && (Lasting(made) || TermOf(made) is { } from && flow.Apart(new(p.Root, 0), from) is { Low.IsZero: true, High.IsZero: true })) {
                Refine(made, r, depth + 1);
            }
        } else if (Unled(e) is Operate { Op: Arith.Rem, Mode: Mode.Proved, A: var whole, B: var by0 } && Unled(by0) is Literal { Range.Low: { Sign: > 0 } per } && whole.Range.Low.Sign >= 0
            && r.Meet(new(0, per - 1)) is { IsEmpty: false } rest) {
            Refine(whole, Remainders(whole.Range, per, rest), depth);
        } else if (e is Cast { Op: ConvertOp.Convert or ConvertOp.Wrap, A: var inner } && inner.Type.Scalar is { IsInt: true } && e.Type.Scalar is { IsInt: true } && inner.Range.Within(Range.Of(e.Type.Scalar))) {
            Refine(inner, r);
        } else if (e is Operate { Type: Ty.Plain { IsWhole: true }, Mode: Mode.Proved, Op: Arith.Add or Arith.Sub, B: Literal { Range.Low: var by } } o && !r.IsEmpty) {
            Refine(o.A, o.Op == Arith.Add ? new(r.Low - by, r.High - by) : new(r.Low + by, r.High + by));
        } else if (Unled(e) is Operate { Op: Arith.Rem, Mode: Mode.Proved, A: var n, B: var d } && !r.IsEmpty && (r.Low.Sign > 0 || r.High.Sign < 0)) {
            // A nonzero remainder is smaller in magnitude than its divisor (so `|d| >= 2`) and shares the dividend's sign.
            Nonzero(d);
            if (r.High.Sign < 0) Refine(n, new(Range.Any.Low, -1));
            if (r.Low.Sign > 0) Refine(n, new(1, Range.Any.High));
        } else if (e is Apply { Op: UnaryOp.Abs, A: var of } && r.High.Sign >= 0) {
            Refine(of, new(-r.High, r.High));
        } else if (e is Operate { Op: Arith.Sub, Mode: Mode.Proved, A: var a, B: var b } && !r.IsEmpty && (Linear(a) ?? (TermOf(a) is { } i ? (i, 0) : null)) is var (x, plus) && (Linear(b) ?? (TermOf(b) is { } j ? (j, 0) : null)) is var (y, more)) {
            if (r.High < a.Range.High - b.Range.Low) flow.Learn(x, plus - more - r.High, y);
            if (r.Low > a.Range.Low - b.Range.High) flow.Learn(y, more - plus + r.Low, x);
        }
    }

    /// <summary>A `let` that is now known to lie in <paramref name="known"/> tells which way the condition went that it was made under.</summary>
    void Tell(Variable v, Range known) {
        if (telling == MostDerived || flow.Told(v) is not var (condition, yes, no) || known.IsEmpty) return;
        telling++;
        if (known.Meet(no).IsEmpty) Narrow(condition, true);
        else if (known.Meet(yes).IsEmpty) Narrow(condition, false);
        telling--;
    }
    /// <summary>How many conditions tell of each other at this point.</summary>
    int telling;

    /// <summary>Records that a divisor producing a nonzero remainder has magnitude at least 2.</summary>
    void Nonzero(Expr d) {
        if (d.Range.Low.Sign >= 0) Refine(d, new(2, Range.Any.High));
        else if (d.Range.High.Sign <= 0) Refine(d, new(Range.Any.Low, -2));
    }

    void Exclude(Expr e, Range r) {
        if (r.Low == 0 && r.High == 0 && Unled(e) is Operate { Op: Arith.Rem, Mode: Mode.Proved, B: var d } && Unled(d) is not Literal) {
            Nonzero(d);
            return;
        }
        if (r.Low == r.High && Unled(e) is Operate { Op: Arith.Rem, Mode: Mode.Proved } rest && !rest.Range.IsEmpty) {
            if (r.Low == rest.Range.High) Refine(e, new(rest.Range.Low, r.Low - 1));
            else if (r.Low == rest.Range.Low) Refine(e, new(r.Low + 1, rest.Range.High));
            return;
        }
        if (r.Low != r.High || Named(e) is not { } p) {
            return;
        }
        var known = flow.Of(p);
        flow.Know(p, r.Low == 0 ? known.Without0() : known.Low == known.High && known.Low == r.Low ? Range.Nothing
            : known.Low == r.Low ? known with { Low = known.Low + 1 } : known.High == r.Low ? known with { High = known.High - 1 } : known);
        Refine(e, flow.Of(p));  // Also what the name was made from.
    }

    // ---- Type coercion

    /// <summary>Matches predecessor structs by members and old enum variants by retained numbers and payload types.</summary>
    static bool Same(Ty a, Ty b) => a == b || (a is Ty.Array left && b is Ty.Array right && left.Count == right.Count && Same(left.Element, right.Element))
        || (a is Ty.Record x && b is Ty.Record y && (Old(x.Name, x.Home) || Old(y.Name, y.Home))
        && x.Members.Count == y.Members.Count && x.Members.Zip(y.Members).All(p => p.First.Name == p.Second.Name && Same(p.First.Type, p.Second.Type)))
        || (a is Ty.Enum e && b is Ty.Enum f && Old(e.Name, e.Home) && e.Whole == f.Whole && e.Set == f.Set
            && e.Values.All(v => f.Successor(v.Name) is not { } w || w.Number == v.Number && (v.Of is null ? w.Of is null : w.Of is not null && Same(v.Of, w.Of)))
            && e.Placed == f.Placed)
        || (a is Ty.Enum { Optional: true } p && b is Ty.Enum { Optional: true } q && Same(p.Some.Of!, q.Some.Of!));
    static bool Old(string name, string? home) => name == "old" && home is null;

    /// <summary>Offers to put a <c>let</c> formula back into a refused one that reads its names again.</summary>
    Message Untied(Span span, Message message) {
        static IEnumerable<Syntax> All(Syntax s) => s.Nodes.SelectMany(All).Prepend(s);
        // Sums, products and limits of names and numbers: what a formula keeps exact.
        static bool IsFormula(Syntax s) => All(s).All(n => n.Kind is SyntaxKind.Name or SyntaxKind.Number or SyntaxKind.Binary or SyntaxKind.Unary or SyntaxKind.Group or SyntaxKind.Argument
            || n is { Kind: SyntaxKind.Invoke, Nodes: [{ Kind: SyntaxKind.Name, Text: "abs" or "min" or "max" or "clamp" }, ..] }) && !s.Text.Contains('&') && !s.Text.Contains('\n');
        static HashSet<string> Read(Syntax s) => [.. All(s).Where(n => n.Kind == SyntaxKind.Name).Select(n => n.Text)];
        var item = module.Syntax.Nodes.FirstOrDefault(n => n.Span.Start <= span.Start && span.End <= n.Span.End);
        if (quietly || !item.Nodes.Any()) {
            return message;
        }
        var every = All(item).ToList();
        // A name that is written anywhere here could have changed since the `let`.
        var written = every.Where(n => n.Kind == SyntaxKind.Assign && n.Nodes.Count > 0 || n.Kind == SyntaxKind.Unary && n.Text.StartsWith('&')).SelectMany(n => Read(n.Nodes[0])).ToHashSet();
        var lets = every.Where(n => n.Kind == SyntaxKind.Let && n.Span.End <= span.Start && n.Nodes.Count > 0 && n.Declared is not null && n.Nodes[^1].Kind is not (SyntaxKind.Name or SyntaxKind.Number))
            .Select(n => (Name: n.TextOf(n.Declared!.Value), Value: n.Nodes[^1])).Where(l => Names(span, l.Name) && IsFormula(l.Value) && !Read(l.Value).Overlaps(written)).ToList();
        lets.RemoveAll(l => !Read(l.Value).Any(n => Find(n) is not null && (Names(span, n) || lets.Any(o => o != l && Read(o.Value).Contains(n)))));
        if (lets.Count == 0) {
            return message;
        }
        var edits = new List<Edit>();
        foreach (var (name, value) in lets) {
            foreach (Match at in Regex.Matches(source.Slice(span), $@"(?<![\w.]){name}(?!\w|\s*=[^=])")) {
                edits.Add(new(new Span(span.Start + at.Index, span.Start + at.Index + name.Length), value.Kind is SyntaxKind.Group or SyntaxKind.Invoke ? value.Text : $"({value.Text})", Trust.Suggestion));
            }
        }
        var (first, formula) = lets[0];
        var tied = Read(formula).Where(n => Find(n) is not null).Select(n => $"`{n}`").First();
        return edits.Count == 0 ? message : message with {
            Untried = ($"`{first}` is rounded and no longer tied to {tied}.", $"Write {string.Join(" and ", lets.Select(l => $"`{l.Value.Text}` in place of `{l.Name}`"))}.", edits),
        };
    }

    /// <summary>
    /// Binds the value of a <c>let</c> or <c>var</c> without a type. It is a place of the type that its operands have, so a whole number that fits
    /// there once it is worked out exactly goes in: <c>abs(a - b)</c> of two <c>u32</c> is a <c>u32</c>.
    /// </summary>
    Expr Settling(Syntax s) {
        var inner = Ungroup(s);
        if (failing is not null || wrapping || lanesLater || where is Where.Shader or Where.Constant || !CarriesExact(inner)) return Attempt(s, null);
        var plain = Quiet();
        plain.Bind(s, null);
        if (!plain.diagnostics.Any) return Bind(s, null);
        var exact = Quiet();
        var tried = exact.Exact(s);
        return !exact.diagnostics.Any && exact.Said(inner, tried) is Ty.Plain { IsWhole: true, Type.IsVector: false } of && tried.Type is Ty.Plain { IsWhole: true, Type.IsVector: false }
            && !PastWide(tried) && tried.Range.Within(Range.Of(of.Type)) ? In(Exact(s), of.Bare) : Bind(s, null);
    }

    /// <summary>Binds an expression whose whole numbers are exact.</summary>
    Expr Exact(Syntax s) {
        var outer = asItIs;
        asItIs = new(outer);
        var made = Bind(AsItIs(s), null);
        // What each part was made of stays noted, for the one who asks for its type.
        if (!quietly) asItIs = outer;
        return made;
    }

    /// <summary>
    /// Binds what stands in <c>wrap</c>: worked out exactly, and only the result cut, to the type of the place, or else to the widest type in it. Null
    /// where it is not about single whole numbers.
    /// </summary>
    Expr? Cut(Syntax s, Ty? place) {
        if (where == Where.Shader || !Wholly(s) || (place ?? Widest(s)) is not Ty.Plain { IsWhole: true, Type.IsVector: false } type) return null;
        return Unwrapped(() => Lowest(s, type));
    }

    /// <summary>What <see cref="Widest"/> said of each expression of this function. Without it, a <c>wrap</c> in a <c>wrap</c> would bind everything in it twice at each level.</summary>
    Dictionary<(bool Choosing, Syntax At), Ty> widest = [];

    /// <summary>The type that the operands of <paramref name="s"/> meet in.</summary>
    Ty Widest(Syntax s) {
        if (widest.TryGetValue((choosing, s), out var known)) return known;
        var quiet = Quiet();
        return widest[(choosing, s)] = quiet.WithWrapping(true, () => quiet.Bind(s, null)).Type.Bare;
    }

    /// <summary>Whether <paramref name="s"/> is one whole number, so that its low bits can be taken. Parts that meet in no type still do in an exact value.</summary>
    bool Wholly(Syntax s) => Flexible(s) || Widest(s) is { IsUnknown: true } or Ty.Plain { IsWhole: true, Type.IsVector: false };

    /// <summary>As <see cref="Low"/>, worked out in the type of the operands where that has as many bits: the low ones are the same, and nothing is converted before the end.</summary>
    Expr Lowest(Syntax s, Ty.Plain type) {
        if (Widest(s) is not Ty.Plain { IsWhole: true, Type.IsVector: false } own || own == type || own.Type.Width < type.Type.Width) return Low(s, type);
        var made = Low(s, own);
        return made.Type.IsUnknown ? made : made is Literal ? Cyclic(made.Range.Low, type)
            : made.Range.Within(Range.Of(type.Type)) ? In(made, type) : new Cast(type, ConvertOp.Wrap, made) { Range = Range.Of(type.Type) };
    }

    /// <summary>The number of <paramref name="type"/> with the low bits of <paramref name="n"/>.</summary>
    static Expr Cyclic(BigInteger n, Ty.Plain type) {
        var (full, size) = (Range.Of(type.Type), BigInteger.One << type.Type.Width);
        return Constant(type, ((n - full.Low) % size + size) % size + full.Low);
    }

    /// <summary>The type whose low bits the arms of the next <c>if</c> are taken for (<see cref="Low"/>).</summary>
    Ty.Plain? arms;
    /// <summary>Whether a conversion cuts, since it stands in <c>wrap</c>, though what is around it is worked out exactly.</summary>
    bool cuts;

    /// <summary>The low bits of the exact value of <paramref name="s"/>, as many as <paramref name="type"/> has. Sums, products and bits are made from the low bits of their parts.</summary>
    Expr Low(Syntax s, Ty.Plain type) {
        while (s is { Kind: SyntaxKind.Group, Nodes.Count: 1 }) s = s.Nodes[0];
        Expr Bits(Expr e) => e.Type.IsUnknown || e.Type == type ? e : e is Literal ? Cyclic(e.Range.Low, type) : e.Range.Within(Range.Of(type.Type)) ? In(e, type) : new Cast(type, ConvertOp.Wrap, e) { Range = Range.Of(type.Type) };
        // What has no exact form of its own is taken as a place of the type takes it.
        Expr Whole() => Coerce(WithWrapping(true, () => Bind(s, type)), type, s.Span);
        if (Flexible(s) && Exactly(s) is { } known) return Cyclic(known, type);
        // A `let` that stands for its expression holds its low bits already.
        if (s.Kind == SyntaxKind.Name && Find(s.Text) is { } let && stands.TryGetValue(let, out var stood) && stood.Type is Ty.Plain { Type.IsVector: false } its0 && its0.Type.Width >= type.Type.Width
            && Now(stood.Wrapped) is { } held) {
            Local(let, s.Span);
            return Bits(held);
        }
        if (s is { Kind: SyntaxKind.Binary, Nodes.Count: >= 2, Operator: { } op } && !s.Has("and") && !s.Has("or") && !Doubled(s)
            && ArithOf(op.Kind) is Arith.Add or Arith.Sub or Arith.Mul or Arith.And or Arith.Or or Arith.Xor or Arith.Shl && ArithOf(op.Kind) is { } arith) {
            var (l, r) = (s.Nodes[0], s.Nodes[^1]);
            var a = Low(l, type);
            if (arith == Arith.Shl) {
                var count = Exact(r);
                if (a.Type.IsUnknown || count.Type.IsUnknown) return UnknownValue;
                return count.Type is Ty.Plain { IsWhole: true, Type.IsVector: false } ? IntegerArithmetic(arith, type, a, count.Range.Within(Range.Of(type.Type)) ? In(count, type) : count, l.Span, r.Span, s.Span, Mode.Wrap) : Whole();
            }
            var b = Low(r, type);
            return a.Type.IsUnknown || b.Type.IsUnknown ? UnknownValue : IntegerArithmetic(arith, type, a, b, l.Span, r.Span, s.Span, Mode.Wrap);
        }
        if (s is { Kind: SyntaxKind.Unary, Nodes.Count: 1, Operator.Kind: TokenKind.Minus }) {
            var a = Low(s.Nodes[0], type);
            return a.Type.IsUnknown ? a : IntegerArithmetic(Arith.Sub, type, Constant(type, 0), a, s.Span, s.Span, s.Span, Mode.Wrap);
        }
        // A conversion cuts where it stands.
        if (s.Kind == SyntaxKind.Invoke && s.Nodes[0] is { Kind: SyntaxKind.Name } name && ArgumentsOf(s) is [{ Name: null, Value: var inner }] && NumberNamed(name) is { Type: { IsInt: true, IsVector: false } there }
            && Wholly(inner) && new Ty.Plain(there) is var its) {
            return Bits(Lowest(inner, its));
        }
        if (s.Kind == SyntaxKind.Conditional) {
            var said = diagnostics.All.Count;
            arms = type;
            var chosen = Conditional(s, type);
            return chosen.Type.IsUnknown && diagnostics.All.Count == said ? Whole() : chosen;
        }
        var outer = cuts;
        cuts = true;
        var exact = Exact(s);
        cuts = outer;
        if (exact.Type.IsUnknown) return exact;
        if (exact.Type is not Ty.Plain { IsWhole: true, Type.IsVector: false }) return Whole();
        Widen(s, type);
        return PastWide(exact) ? Bad("R001", s.Span, new($"{Quoted(Text(s.Span), "This")} needs more than 128 bits") {
            Help = "Cut a part of it with a `wrap(...)` of its own.",
        }, Stand(s.Span, $"wrap({s.Text})")) : Bits(exact);
    }

    /// <summary>Whether a place of this type takes a single whole number of any whole type that is proved to fit.</summary>
    bool TakesWhole(Ty type) => type is Ty.Plain { IsWhole: true, Type.IsVector: false } && where != Where.Shader && !wrapping && !lanesLater;

    /// <summary>
    /// Binds a value for a place of type <paramref name="type"/>. A whole number is worked out exactly there, as in a comparison, and goes in if it is
    /// proved to fit, whatever whole types it is made from: neither the parts nor the order of a sum matter, only the result.
    /// </summary>
    Expr Fit(Syntax s, Ty type) {
        var outer = widePlace;
        widePlace = type.Pir is { IsWide: true };
        try {
            return Fitted(s, type);
        } finally {
            widePlace = outer;
        }
    }

    Expr Fitted(Syntax s, Ty type) {
        if (!TakesWhole(type)) {
            return Coerce(Attempt(s, type), type, s.Span);
        }
        if (Ungroup(s) is { Kind: SyntaxKind.Invoke, Nodes: [{ Kind: SyntaxKind.Name, Text: "wrap" }, ..] } wraps && CalleeOf(wraps) == Called.BuiltIn && ArgumentsOf(wraps) is [{ Name: null, Value: var whole }]
            && Typeless(wraps, "wrap", type) is null && Cut(whole, type.Bare) is { } low) return Coerce(low, type, s.Span);
        // Of `a else b` each stands in the place itself: `b` is taken where `a` does not fit.
        if (Ungroup(s) is { Kind: SyntaxKind.Instead } either) return Coerce(Finished(Instead(either, type, true), s), type, s.Span);
        var said = diagnostics.All.Count;
        var made = Uncut(s, type);
        return Placed(made, s, type, said);
    }

    /// <summary>Puts a bound value into a place of type <paramref name="type"/>, as <see cref="Fit"/> says.</summary>
    /// <param name="said">How many messages there were before the value was bound; none if it was not bound as an exact one.</param>
    Expr Placed(Expr made, Syntax s, Ty type, int? said = null) {
        if (made.Type.IsUnknown) {
            return made;
        }
        Widen(s, type);
        if (type is Ty.Plain { IsWhole: true, Type.IsVector: false } to && where != Where.Shader && made.Type is Ty.Plain { IsWhole: true, Type.IsVector: false } && (failing is not null || !PastWide(made))) {
            // Before `else` a value that does not fit takes it.
            if (failing is not null) return Coerce(Held(made, to.Bare), type, s.Span);
            if (made.Range.Within(Range.Of(to.Type))) return Coerce(In(made, to.Bare), type, s.Span);
            // What does not fit is told of the operation that first leaves the type.
            // Mismatched operand types are reported only if the value itself could go in.
            if (said is { } before && diagnostics.All.Count == before) {
                var quiet = Quiet();
                quiet.Bind(s, type);
                if (quiet.diagnostics.All.All(d => d.Code != "T001")) made = Bind(s, type);
            }
            if (Other(made)) {
                var text = Text(s.Span);
                if (made.Range.Low == made.Range.High) {
                    var full = Range.Of(to.Type);
                    return Bad("R001", s.Span, new($"{Quoted(text, "This value")} is {Show(made)}, which does not fit `{to.Bare}`") { Note = $"`{to.Bare}` holds `{full.Low}..={full.High}`." },
                        Stand(s.Span, $"sat({to.Bare}({text}))"));
                }
                return Bad("R001", s.Span, new($"Cannot prove that {Quoted(text, "this value")} fits `{to.Bare}`") {
                    Note = $"It can be {Show(made)}.",
                    Help = $"Check the value first, give it an `else` (`{(InFull(s.Span, sum => sum) is var written && written != text ? written : $"let x: {to.Bare} = {text}")} else {{ ... }}`), or use `{Stopped(written)}` to stop at the ends of `{to.Bare}`.",
                }, Stand(s.Span, $"sat({to.Bare}({text}))"));
            }
        }
        return Coerce(made, type, s.Span);

        static string Show(Expr e) => Bounds.Show(e.Type.Pir!.Kind, e.Range.Low, e.Range.High);

        // A conversion takes no sum of two types, so there one operand becomes the type that holds both.
        string Stopped(string written) {
            var place = written == Text(s.Span) ? "" : $"{Text(compound!.Value.Nodes[0].Span)} = ";
            return Ungroup(s) is { Kind: SyntaxKind.Binary, Nodes: [var l, .., var r], Operator: { } sign } sum && Quietly(l, null).Type is var a && Quietly(r, null).Type is var b && a.Bare != b.Bare && !a.IsUnknown && !b.IsUnknown && a.Bare != Ty.U64 && b.Bare != Ty.U64
                ? $"{place}sat({to.Bare}({(a.Pir is { IsSigned: true } || b.Pir is { IsSigned: true } ? Ty.I64 : ((Ty.Plain)made.Type).Bare)}({l.Text}) {sum.TextOf(sign)} {r.Text}))" : place.Length > 0 ? InFull(s.Span, sum => $"sat({to.Bare}({sum}))") : $"sat({to.Bare}(...))";
        }

        bool Other(Expr e) => e.Type is Ty.Plain { IsWhole: true, Type.IsVector: false } from && from.Bare != to.Bare;
    }

    /// <summary>Binds an expression exactly. Before an <c>else</c> its value may be larger than any type, since it is compared with the ends of its place first.</summary>
    Expr Uncut(Syntax s, Ty? want, Action<Expr>? then = null) {
        var (marks, spines) = (asItIs, spine);
        (asItIs, spine) = ([], failing is null ? spine : []);
        try {
            var whole = AsItIs(s);
            if (failing is not null) Spine(whole);
            var made = Bind(whole, want);
            then?.Invoke(made);
            return made;
        } finally {
            (asItIs, spine) = (marks, spines);
        }
    }

    /// <summary>
    /// Binds a value whose place does not name a whole type. Before an <c>else</c> its whole numbers are exact, and the <c>else</c> is taken where the
    /// value leaves the type that it has without the <c>else</c>.
    /// </summary>
    Expr Attempt(Syntax s, Ty? want) {
        var inner = Ungroup(s);
        if (failing is null || wrapping || lanesLater || where == Where.Shader || !CarriesExact(inner)) {
            return Bind(s, want);
        }
        // Tried first: operands of different whole types have no such type, and binding twice would repeat the checks put ahead.
        var quiet = Quiet();
        if (quiet.Bind(quiet.AsItIs(s), want).Type.Pir is not { IsFixed: true } && quiet.asItIs.GetValueOrDefault(inner) == Ty.Unknown) {
            return Bind(s, want);
        }
        Ty? of = null;
        var made = Uncut(s, want, e => of = Said(inner, e));
        return of is Ty.Plain { IsWhole: true } to && made.Type is Ty.Plain { IsWhole: true } ? Held(made, to.Bare) : made;
    }

    Expr Coerce(Expr e, Ty want, Span span) {
        if (e.Type == Ty.None && want != Ty.None) {
            return Bad("T022", span, new("Expression does not return a value") {
                Help = $"Use a value of type `{want}`. A call that returns nothing stands alone as a statement.",
            }, Stand(span, Zero(want)));
        }
        if (e.Type.IsUnknown || want.IsUnknown) {
            return UnknownValue;
        }
        if (e.Type != want && IsCarried(e.Type, want)) return new Retyped(want, e);
        if (want.Pir is { } to) e = AsNumber(e, to, span);
        if (e.Type.IsUnknown) return e;
        if (want is Ty.Plain { Limits: { } b } p && e.Type.Pir == p.Type) {
            asked = true;
            if (e.Range.Within(p.Domain)) return e;
            if (failing is null) {
                string Show(Range r) => Bounds.Show(p.Type.Kind, r.Low, r.High);
                string Clamped() => InFull(span, sum => $"clamp({sum})") is var written && written != $"clamp({Text(span)})" ? written : "clamp(...)";
                var never = !e.Range.IsEmpty && (e.Range.Low > b.High || e.Range.High < b.Low);
                return Bad("R015", span, never ? new($"{(e.Range.Low == e.Range.High ? Show(e.Range) : Quoted(Text(span), "This value"))} is outside the range {Show(p.Domain)}") {
                        Note = e.Range.Low == e.Range.High ? null : $"The inferred range is {Show(e.Range)}.",
                        Help = $"Adjust the value or use `{Clamped()}` to limit it to the declared range.",
                    }
                    : Untied(span, new($"Cannot prove that {Quoted(Text(span), "this value")} is in the range {Show(p.Domain)}") {
                        Note = $"The inferred range is {Show(e.Range)}.", Help = $"Narrow the value or use `{Clamped()}` to limit it to the declared range.",
                    }),
                    Stand(span, $"clamp({Text(span)})"));
            }
            // Store the formula once before testing so memory reads and multi-lane vectors are checked consistently.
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
            return seen.Home is not null ? Bad("T048", span, new("This member may be gone") { Help = "Unwrap it with `if let`, or add an `else` branch that exits." }, Stand(span, Zero(want)))
                : Same(seen.Type, want) && Fits(want) ? Whole(span, seen)
                : Bad("E007", span, new($"Cannot use `shown` struct `{seen.Type}` as a value here") {
                    Help = "Access its individual members instead.",
                }, Stand(span, Zero(want)));
        }
        if (Same(e.Type, want)) {
            return e;
        }
        if (e is Sampled { Place: not null }) {
            return Bad("E007", span, new("Cannot use a `shown` enum as a value here") {
                Help = "Inspect it with `match` and return a value from each arm.",
            }, Stand(span, Zero(want)));
        }
        if (Fitted(e, want, span) is { } view) {
            return view;
        }
        if (want == Ty.Ptr && (e.Type == Ty.Host || e.Type is Ty.Ref)) {
            NeedsRaw(span);
            return new Retyped(Ty.Ptr, e);
        }
        if (want is Ty.Ref && e is MemoryRead { Type: Ty.Record named } && named == ((Ty.Ref)want).Target) {
            return Bad("T001", span, new($"Expected `{want}`, but {Quoted(Text(span), "this")} is the `{named}` itself") { Help = "Use `&` on a writable struct to pass a reference." }, StandAt(span.Start, "&"));
        }
        var code = (e.Type.Pir?.Kind, want.Pir?.Kind) is (Kind.Fixed32, Kind.Fixed64) or (Kind.Fixed64, Kind.Fixed32) ? "T005" : "T001";
        Message message = $"Expected `{want}`, but {Quoted(Text(span), "the expression")} has type `{e.Type}`";
        if (want is Ty.Ref to_ && to_.Target == e.Type && Find(Text(span)) is { } copied && CopyOf(copied, null) is { There.Length: > 0 } of) {
            // A name that a loop or a `let` gives with `&` is passed on with `&` too.
            var also = of.There.Contains("Write `", StringComparison.Ordinal) ? $", and pass `&{copied.Name}`" : "";
            return Bad(code, span, message with { Note = $"`{copied.Name}` is {of.What}.", Help = $"{of.There}{also}." }, of.Edits.Length > 0 ? [.. of.Edits, Insert(span.Start, "&")] : [StandAt(span.Start, "&")]);
        }
        var cure = Cured(span, e.Type, want, ref message);
        return Bad(code, span, message, cure);
    }
}
