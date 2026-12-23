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

/// <summary>The references of a module.</summary>
static class References {
    /// <summary>Returns <paramref name="notes"/> by their places, each with the declaration that it stands in.</summary>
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
