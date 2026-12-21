using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

// Populations: `[T; ..=N]` in `state`, the names of their members, and what can be done with them (`spec/lang.md` §6). All of it becomes
// reads and writes of memory and calls of `Populations` in std, which keeps the places.
public sealed partial class Checker {
    /// <summary>The module of std that keeps the places of populations. A module with a population imports it without saying so.</summary>
    internal const string PlacesIn = "Populations";
    const string MemberName = "Id";

    /// <summary>Whether a type is written as a population's: <c>[T; ..=N]</c>, or with the end that would leave N out.</summary>
    static bool IsPopulation(Syntax type) => type.Kind == SyntaxKind.ArrayType && (type.Token(TokenKind.Inclusive) ?? type.Token(TokenKind.Range)) is not null;

    /// <summary>The state fields of a module that are written as populations.</summary>
    static IEnumerable<Syntax> PopulationsOf(Syntax module) => module.All(SyntaxKind.State).SelectMany(s => s.All(SyntaxKind.Field)).Where(f => f.Nodes is [var type, ..] && IsPopulation(type));

    static Syntax? PopulationIn(Syntax module, string field) => PopulationsOf(module).Select(f => (Syntax?)f).FirstOrDefault(f => f!.Value.Token(TokenKind.Name) is { } n && f.Value.TextOf(n) == field);

    /// <summary>The type of a field of `state`, which alone can be a population.</summary>
    Ty InState(Syntax field) => IsPopulation(field.Nodes[0]) ? Populated(field.Nodes[0], NameOf(field, 0) ?? "") : Stored(field.Nodes[0], field: true);

    /// <summary>Resolves the type of the state field <paramref name="name"/>, which is written as a population's.</summary>
    Ty Populated(Syntax s, string name) {
        if (s.Token(TokenKind.Range) is { } open) {
            Error("T048", s.Span, new("The number of members of a population is its largest") {
                Help = "Use `..=`, which includes the end.",
            }, Insert(open.End, "="));
            return Ty.Unknown;
        }
        if (doors.To(PlacesIn) is null) {
            Error("N004", s.Span, new($"A population needs the module `{PlacesIn}` of std") {
                Help = "Pass its folder on the command line (for example `puckc check mine src/std`).",
            }, Stand(s.Span, "u32"));
            return Ty.Unknown;
        }
        var element = Stored(s.Nodes[0], field: true);
        var count = Whole(s.Nodes[1], "the number of members");
        if (element.IsUnknown || element.IsBroken || count is not { } most) {
            return Ty.Unknown;
        }
        if (!element.IsKept) {
            Error("T048", s.Nodes[0].Span, new($"A member of a population cannot be `{element}`") {
                Note = "A member is added as a value: a number, a vector, an enum, or a struct without arrays.",
                Help = "Keep arrays beside the population, with one row for each place.",
            }, Stand(s.Nodes[0].Span, "u32"));
            return Ty.Unknown;
        }
        if (most > MostMembers) {
            Error("R008", s.Nodes[1].Span, new($"A population has at most {MostMembers} members") { Help = $"Use `..={MostMembers}` or less." }, Stand(s.Nodes[1].Span, $"{MostMembers}"));
            return Ty.Unknown;
        }
        return new Ty.Population(name, element, (int)most);
    }

    /// <summary>The largest population: a loop over it turns once for each place, and that is a loop's limit without `bound`.</summary>
    const int MostMembers = 1 << 20;

    // ---- where its parts lie

    static long OffsetIn(Ty.Population p, int part) => Measure.Struct((StructType)p.InMemory(), LayoutRule.State).Offsets[part];
    static Expr Occupancy(MemoryRead at, Ty.Population p, bool writes) => View(new Ty.View(Ty.U64, writes), at.At, Constant(Ty.U64, p.Rows));
    static Expr Generation(MemoryRead at, Ty.Population p, bool writes) => View(new Ty.View(Ty.U32, writes), Past(at.At, OffsetIn(p, 1)), Constant(Ty.U64, p.Count));
    static Expr GenerationOf(MemoryRead at, Ty.Population p, Expr place) => new MemoryRead(Ty.U32, new Advance(Past(at.At, OffsetIn(p, 1)), place, 4)) { Viewed = true };
    static Expr MemberAt(MemoryRead at, Ty.Population p, Expr place) => new Advance(Past(at.At, OffsetIn(p, 2)), place, new Ty.View(p.Element, false).Stride);

    /// <summary>The population that an expression names, bound without a trace, or null.</summary>
    Ty.Population? PopulationAt(Syntax s) => s.Kind is SyntaxKind.Name or SyntaxKind.Select && Quiet().BindPlace(s, null).Type is Ty.Population p ? p : null;

