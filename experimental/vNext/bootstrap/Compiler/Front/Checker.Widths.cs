using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// The value of <c>wrap</c>, <c>sat</c>, <c>~</c> and <c>&lt;&lt;</c> hangs on the width that they work in, and in the middle of a formula that is the
/// width of their operands, which nobody wrote there. What they made does not become wider by itself afterwards (T050): in the wider type it would
/// have been another number, and the place that takes it shows no sign of that.
/// </summary>
public sealed partial class Checker {
    /// <summary>An operation that took its width from its operands, and the range that its value would have in a type that holds all of it.</summary>
    sealed record OwnWidth(Syntax At, Syntax Inner, string Word, Ty.Plain Type, Range? Exact) {
        /// <summary>Whether it would give the same in <paramref name="wide"/>: <c>sat(a - b)</c> stops at 0 in each unsigned type.</summary>
        public bool SameIn(PType wide) => Word == "sat" && Exact is { } exact && Range.Of(Type.Type) is var own
            && exact.High <= own.High && (exact.Low >= own.Low || Range.Of(wide).Low == own.Low);
    }
    readonly Dictionary<Syntax, OwnWidth> widths = [];
    /// <summary>Names without a type of their own for such a value, or for a formula of one.</summary>
    readonly Dictionary<Variable, OwnWidth> ownWidths = [];

    /// <summary>Notes that <paramref name="made"/> was worked out in the width of its operands, unless another width gives the same or its type is written in it.</summary>
    Expr InOwnWidth(Syntax s, Syntax inner, string word, Expr made) {
        if (quietly || where == Where.Shader || made.Type is not Ty.Plain { IsWhole: true, Type.IsVector: false } type || TypeNamedIn(s) is not null && Flexible(inner)
            || word == "sat" && Ungroup(inner) is { Kind: SyntaxKind.Invoke } call && ConversionOf(call) is not null) return made;
        widths.Remove(s);
        var full = Range.Of(type.Type);
        // `wrap` gives the range of its type to what it may cut.
        if (word == "wrap" && made is not Literal && made.Range != full) return made;
        Range? exact = null;
        if (word != "~") {
            var quiet = Quiet();
            var whole = word == "<<" ? quiet.Bind(inner, type.Bare) : quiet.Exact(inner);
            if (whole.Type is Ty.Plain { IsWhole: true, Type.IsVector: false } && !quiet.diagnostics.Any && !PastWide(whole)) exact = whole.Range;
            if (word == "<<" && exact is { } from && quiet.Bind(s.Nodes[^1], null).Range is { Low.Sign: >= 0 } by && by.High <= Range.MostWidth) {
                exact = new(BigInteger.Min(from.Low, from.Low << (int)by.High), BigInteger.Max(from.High, from.High << (int)by.High));
            }
        }
        if (exact is not { } fits || !fits.Within(full)) widths[s] = new(s, inner, word, type.Bare as Ty.Plain ?? type, exact);
        return made;
    }

