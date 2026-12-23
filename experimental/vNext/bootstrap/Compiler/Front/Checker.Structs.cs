using Puck.Formats;

namespace Puck.Compiler;

// Lane-parameterized structs (`struct Box { least: fixed64xN greatest: fixed64xN } where N in 2..=3`).
// Each lane count instantiates a distinct struct named `Box(3)` in layouts and interfaces.
public sealed partial class Checker {
    readonly Dictionary<string, (string Span, List<int> Counts)?> structLanes = new(StringComparer.Ordinal);

    /// <summary>Returns the lane parameter and allowed lane counts for <paramref name="s"/>, or null; reports invalid clauses once.</summary>
    (string Span, List<int> Counts)? LanesOfStruct(string name, Syntax s) {
        if (s.Kind != SyntaxKind.Struct || s.Child(SyntaxKind.Where) is not { } clause || AnyOf(s).Count > 0) {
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
                Error("T040", clause.Span, new($"Struct `{name}` accepts only a lane-count `where` clause") {
                    Help = "Write a single lane-count clause such as `where N in 2..=3`, and use `fixed64xN` on members.",
                }, Stand(clause.Span, ""));
                return null;
            }
            var span = clause.TextOf(word);
            if (Tokens.Language.Contains(span)) {
                Error("N002", word.Span, new($"Lane parameter `{span}` conflicts with a language keyword or built-in name") { Help = "Rename the lane parameter, for example to `N`." }, Stand(word.Span, "N"));
                return null;
            }
            if (!s.All(SyntaxKind.Member).Any(m => m.Nodes.Count > 0 && Spans(m.Nodes[0], span))) {
                Error("T040", clause.Span, new($"Lane parameter `{span}` is unused in struct `{name}`") {
                    Help = $"Use `fixed64x{span}` on a member, or remove the `where` clause.",
                }, Stand(clause.Span, ""));
                return null;
            }
            return Lanes(clause) is { } counts ? (span, counts) : null;
        }
        return structLanes[name] = Read();
    }

    /// <summary>Instantiates and caches struct <paramref name="name"/> for <paramref name="lanes"/> lanes (named <c>Box(3)</c>).</summary>
    Ty Instance(string name, Syntax s, string span, int lanes) {
        var key = $"{name}({lanes})";
        if (types.TryGetValue(key, out var made)) {
            return made;
        }
        if (!making.Add(key)) {
            Error("N006", s.Declared!.Value.Span, new($"Type `{key}` depends on its own definition") {
                Note = "A struct containing itself by value has no finite size.",
                Help = "Store an index instead of a recursive value.",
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

    /// <summary>Resolves a lane-instantiated type syntax such as <c>Box(3)</c>, <c>Box(N)</c>, or <c>Boxes.Box(2)</c>.</summary>
    Ty LanedType(Syntax s, Token n, string name) {
        if (GivenStruct(s) is { } given) return given;
        var count = s.Nodes[0];
        if (s.Nodes.Count > 1) {
            var one = $"{s.Text[..(count.Span.Start - s.Span.Start)]}{count.Text})";
            Error("T040", s.Nodes[1].Span, new($"`{Text(new Span(s.Span.Start, count.Span.Start - 1))}` takes one number of lanes and no more") { Help = $"Write `{one}`." }, Stand(s.Span, one));
            return Ty.Unknown;
        }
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
            Error("T040", count.Span, new($"`{name}.{called}` has no {k}-lane instantiation") { Note = $"Available instantiations: {string.Join(", ", some.Select(x => $"`{x}`"))}.", Help = $"Use one of the available lane counts, such as `{some[0]}`." }, Stand(count.Span, some[0][(called.Length + 1)..^1]));
            return Ty.Unknown;
        }
        if (!module.Declarations.TryGetValue(name, out var declared) || LanesOfStruct(name, declared) is not { } laned) {
            Error("T040", count.Span, new($"Struct `{name}` does not take a lane count") { Help = $"Write `{name}` without parentheses." }, Stand(new Span(n.Span.End, s.Span.End), ""));
            return Ty.Unknown;
        }
        if (!laned.Counts.Contains(k)) {
            Error("T040", count.Span, new($"Struct `{name}` allows `{laned.Counts[0]}..={laned.Counts[^1]}` lanes, not `{k}`") { Help = $"Pass a lane count in `{laned.Counts[0]}..={laned.Counts[^1]}`." }, Stand(count.Span, $"{laned.Counts[0]}"));
            return Ty.Unknown;
        }
        var made = Instance(name, declared, laned.Span, k);
        Noted(n.Span, made, null, Uses.Types);
        return made;
    }

    /// <summary>Constructs a lane-parameterized struct from the expected type or the unique matching lane count.</summary>
    Expr LanedBuilt(Syntax s, string name, Syntax declared, (string Span, List<int> Counts) laned, Ty? want) =>
        LanedBuilt(s, name, [.. laned.Counts.Select(k => (k, (Func<Checker, Ty>)(c => c.Instance(name, declared, laned.Span, k))))], want);

    /// <summary>Constructs an imported lane-parameterized struct from its interface instantiations (<c>Box(2)</c>, <c>Box(3)</c>).</summary>
    Expr? LanedBuilt(Syntax s, string name, IEnumerable<Ty> types, Ty? want) {
        var versions = types.OfType<Ty.Record>().Select(r => (Record: r, Lanes: r.Name.StartsWith(name + "(", StringComparison.Ordinal) && r.Name.EndsWith(')')
            && int.TryParse(r.Name[(name.Length + 1)..^1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var k) ? k : 0))
            .Where(v => v.Lanes > 0).OrderBy(v => v.Lanes).ToList();
        return versions.Count == 0 ? null : LanedBuilt(s, name, [.. versions.Select(v => (v.Lanes, (Func<Checker, Ty>)(_ => v.Record)))], want);
    }

    Expr LanedBuilt(Syntax s, string name, IReadOnlyList<(int Lanes, Func<Checker, Ty> Of)> versions, Ty? want) {
        if (want is Ty.Record asked && versions.FirstOrDefault(v => v.Of(this) is Ty.Record r && r.Name == asked.Name) is { Of: not null } meant) {
            return TypeCall(s, meant.Of(this));
        }
        var fits = versions.Where(v => Quiet() is var q && q.TypeCall(s, v.Of(q)) is { Type.IsUnknown: false } && !q.diagnostics.Any).ToList();
        if (fits is [var one]) {
            return TypeCall(s, one.Of(this));
        }
        var counts = versions.Select(v => v.Lanes).ToList();
        // Suggest annotating the first member whose type varies with the lane count to disambiguate.
        var pick = fits.Count > 0 ? fits[0] : versions[0];
        var (first, second) = (versions[0].Of(this) as Ty.Record, versions[^1].Of(this) as Ty.Record);
        var told = first?.Members.Zip(second!.Members).Where(p => p.First.Type != p.Second.Type).Select(p => p.First.Name).FirstOrDefault();
        var chosenType = told is null ? null : (pick.Of(this) as Ty.Record)?.Members.First(m => m.Name == told).Type;
        var inside = s.Text[(s.Text.IndexOf('(') + 1)..s.Text.LastIndexOf(')')].Trim();
        var edit = told is null || chosenType is null || first is { Positional: true } || ArgumentsOf(s).Any(a => a.Name == told) ? Stand(s.Span, s.Text)
            : Stand(s.Span, $"{s.Nodes[0].Text}({told} = {chosenType}(0){(inside.Length > 0 ? ", " + inside : "")})");
        var said = fits.Select(v => $"{name}({v.Lanes})").ToList();
        return Bad("T041", s.Nodes[0].Span, fits.Count == 0 ? new($"No lane count of `{name}` matches these member values") {
            Note = $"`{name}` allows `{counts[0]}..={counts[^1]}` lanes.",
            Help = "Match all member vector lane counts to a supported lane count.",
        } : new($"Cannot infer the lane count of `{name}` from its members") {
            Note = $"Matching types: {string.Join(", ", said.Select(x => $"`{x}`"))}.",
            Help = $"Pass a vector with an explicit lane count, or annotate the binding (for example `let b: {said[0]} = ...`).",
        }, edit);
    }
}
