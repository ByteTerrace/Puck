using System.Globalization;
using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// Untyped constants retain their exact rational value until a use site supplies a concrete type.
public sealed partial class Checker {
    static bool Untyped(Syntax constant) => constant.Nodes is [{ Kind: not SyntaxKind.List }] && constant.Token(TokenKind.Colon) is null;

    /// <summary>The type of a table that a constant writes without one: that of its first element, as many times as there are elements. A bare whole number is an <c>i32</c>.</summary>
    Ty Listing(Syntax list) {
        if (list.Nodes is not [{ Kind: not SyntaxKind.For } first, ..]) return Ty.Unknown;
        var element = first.Kind == SyntaxKind.List ? Listing(first) : Quiet() is var quiet && quiet.InConstant(() => quiet.Bind(first, Numbers(first) == Bare.Whole ? Ty.I32 : null)).Type is var type && type is Ty.Plain p ? new Ty.Plain(p.Type) : type;
        return element.IsUnknown ? element : TableOf(list, element, list.Nodes.Count);
    }

    /// <summary>Returns the exact value named by <paramref name="s"/> if it is a local or imported untyped constant.</summary>
    Ty.Exact? Known(Syntax s) {
        if (s.Kind == SyntaxKind.Name) {
            if (chosen is { Span.Length: > 0 } c && c.Span == s.Text) return new Ty.Exact(c.Lanes, 1, true, Text: $"{c.Lanes}");
            if (!constants.TryGetValue(s.Text, out var own) || !Untyped(own)) return null;
            // Folding never binds the name, so record the reference here.
            Noted(s.Span, "", s.Text, null, Uses.Reads);
            return Constant(s.Text, s.Span).Type as Ty.Exact;
        }
        if (s.Kind != SyntaxKind.Select || s.Nodes is not [{ Kind: SyntaxKind.Name } left] || s.Token(TokenKind.Name) is not { } name || !IsImport(left.Text)
            || doors.To(left.Text) is not { } face || face.Constant(s.TextOf(name))?.Type is not Ty.Exact value) {
            return null;
        }
        Noted(name.Span, face.Module, s.TextOf(name), null, Uses.Reads);
        return value;
    }

    /// <summary>Evaluates a constant declared without a type.</summary>
    Expr Untyped(string name, Syntax s) {
        var of = Reduced(s.Nodes[0]);
        if (Valued(of) is { } made) {
            if (made.Over.GetBitLength() <= Formula.MostBits && made.Under.GetBitLength() <= Formula.MostBits) return new Literal(made with { Text = of.Text, Cure = Cured(name, of) }, Seq<UInt128>.Empty);
            return Bad("R016", of.Span, new($"Exact value of untyped constant `{name}` exceeds {Formula.MostBits} bits") {
                Note = "Untyped constants are stored as exact ratios of integers.",
                Help = $"Add an explicit type to round at the declaration, such as `const {name}: fixed64 = ...`.",
            }, Stand(of.Span, "0"));
        }
        var type = LanesOf(of) is > 1 and <= 4 and var lanes ? new Ty.Plain(PType.Vec(Kind.Fixed64, lanes)) : Ty.Fixed64;
        if (LanesOf(of) == 1) {
            var bare = Numbers(of);
            var value = InConstant(() => Bind(of, bare switch { Bare.Whole => Ty.I64, Bare.Fraction => Ty.Fixed64, Bare.Typed => null }));
            if (value.Type.IsUnknown || value is Literal { Type: var kind } && kind == Ty.Bool && of.Kind is SyntaxKind.Name or SyntaxKind.Select) return value;
            // A text, or a struct with one, is a constant like a number: its bytes lie in the module.
            if (value.Type is { HoldsView: true, IsConstant: true } && IsConstant(value)) return value;
            // A formula of typed constants alone has their type: `const stub_block = page`, `const in_page = page - 1`.
            if (bare == Bare.Typed && value.Type is Ty.Plain { Type.IsVector: false } typed && Exactly(of) is null) return ConstantExpression(of, typed.Bare, $"constant `{name}`");
            type = value.Type;
        }
        // Other views (T015).
        if (type.HoldsView) {
            return Bad("T015", of.Span, new($"Constant `{name}` cannot hold a string literal") {
                Note = "A string literal has byte view type `[u8]`, and constants cannot hold addresses or views.",
                Help = $"Return the string from a function, or bind `let {name} = {of.Text}` inside a function.",
            }, new Edit(s.Span, $"fn {name}() -> {type} {{ return {of.Text} }}"));
        }
        return Bad("S001", s.Token(TokenKind.Assign)!.Value.Span, new("Expected `:`, found `=`") {
            Note = "Only untyped numeric expressions and booleans can omit a constant's type.",
            Help = $"Add a type annotation, such as `const {name}: {type}`.",
        }, StandAt(s.Declared!.Value.Span.End, $": {type}"));
    }

