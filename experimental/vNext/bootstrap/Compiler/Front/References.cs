namespace Puck.Compiler;

/// <summary>What code does with a name that another item declares.</summary>
public enum Uses : byte { Calls, Addresses, Reads, Writes, Types, Mentions }

/// <summary>
/// A name where it stands in a module: the item it stands in, and what it is of. <paramref name="Module"/> is empty for this module's own and
/// <c>host</c> for the HostTable's entries; a field of the state is a member of <c>state</c>. For a local or a parameter it is <c>local</c>, the name is where the
/// source declares it, and the member what it is called.
/// </summary>
public readonly record struct Reference(string Owner, string Module, string Name, string? Member, Uses Use, Span At);

public sealed partial class Checker {
    /// <summary>Each name as it was resolved, by its place: so once, however often what holds it is read.</summary>
    readonly Dictionary<Span, Reference> notes = [];

    /// <param name="home">The module that declares it, empty for this one; null for what the language has.</param>
    void Noted(Span at, string? home, string name, string? member, Uses use) {
        if (home is not null && at.Length > 0) {
            notes.TryAdd(at, new("", home, name, member, use, at));
        }
    }

    void Noted(Span at, Ty type, string? member, Uses use) {
        var (home, name) = type switch { Ty.Record r => (r.Home, r.Name), Ty.Enum e => (e.Home, e.Name), _ => (null, "") };
        Noted(at, home, name, member, use);
    }

    /// <summary>A place that was read to be found is written, or its address taken: the last name on the way to it, past indexes and a vector's lanes.</summary>
    void Turned(Syntax place, Uses use) {
        for (var s = place; ; s = s.Nodes[0]) {
            var at = s.Kind == SyntaxKind.Select && s.Token(TokenKind.Name) is { } member ? member.Span : s.Span;
            if (notes.TryGetValue(at, out var note) && note.Use != Uses.Types) {
                notes[at] = note with { Use = use };
                return;
            }
            if (s.Kind is not (SyntaxKind.Select or SyntaxKind.Element or SyntaxKind.Part or SyntaxKind.Group) || s.Nodes.Count == 0) {
                return;
            }
        }
    }

    /// <summary>The names with the item each stands in, in the order of the source.</summary>
    Reference[] Owned() {
        var items = module.Syntax.Nodes.SelectMany(n => n.Kind == SyntaxKind.Foreign ? n.Nodes : [n]).Select(n => (n.Span, Name: n.Kind switch {
            SyntaxKind.Begin => "begin", SyntaxKind.Tick => "tick", SyntaxKind.Migrate => "migrate", SyntaxKind.Entry => "entry", SyntaxKind.State => "state",
            _ => n.Declared is { } d ? n.TextOf(d) : "",
        })).ToArray();
        var at = 0;
        return [.. notes.Values.OrderBy(n => n.At.Start).Select(n => {
            while (at + 1 < items.Length && items[at + 1].Span.Start <= n.At.Start) {
                at++;
            }
            return n with { Owner = items[at].Name };
        })];
    }
}