    /// <summary>The operation that gives <paramref name="s"/> its width, or null where that is written or makes no difference.</summary>
    OwnWidth? WidthOf(Syntax s) {
        OwnWidth? Any(IEnumerable<Syntax> of) => of.Select(WidthOf).FirstOrDefault(w => w is not null);
        s = Ungroup(s);
        if (widths.TryGetValue(s, out var own)) return own;
        switch (s.Kind) {
            case SyntaxKind.Name:
                return Find(s.Text) is not { } v ? null : stands.TryGetValue(v, out var stood) ? WidthOf(stood.Value) : ownWidths.GetValueOrDefault(v);
            case SyntaxKind.Conditional when s.Nodes.Count == 3:
                return Any(s.Nodes.Skip(1));
            case SyntaxKind.Instead:
                return Any(s.Nodes);
            case SyntaxKind.Match:
                return Any(s.Nodes.Select(arm => arm.Child(SyntaxKind.Block)).OfType<Syntax>().Where(b => b.Nodes.Count > 0 && b.Nodes[^1] is { Kind: SyntaxKind.Value, Nodes.Count: 1 }).Select(b => b.Nodes[^1].Nodes[0]));
            case SyntaxKind.Unary when s is { Nodes.Count: 1, Operator.Kind: TokenKind.Minus }:
                return WidthOf(s.Nodes[0]);
            case SyntaxKind.Binary when s is { Nodes.Count: >= 2, Operator: { } op } && !s.Has("and") && !s.Has("or") && ArithOf(op.Kind) is { } arith:
                if (arith is Arith.Shl or Arith.Shr) return WidthOf(s.Nodes[0]);
                var one = Any([s.Nodes[0], s.Nodes[^1]]);
                // Of `wrap(a * b) & mask` the low bits that are left are the same in each width, unless the mask is negative.
                return arith == Arith.And && one is { Word: not "sat" } && (!one.Type.Type.IsSigned || s.Nodes.Any(n => Exactly(n) is { Sign: >= 0 })) ? null : one;
            case SyntaxKind.Invoke when CalleeOf(s) == Called.BuiltIn && s.Nodes[0].Text is "min" or "max" or "clamp" or "abs":
                return Any(ArgumentsOf(s).Select(a => a.Value));
            case SyntaxKind.Invoke when CalleeOf(s) == Called.BuiltIn && s.Nodes[0].Text is "wrap" or "sat" && ArgumentsOf(s) is [var only]:
                return WidthOf(only.Value);
            default:
                return null;
        }
    }

    /// <summary>Refuses <paramref name="s"/> as a <paramref name="to"/> if it was worked out in a narrower type that nobody wrote.</summary>
    void Widen(Syntax s, Ty? to) {
        if (quietly || to is not Ty.Plain { IsWhole: true, Type: { IsVector: false } wide } || WidthOf(s) is not { } own || wide.Width <= own.Type.Type.Width || own.SameIn(wide)) return;
        var (at, inner, word, type) = (own.At, own.Inner, own.Word, own.Type);
        // The wide type of the operands: they may be negative where the place takes no such number.
        var large = type.Type.IsSigned && !wide.IsSigned ? Plains[$"i{wide.Width}"] : new Ty.Plain(wide);
        var first = Operand(inner);
        var (before, after) = (at.Text[..(first.Span.Start - at.Span.Start)], at.Text[(first.Span.End - at.Span.Start)..]);
        Error("T050", at.Span, new($"`{word}` works in `{type}`, the type of its operands, but its result becomes `{to.Bare}`") {
            Note = word switch {
                "sat" => $"It stops at the ends of `{type}`, not at those of `{to.Bare}`.",
                "~" => $"The bits above `{type}` stay 0.",
                _ => $"The bits above `{type}` are lost before that.",
            },
            Help = $"Write {Quoted($"{before}{large}({first.Text}){after}", $"`{large}(...)` around an operand")} to work in `{large}`, or {Quoted($"{to.Bare}({at.Text})", $"`{to.Bare}(...)` around it")} if `{type}` is meant.",
            Places = at.Span.Start <= s.Span.Start && s.Span.End <= at.Span.End || s.Span.Start <= at.Span.Start && at.Span.End <= s.Span.End ? [] : [(s.Span, $"becomes `{to.Bare}` here")],
        }, new Edit(first.Span, $"{large}({first.Text})", Trust.Suggestion));

        // The first operand that has a type; one that is wide makes the rest so.
        Syntax Operand(Syntax of) {
            of = Ungroup(of);
            return of.Kind == SyntaxKind.Binary && of.Nodes.Count >= 2 ? Operand(Flexible(of.Nodes[0]) ? of.Nodes[^1] : of.Nodes[0])
                : of.Kind == SyntaxKind.Unary && of.Nodes.Count == 1 ? Operand(of.Nodes[0]) : of;
        }
    }

    /// <summary>Refuses whichever of two operands meets a wider one so.</summary>
    void WidenEach(Syntax l, Syntax r, Expr a, Expr b) {
        if (quietly || a.Type.IsUnknown || b.Type.IsUnknown) return;
        Widen(l, Said(r, b));
        Widen(r, Said(l, a));
    }
}
