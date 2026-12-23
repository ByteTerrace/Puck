namespace Puck.Compiler;

// What to write in place of an assignment to a name that holds a copy. In `for u in units { u.hp -= 1 }` a `var` would pass the check and change no
// member, so the message names what `u` was copied from and how that is written.
public sealed partial class Checker {
    /// <summary>Says what a name is that a loop or a <c>let</c> gave: null for a value that was worked out, which only a <c>var</c> can change.</summary>
    /// <param name="v">The name.</param>
    /// <param name="part">What the program writes after the name, such as <c>.hp</c>, or nothing. Null if it wants a reference to it.</param>
    /// <returns>What the name is, how to write where it came from, how to change the copy alone, and an edit where one does the first.</returns>
    (string What, string There, string Here, Edit[] Edits)? CopyOf(Variable v, string? part) {
        if (v.Kind != VariableKind.Local || v.Mutable || v.Span.Length == 0 || Binder(v.Span) is not { } made) return null;
        var here = $"copy `{v.Name}` into a `var`";
        if (made.Kind == SyntaxKind.For) {
            if (made.Nodes.FirstOrDefault(x => x.Kind != SyntaxKind.Where) is not { Tree: not null } over || made.Nodes.Count(x => x.Kind != SyntaxKind.Where) != 2) {
                return ($"the counter of a `for` loop", $"The range alone says which numbers `{v.Name}` takes. Skip one with `continue`, or count in a `var` with a `while` loop", here, []);
            }
            if (over.Kind == SyntaxKind.Unary || TypeThere(over) is not { } home) return null;
            var head = Text(new Span(made.Span.Start, over.Span.Start));
            if (home is Ty.Population { Element: var each }) {
                if (each is not Ty.Record) {
                    var id = made.Token(TokenKind.OpenParen) is { } open && open.Start < over.Span.Start ? made.TextOf(made.Token(TokenKind.Name, 1)!.Value) : null;
                    return ($"a copy of a member of `{over.Text}`", $"{FirstGive(over)}{(id is null ? $"Write `for (id, {v.Name}) in {over.Text}` and assign" : "Assign")} `{over.Text}[{id ?? "id"}] = ... else {{ continue }}`", here, []);
                }
                return ($"a copy of a member of `{over.Text}`", $"{FirstGive(over)}Write `{head}&{over.Text}` to change the members", here, CanWrite(over) ? [Insert(over.Span.Start, "&")] : []);
            }
            return ($"a copy of an element of `{over.Text}`", Tabled(over) ? "" : $"{FirstGive(over)}Count with `for i in 0..length({over.Text})` and {(part is null ? $"pass `&{over.Text}[i]`" : $"assign `{over.Text}[i]{part}`")}", here, []);
        }
        if (made.Kind != SyntaxKind.Let || made.Child(SyntaxKind.Bindings) is not null || Right(made) is not { } value) return null;
        var first = FirstGive(value);
        if (first.Length == 0 && !CanWrite(value)) return null;
        // An `if let` has no form with `var`.
        var start = made.Span.Start - 3;
        var asks = start >= 0 && Text(new Span(start, made.Span.Start)) == "if ";
        var only = asks ? here : $"declare `{v.Name}` with `var`";
        var what = $"a copy of `{value.Text}`";
        if (value.Kind == SyntaxKind.Element && v.Type is Ty.Record or Ty.View { One: true } && TypeThere(value.Nodes[0]) is Ty.Population or Ty.Array or Ty.View) {
            return (what, $"{first}Write `{(asks ? "if " : "")}{Text(new Span(made.Span.Start, value.Span.Start))}&{value.Text}` to change it where it lies", only, first.Length == 0 ? [Insert(value.Span.Start, "&")] : []);
        }
        return part is null ? null : TypeThere(value) is Ty.Enum { Optional: true }
            ? (what, $"Copy `{v.Name}` into a `var`, change that, and assign it to `{value.Text}`", "", [])
            : (what, $"{first}Assign `{value.Text}{part}` to change it there", only, []);
    }

    /// <summary>The message for an assignment to <paramref name="v"/>, if it is a copy.</summary>
    (Message Message, Edit[] Edits)? NotTheCopy(Variable v, string part) => CopyOf(v, part) is not var (what, there, here, edits) ? null
        : (new($"Cannot assign to `{v.Name}`, {what}") {
            Places = [(v.Span, "declared here")],
            Help = there.Length == 0 ? $"{char.ToUpperInvariant(here[0])}{here[1..]} to change only the copy."
                : here.Length == 0 || what.StartsWith("the ", StringComparison.Ordinal) ? $"{there}." : $"{there}, or {here} to change only the copy.",
        }, edits);

    /// <summary>The statement that declares the name at <paramref name="name"/>.</summary>
    Syntax? Binder(Span name) {
        bool Around(Syntax s) => s.Span.Start <= name.Start && name.End <= s.Span.End;
        Syntax? made = null;
        for (var at = module.Syntax; ;) {
            if (at.Kind is SyntaxKind.For or SyntaxKind.Let or SyntaxKind.Handed or SyntaxKind.Arm) made = at;
            if (at.Nodes.FirstOrDefault(Around) is not { Tree: not null } inner) return made;
            at = inner;
        }
    }

    /// <summary>The type of the thing in its place that <paramref name="s"/> names, or null.</summary>
    Ty? TypeThere(Syntax s) => s.Kind is not (SyntaxKind.Name or SyntaxKind.Select or SyntaxKind.Element) ? null
        : (Tabled(s) ? Quietly(s, null) : Quiet().BindPlace(s, null)).Type is { IsUnknown: false } type ? type : null;

    bool Tabled(Syntax s) => s.Kind == SyntaxKind.Name && !locals.ContainsKey(s.Text) && constants.ContainsKey(s.Text);

    /// <summary>Whether the code here can write what <paramref name="s"/> names.</summary>
    bool CanWrite(Syntax s) => s.Kind is SyntaxKind.Name or SyntaxKind.Select or SyntaxKind.Element && RootOf(s) is { Kind: SyntaxKind.Name } root && Find(root.Text) is { } v
        && (v.Kind == VariableKind.State ? where is Where.Tick or Where.Migrate : v.Mutable || v.Type is Ty.Ref or Ty.View { Writes: true });

    /// <summary>The parameter by which <paramref name="s"/> is only read, and the type that it needs before that can be written.</summary>
    (string Name, string Type)? OnlyRead(Syntax s) => !CanWrite(s) && RootOf(s) is { Kind: SyntaxKind.Name } root && Find(root.Text) is { Kind: VariableKind.Parameter, Type: Ty.View read } ? (root.Text, $"{read with { Writes = true }}") : null;
    string FirstGive(Syntax s) => OnlyRead(s) is var (name, type) ? $"`{name}` is only read here. Give it the type `{type}`. " : "";
}