    /// <summary>Evaluates an untyped numeric expression exactly, or returns null. Integer operands divide with truncation.</summary>
    Ty.Exact? Valued(Syntax s) {
        static Ty.Exact Of(BigInteger n, BigInteger d, bool whole) => BigInteger.GreatestCommonDivisor(n, d) * d.Sign is var g ? new(n / g, d / g, whole) : null!;
        switch (s.Kind) {
            case SyntaxKind.Name or SyntaxKind.Select:
                return Known(s);
            case SyntaxKind.Number when Numbers(s) == Bare.Whole:
                if (s.Letter is { } letter) return int.TryParse(letter, out var code) ? Of(code, 1, true) : null;
                return s.Text.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? BigInteger.TryParse("0" + s.Text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var h) && h.GetBitLength() <= Range.MostWidth ? Of(h, 1, true) : null
                    : s.Text.Length <= MostDigits && BigInteger.TryParse(s.Text, CultureInfo.InvariantCulture, out var n) ? Of(n, 1, true) : null;
            case SyntaxKind.Number when Numbers(s) == Bare.Fraction: {
                var places = s.Text.Length - s.Text.IndexOf('.') - 1;
                return s.Text.Length <= 80 && BigInteger.TryParse(s.Text.Replace(".", ""), CultureInfo.InvariantCulture, out var over) ? Of(over, BigInteger.Pow(10, places), false) with { Long = places > 9 } : null;
            }
            case SyntaxKind.Group when s.Nodes.Count == 1:
                return Valued(s.Nodes[0]);
            case SyntaxKind.Unary when s.Nodes.Count == 1 && s.Operator is { Kind: TokenKind.Minus }:
                return Valued(s.Nodes[0]) is { } minus ? minus with { Over = -minus.Over } : null;
            case SyntaxKind.Binary when s.Nodes.Count == 2 && s.Operator is { } op && ArithOf(op.Kind) is { } arith && !s.Has("and") && !s.Has("or") && !Doubled(s) && Valued(s.Nodes[0]) is { Long: false } x && Valued(s.Nodes[1]) is { Long: false } y: {
                var (a, b, whole) = (x.Over, y.Over, x.Whole && y.Whole);
                return arith switch {
                    Arith.Add => Of(a * y.Under + b * x.Under, x.Under * y.Under, whole), Arith.Sub => Of(a * y.Under - b * x.Under, x.Under * y.Under, whole),
                    Arith.Mul => Of(a * b, x.Under * y.Under, whole), Arith.Div or Arith.Rem when b.IsZero => null,
                    Arith.Div when !whole => Of(a * y.Under, b * x.Under, false),
                    Arith.Rem or Arith.And or Arith.Or or Arith.Xor or Arith.Shl or Arith.Shr when !whole => null,
                    Arith.Div => Of(BigInteger.Divide(a, b), 1, true), Arith.Rem => Of(BigInteger.Remainder(a, b), 1, true),
                    Arith.And => Of(a & b, 1, true), Arith.Or => Of(a | b, 1, true), Arith.Xor => Of(a ^ b, 1, true),
                    Arith.Shl when b >= 0 && b < Range.MostWidth => Of(a << (int)b, 1, true), Arith.Shr when b >= 0 && b < Range.MostWidth => Of(a >> (int)b, 1, true),
                    Arith.Shl or Arith.Shr or Arith.Min or Arith.Max or Arith.Rotl or Arith.Rotr => null,
                };
            }
            case SyntaxKind.Invoke when IsTableLength(s):
                return Call(s, null) is Literal { Range.Low: var rows } ? Of(rows, 1, true) : null;
            case SyntaxKind.Invoke when EndOf(s) is not null:
                return Call(s, null) is Literal { Range.Low: var end } ? Of(end, 1, true) : null;
            case SyntaxKind.Invoke when s.Nodes.Count > 0 && s.Nodes[0] is { Kind: SyntaxKind.Name, Text: "bits" }:
                return Call(s, Ty.I32) is Literal { Range.Low: var width } ? Of(width, 1, true) : null;
            case SyntaxKind.Invoke when s.Nodes.Count > 0 && s.Nodes[0] is { Kind: SyntaxKind.Name, Text: "min" or "max" or "abs" or "clamp" } name && Numbers(s) != Bare.Typed: {
                var all = ArgumentsOf(s).Select(p => p.Name is null ? Valued(p.Value) : null).ToArray();
                if (all.Any(p => p is null or { Long: true })) return null;
                static bool Less(Ty.Exact p, Ty.Exact q) => p.Over * q.Under < q.Over * p.Under;
                var chosen = (name.Text, all) switch {
                    ("min", [{ } p, { } q]) => Less(q, p) ? q : p, ("max", [{ } p, { } q]) => Less(p, q) ? q : p, ("abs", [{ } p]) => p with { Over = BigInteger.Abs(p.Over) },
                    ("clamp", [{ } p, { } low, { } high]) when !Less(high, low) => Less(p, low) ? low : Less(high, p) ? high : p, _ => null,
                };
                return chosen is null ? null : chosen with { Whole = all.All(p => p!.Whole) };
            }
            default: return null;
        }
    }

