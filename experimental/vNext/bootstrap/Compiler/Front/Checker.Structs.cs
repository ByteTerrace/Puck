using Puck.Formats;

namespace Puck.Compiler;

// A struct may have a number of lanes and nothing else open: `struct Box { least: fixed64xN greatest: fixed64xN } where N in 2..=3`.
// Each number is a struct of its own, named `Box(3)` in layouts and interfaces, so saves and edits treat it as any other.
public sealed partial class Checker {
    readonly Dictionary<string, (string Span, List<int> Counts)?> structLanes = new(StringComparer.Ordinal);

    /// <summary>The lane parameter of a struct that has one and the numbers it allows, or null. Reports a wrong clause once.</summary>
    (string Span, List<int> Counts)? LanesOfStruct(string name, Syntax s) {
        if (s.Kind != SyntaxKind.Struct || s.Child(SyntaxKind.Where) is not { } clause) {
            return null;
        }
        if (structLanes.TryGetValue(name, out var known)) {
            return known;
        }
        (string, List<int>)? Read() {
            var clauses = s.All(SyntaxKind.Where).ToList();
            if (ParameterOf(clause) is not { } word || clause.Nodes.Count == 0) {
                return null;
            }
            if (clauses.Count > 1 || clause.Token(TokenKind.Range) is null && clause.Token(TokenKind.Inclusive) is null) {
                Error("T040", clause.Span, new($"Struct `{name}` may have a number of lanes and nothing else open") {
                    Help = "Write one clause such as `where N in 2..=3`, and `fixed64xN` for its members.",
                }, Stand(clause.Span, ""));
                return null;
            }
            var span = clause.TextOf(word);
            if (Language.Contains(span)) {
                Error("N002", word.Span, new($"Lane parameter `{span}` conflicts with an existing name") { Help = "Rename the parameter, for example to `N`." }, Stand(word.Span, "N"));
                return null;
            }
            if (!s.All(SyntaxKind.Member).Any(m => m.Nodes.Count > 0 && Spans(m.Nodes[0], span))) {
                Error("T040", clause.Span, new($"Lane parameter `{span}` does not appear in struct `{name}`") {
                    Help = $"Write `fixed64x{span}` for a member of `{span}` lanes, or remove the clause.",
                }, Stand(clause.Span, ""));
                return null;
            }
            return Lanes(clause) is { } counts ? (span, counts) : null;
        }
        return structLanes[name] = Read();
    }

    /// <summary>The struct <paramref name="name"/> for <paramref name="lanes"/> lanes, made once and named <c>Box(3)</c>.</summary>
    Ty Instance(string name, Syntax s, string span, int lanes) {
        var key = $"{name}({lanes})";
        if (types.TryGetValue(key, out var made)) {
            return made;
        }
        if (!making.Add(key)) {
            Error("N006", s.Declared!.Value.Span, new($"Type `{key}` depends on its own definition") {
                Note = "A type containing itself by value would have no finite size.",
            }, Stand(s.Declared!.Value.Span, name));
            return Ty.Unknown;
        }
        var saved = chosen;
        chosen = new Chosen("", Kind.Fixed64, span, lanes);
        made = Struct(s, key);
        chosen = saved;
        making.Remove(key);
        return types[key] = made;
    }