    /// <summary>Calls a function of <see cref="PlacesIn"/>.</summary>
    Invoke Placing(string function, Syntax s, params Expr[] args) {
        var export = doors.To(PlacesIn)!.Function(function)!;
        var symbol = new ExternalSymbol($"{PlacesIn}.{export.Name}", Convention.Puck, PlacesIn, export.Name, null, export.Parameters, export.Result, false, export.Effect, default) { OutsideGpu = export.OutsideGpu };
        Use(symbol);
        current.OutsideCalls.Add((symbol, s.Span));
        current.Effect |= export.Effect;
        return Told(new Invoke(new Callee.Outside(symbol), args), s);
    }

    // ---- what is done with it

    /// <summary>The member of a population that a name names, as a place. It may be gone, so this takes the enclosing `else` where it is.</summary>
    Expr MemberOf(Syntax s, MemoryRead at, Ty.Population p) {
        asked = true;
        var id = Fit(s.Nodes[1], Ty.Population.Id(p.Field));
        if (id.Type.IsUnknown) {
            return UnknownValue;
        }
        if (failing is null || ahead is null) {
            return Bad("T048", s.Span, new($"`{s.Text}` may be gone") {
                Note = $"A name of a member of `{s.Nodes[0].Text}` stays when the member is removed.",
                Help = "Add `else { ... }`, or use `if let`.",
            }, Stand(s.Span, Zero(p.Element)));
        }
        var (store, name) = Keep(id);
        ahead.Add(store);
        var place = Part(name, Ty.U32, 0, 1, -1);
        Fail(new Comparison(Cmp.Lt, place, Constant(Ty.U32, p.Count)));
        Fail(Placing("lives", s, Occupancy(at, p, false), Generation(at, p, false), place, Part(name, Ty.U32, 1, 1, -1)));
        return Through(p.Element, MemberAt(at, p, place), at.Only) is MemoryRead member ? member with { Of = p } : UnknownValue;
    }

    /// <summary>`flock.count`, or what the name of a population does not have.</summary>
    Expr CountOf(MemoryRead at, Ty.Population p, string name, Span span, Span all) => name == "count" ? Placing("count", current.Syntax, Occupancy(at, p, false)) with { Range = new(0, p.Count) }
        : Bad("N010", span, new($"A population has no `{name}`") {
            Name = name, Note = "It has `add(...)`, `remove(...)`, `count` and the type `Id`.",
        }, Stand(all, "0"));

    /// <summary>`flock.add(member)` and `flock.remove(id)`, or null for any other call. As a statement the answer may be left out.</summary>
    Expr? Peopled(Syntax s, Syntax callee, string name, bool statement = false) {
        if (name is not ("add" or "remove") || PopulationAt(callee.Nodes[0]) is null) {
            return null;
        }
        if (BindPlace(callee.Nodes[0], null, writable: true) is not MemoryRead { Type: Ty.Population p } at) {
            return UnknownValue;
        }
        if (at.Only) {
            return Bad("N011", s.Span, new($"Cannot change `{callee.Nodes[0].Text}` here, because it is only read") { Help = "Change it in the module whose state holds it." }, Stand(s.Span, ""));
        }
        if (!Counted(s, callee.Text, 1) || !ByName(s, callee.Text, null)) {
            return UnknownValue;
        }
        var given = Unwrapped(() => Fit(ArgumentsOf(s)[0].Value, name == "add" ? p.Element : Ty.Population.Id(p.Field)));
        if (given.Type.IsUnknown) {
            return UnknownValue;
        }
        var (first, value) = Keep(given);
        return name == "add" ? Added(s, at, p, first, value) : Removed(s, at, p, first, value);
    }

    Expr Added(Syntax s, MemoryRead at, Ty.Population p, Statement first, Read member) {
        var (take, taken) = Keep(Placing("take", s, Occupancy(at, p, true), Generation(at, p, true)));
        var (there, place) = Answer(taken, (Ty.Maybe)taken.Type);
        var (none, generation) = Keep(Constant(Ty.U32, 0));
        Statement[] steps = [
            first, take, none,
            new Branch(there, new Statement[] { new Store(generation.Place, GenerationOf(at, p, place)), new MemoryWrite(p.Element, MemberAt(at, p, place), member) }, Seq<Statement>.Empty),
        ];
        flow.Wrote();
        flow.Know(generation.Place, Range.Of(PType.U32));
        return new Sequence(steps, new Build(new Ty.Maybe(Ty.Population.Id(p.Field)), new Expr[] { place, generation, there }));
    }

    Expr Removed(Syntax s, MemoryRead at, Ty.Population p, Statement first, Read id) {
        var (place, of) = (Part(id, Ty.U32, 0, 1, -1), Part(id, Ty.U32, 1, 1, -1));
        var stride = new Ty.View(p.Element, false).Stride;
        var (ask, there) = Keep(Placing("lives", s, Occupancy(at, p, false), Generation(at, p, false), place, of));
        var leave = Placing("leave", s, Occupancy(at, p, true), place, View(new Ty.View(Byte, true), MemberAt(at, p, place), Constant(Ty.U64, stride)));
        ends = true;
        return new Sequence(new Statement[] { first, ask, new Branch(there, new Statement[] { new Do(leave) { Overwrites = p } }, Seq<Statement>.Empty) }, there);
    }
}
