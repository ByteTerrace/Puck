namespace Puck.Compiler;

/// <summary>Describes how code uses a declared name, or that a comment links to it.</summary>
public enum Uses : byte { Calls, Addresses, Reads, Writes, Types, Links }

/// <summary>
/// Records a resolved name reference inside a module.
/// </summary>
/// <remarks>
/// <paramref name="Module"/> is empty for this module's own declarations and <c>host</c> for <c>HostTable</c> entries;
/// a state field is recorded as a member of <c>state</c>. For a local variable or parameter, <paramref name="Module"/>
/// is <c>local</c>, <paramref name="Name"/> is its declaration offset, and <paramref name="Member"/> is its identifier.
/// Of a link each name is a reference of its own, and that of a module has an empty <paramref name="Name"/>.
/// </remarks>
public readonly record struct Reference(string Owner, string Module, string Name, string? Member, Uses Use, Span At);

public sealed partial class Checker {
    /// <summary>Stores each resolved reference once by source span, even if the enclosing syntax is inspected multiple times.</summary>
    readonly Dictionary<Span, Reference> notes = [];

    /// <summary>Records a resolved name reference at <paramref name="at"/> if not already recorded, as it is declared: <c>Box</c> for <c>Box(2)</c>, and <c>sincos</c> for its second body.</summary>
    /// <param name="home">The declaring module name, empty for this module, or null for language built-ins.</param>
    void Noted(Span at, string? home, string name, string? member, Uses use) {
        if (home is not null && at.Length > 0) {
            notes.TryAdd(at, new("", home, name.Split([Pir.Function.Made, "("], StringSplitOptions.None)[0], member, use, at));
        }
    }

    void Noted(Span at, Ty type, string? member, Uses use) {
        // A script lies in its struct as a member, and is declared by itself.
        if (member is not null && type is Ty.Record { Home: { } its } of && of.Find(member) is >= 0 and var i && ScriptSymbol.Is(of.Members[i].Type)) {
            Noted(at, its, member, null, use);
            return;
        }
        // The name of a member of a population has parts, and the answer of a script is its own: nothing in the source declares them. What `open.question` has are the parameters of `open`.
        if (ScriptSymbol.Is(type) || type is Ty.Record { Name: var own } && own.Contains('.') && !own.EndsWith(".question", StringComparison.Ordinal)) return;
        var (home, name) = type switch { Ty.Record r => (r.Home, r.Name), Ty.Enum e => (e.Home, e.Name), _ => (null, "") };
        Noted(at, home, name, member, use);
    }

    /// <summary>Marks the last recorded non-type name on the path to <paramref name="place"/> as written or addressed, skipping indices and lanes.</summary>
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

    /// <summary>Returns all recorded references with their enclosing declaration name, ordered by source position.</summary>
    Reference[] Owned() => Owned(module.Syntax, notes.Values);

    internal static Reference[] Owned(Syntax module, IEnumerable<Reference> notes) {
        var items = module.Nodes.SelectMany(n => n.Kind == SyntaxKind.Foreign ? n.Nodes : [n]).Select(n => (n.Span, Name: n.Titled)).ToArray();
        var at = 0;
        return [.. notes.OrderBy(n => n.At.Start).Select(n => {
            while (at + 1 < items.Length && items[at + 1].Span.Start <= n.At.Start) {
                at++;
            }
            return n with { Owner = items[at].Name };
        })];
    }
}