    /// <summary>Resolves a type written with its lanes, as <c>Box(3)</c>, <c>Box(N)</c> or <c>Boxes.Box(2)</c>.</summary>
    Ty LanedType(Syntax s, Token n, string name) {
        var count = s.Nodes[0];
        int? lanes = count.Kind == SyntaxKind.Name && chosen is { Span.Length: > 0 } c && c.Span == count.Text ? c.Lanes
            : Whole(count, "a number of lanes") is { } whole ? (int)Math.Min(whole, int.MaxValue) : null;
        if (lanes is not { } k) {
            return Ty.Unknown;
        }
        if (s.Token(TokenKind.Dot) is not null) {
            if (Imported(name, n.Span, Stand(s.Span, "ptr")) is not { } face || s.Token(TokenKind.Name, 1) is not { } member) {
                return Ty.Unknown;
            }
            var called = s.TextOf(member);
            Noted(member.Span, name, called, null, Uses.Types);
            if (face.Type($"{called}({k})") is { } found) {
                return found;
            }
            var some = face.Types.OfType<Ty.Record>().Where(r => r.Name.StartsWith(called + "(", StringComparison.Ordinal)).Select(r => r.Name).Order(StringComparer.Ordinal).ToList();
            if (some.Count == 0) {
                return NotExported(face, called, member.Span, "type", Stand(s.Span, "ptr")).Type;
            }
            Error("T040", count.Span, new($"`{name}.{called}` has no version of {k} lanes") { Note = $"It has {string.Join(", ", some.Select(x => $"`{x}`"))}." }, Stand(count.Span, some[0][(called.Length + 1)..^1]));
            return Ty.Unknown;
        }
        if (!module.Declarations.TryGetValue(name, out var declared) || LanesOfStruct(name, declared) is not { } laned) {
            Error("T040", count.Span, new($"`{name}` takes no number of lanes") { Help = $"Write `{name}` alone." }, Stand(new Span(n.Span.End, s.Span.End), ""));
            return Ty.Unknown;
        }
        if (!laned.Counts.Contains(k)) {
            Error("T040", count.Span, new($"`{name}` has {laned.Counts[0]}..={laned.Counts[^1]} lanes, not {k}"), Stand(count.Span, $"{laned.Counts[0]}"));
            return Ty.Unknown;
        }
        var made = Instance(name, declared, laned.Span, k);
        Noted(n.Span, made, null, Uses.Types);
        return made;
    }

    /// <summary>Builds a struct with lanes from its members: the expected type, or the one number of lanes whose members take the arguments.</summary>
    Expr LanedBuilt(Syntax s, string name, Syntax declared, (string Span, List<int> Counts) laned, Ty? want) {
        var called = laned.Counts.Select(k => $"{name}({k})").ToList();
        if (want is Ty.Record { Name: var asked } && called.Contains(asked)) {
            return TypeCall(s, Instance(name, declared, laned.Span, int.Parse(asked[(name.Length + 1)..^1], System.Globalization.CultureInfo.InvariantCulture)));
        }
        var fits = laned.Counts.Where(k => Quiet() is var q && q.TypeCall(s, q.Instance(name, declared, laned.Span, k)) is { Type.IsUnknown: false } && !q.diagnostics.Any).ToList();
        if (fits is [var one]) {
            return TypeCall(s, Instance(name, declared, laned.Span, one));
        }
        // Propose giving the first member with lanes a value of them, which tells the lanes.
        var k = fits.Count > 0 ? fits[0] : laned.Counts[0];
        var told = declared.All(SyntaxKind.Member).Where(m => m.Nodes.Count > 0 && m.Nodes[0].Kind == SyntaxKind.NamedType && Spans(m.Nodes[0], laned.Span)).Select(m => (Name: NameOf(m, 0), Type: m.Nodes[0].Text)).FirstOrDefault(m => m.Name is not null && m.Type.EndsWith("x" + laned.Span, StringComparison.Ordinal));
        var inside = s.Text[(s.Text.IndexOf('(') + 1)..s.Text.LastIndexOf(')')].Trim();
        var edit = told.Name is null || ArgumentsOf(s).Any(a => a.Name == told.Name) ? Stand(s.Span, $"{name}({inside})")
            : Stand(s.Span, $"{s.Nodes[0].Text}({told.Name} = {told.Type[..^laned.Span.Length]}{k}(0){(inside.Length > 0 ? ", " + inside : "")})");
        return Bad("T041", s.Nodes[0].Span, fits.Count == 0 ? new($"No number of lanes of `{name}` takes these members") {
            Note = $"`{name}` has {laned.Counts[0]}..={laned.Counts[^1]} lanes.",
        } : new($"Cannot tell the lanes of `{name}` from its members") {
            Note = $"It could have {string.Join(" or ", fits)}.",
            Help = $"Give a member a vector of known lanes, or bind it with a type, as in `let b: {name}({fits[0]}) = ...`.",
        }, edit);
    }
}