    /// <summary>Evaluates an untyped integer expression exactly, or returns null.</summary>
    BigInteger? Exactly(Syntax s) => Valued(s) is { Whole: true } v ? v.Over : null;

    /// <summary>Returns the first untyped integer division that drops a remainder, or the constant that holds one.</summary>
    Syntax? Lossy(Syntax s) {
        if (Known(s) is { } k) return k.Cure.Length > 0 ? s : null;
        if (s is { Kind: SyntaxKind.Binary, Operator.Kind: TokenKind.Slash, Nodes: [var l, var r] } && Exactly(l) is { } a && Exactly(r) is { IsZero: false } b && !(a % b).IsZero) return s;
        foreach (var part in s.Nodes) {
            if (Lossy(part) is { } lost) return lost;
        }
        return null;
    }

    static bool IsDecimal(Syntax x) => x.TakesSuffix && !x.Text.StartsWith("0x", StringComparison.OrdinalIgnoreCase);

    /// <summary>Returns a rewritten declaration that preserves the fraction when <paramref name="of"/> truncates integer division, or an empty string.</summary>
    string Cured(string name, Syntax of) {
        if (Lossy(of) is not { } lost) return "";
        if (Known(lost) is { } k) return k.Cure;
        var (l, r, text, start) = (lost.Nodes[0], lost.Nodes[1], of.Text, of.Span.Start);
        return $"const {name} = {(IsDecimal(l) ? text.Insert(l.Span.End - start, ".0") : IsDecimal(r) ? text.Insert(r.Span.End - start, ".0") : text.Insert(l.Span.Start - start, "1.0 * "))}";
    }

    /// <summary>Specializes an untyped constant to <paramref name="want"/> (or the default type for its context), rounding once.</summary>
    Expr Used(Syntax s, Ty.Exact k, Ty? want) {
        if (want is { IsUnknown: true }) {
            if (Refused || IsBeside) return UnknownValue;
            want = null;
        }
        if ((want?.Pir is { IsNumeric: true } w ? w.Element : (want is null ? Alone(s) : k.Whole ? Ty.I32 : InFloats ? Ty.Float32 : Ty.Fixed64).Pir) is not { } type) return UnknownValue;
        var ty = new Ty.Plain(type);
        Expr Refuse(string code, string problem, string? note, string stand, string? help = null) {
            var said = $"`{s.Text}` is `{k.Text}`";
            var own = s.Kind == SyntaxKind.Name && constants.ContainsKey(s.Text);
            return Bad(code, s.Span, new(problem) { Note = own ? note : $"{said}.{(note is null ? "" : $" {note}")}", Help = help, Places = own ? [(constants[s.Text].Span, said)] : [] }, Stand(s.Span, stand));
        }
        if (!type.IsInt && k.Cure.Length > 0) return Refuse("T001", $"Expected `{ty}`, but `{s.Text}` is integer division", "Integer division drops the remainder.", "0", $"To keep the fraction, write `{k.Cure}`.");
        if (type.IsInt && !k.Whole) return Refuse("T003", $"Expected an integer for `{ty}`, but `{s.Text}` is a fraction", null, new Step(k.Over, k.Under).Round(1).ToString(CultureInfo.InvariantCulture));
        if (type.IsFloat) return new Literal(ty, new UInt128[] { (uint)BitConverter.SingleToInt32Bits(Single(k)) });
        var range = Range.Of(type);
        var value = type.IsInt ? k.Over : new Step(k.Over, k.Under).Round(Fixed.Scale(type.Kind));
        if (value < range.Low || value > range.High) {
            return Refuse("T002", $"Constant `{s.Text}` is outside the range of `{ty}`", $"`{ty}` holds `{Bounds.Spell(type.Kind, range.Low)}..={Bounds.Spell(type.Kind, range.High)}`.", Bounds.Spell(type.Kind, value < range.Low ? range.Low : range.High),
                type.Kind == Kind.Unit64 ? $"Use a wider type, for example `fixed64({s.Text})`." : null);
        }
        var literal = Constant(ty, value);
        return type.IsInt ? literal : k.Long ? literal with { LongNumber = s.Span } : value * k.Under == k.Over * Fixed.Scale(type.Kind) ? literal : literal with { Exact = Formula.Number(k.Over, k.Under) };
    }

    /// <summary>Rounds an exact quotient once to the nearest <c>float32</c>, ties to even.</summary>
    static float Single(Ty.Exact k) {
        // Forty bits and a sticky bit are exact in a double, so only the last conversion rounds.
        var shift = 40 - (int)(BigInteger.Abs(k.Over).GetBitLength() - k.Under.GetBitLength());
        var (over, under) = shift >= 0 ? (BigInteger.Abs(k.Over) << shift, k.Under) : (BigInteger.Abs(k.Over), k.Under << -shift);
        var q = BigInteger.DivRem(over, under, out var rest) << 1 | (rest.IsZero ? 0 : 1);
        return (float)(k.Over.Sign * Math.ScaleB((double)q, -shift - 1));
    }
}
