namespace Puck.Compiler;

/// <summary>Follows a link in a comment, <c>[Module.Struct.member]</c>, as code in its place would find what it names.</summary>
public sealed partial class Words {
    /// <summary>What a name leads to: an item of <paramref name="Top"/> or a member of one. <paramref name="Home"/> is empty for the module that the comment is in.</summary>
    readonly record struct Goal(Syntax Top, string Home, string Name, string? Member, Syntax Item) {
        public Reference As(string owner, Span at) => Item.Kind == SyntaxKind.Parameter ? new(owner, "local", $"{Item.Span.Start}", Checker.NameOf(Item, 0), Uses.Links, at) : new(owner, Home, Name, Member, Uses.Links, at);
    }

    /// <summary>The items of each module, and the names in it that a link may lead to: a file has many links, and a module many items.</summary>
    readonly Dictionary<Syntax, List<Syntax>> items = [];
    readonly Dictionary<(Syntax Top, string Home, bool Own), List<(string Name, Goal To)>> things = [];
    List<Syntax> Items(Syntax of) => items.TryGetValue(of, out var known) ? known : items[of] = of.Nodes;

    /// <summary>Tells each name of the link at <paramref name="start"/>, or refuses it with the nearest name that would lead somewhere.</summary>
    void Follow(int token, string path, int start) {
        var said = new List<Reference>();
        if (Led(token, path, start, said, out var near, out var hidden)) {
            if (mention is not null && Around(token).Top is { Tree: not null } top) said.ForEach(r => mention(top, r.Module == Checker.NameOf(top, 1) ? r with { Module = "" } : r));
            return;
        }
        var (at, whole, word) = (new Span(start, start + path.Length), new Span(start - 1, start + path.Length + 1), Checker.Language.Contains(path));
        diagnostics.Add("D002", tree.Source, at, new($"Link `[{path}]` leads to no declaration") {
            Name = path.Split('.')[^1],
            Note = hidden is not null ? $"`{hidden}` declares it without `export`." : word ? $"`{path}` is a word of the language." : "A link names a parameter, a member or a declaration of this module, or a module and what it exports.",
            Help = near is not null ? $"Did you mean `[{near}]`?" : word ? $"Write it in backticks: `` `{path}` ``." : "Correct the name, or write it in backticks if it only shows code.",
        }, near is not null ? new Edit(at, near) : new Edit(whole, $"`{path}`", word ? Trust.Fix : Trust.Placeholder));
    }

    /// <summary>Whether <paramref name="path"/> leads somewhere from a comment that belongs to <paramref name="token"/>. Adds what each of its names refers to.</summary>
    /// <param name="near">The same path with the nearest name in place of the one that is not found.</param>
    /// <param name="hidden">The module that declares the name for itself alone.</param>
    bool Led(int token, string path, int start, List<Reference>? said, out string? near, out string? hidden) {
        var (top, item) = Around(token);
        var owner = item.Tree is null ? "" : Checker.Titled(item);
        var (goal, offered, parts) = (default(Goal), Here(top, item), path.Split('.'));
        (near, hidden) = (null, null);
        for (var i = 0; i < parts.Length; i++) {
            var part = parts[i];
            var next = offered.FirstOrDefault(o => o.Name == part).To;
            if (next.Top.Tree is null && i == 0 && Module(top, part) is { } module) next = module;
            if (next.Top.Tree is null) {
                if (goal.Home is { Length: > 0 } home && goal.Name.Length == 0 && Things(goal, true).Any(o => o.Name == part)) hidden = home;
                // Every name of one letter is near every other.
                near = part.Length > 1 && Nearest.To(part, offered.Select(o => o.Name).Concat(i == 0 ? names : [])) is { } name ? string.Join('.', [.. parts[..i], name]) : null;
                // What parser recovery lost in the other module is said there.
                return goal.Top.Tree is { Lost.Count: > 0 };
            }
            said?.Add(next.As(owner, new(start, start + part.Length)));
            (goal, offered, start) = (next, Within(next), start + part.Length + 1);
        }
        return true;
    }

    /// <summary>The module and the item that a comment before <paramref name="token"/> stands in or above.</summary>
    (Syntax Top, Syntax Item) Around(int token) {
        var tops = Items(tree.Root);
        var top = tops.Find(t => token < t.End) is { Tree: not null } found ? found : tops.LastOrDefault();
        var item = top.Tree is null || token < top.First ? default : Items(top).Find(n => n.First <= token && token < n.End);
        if (item.Tree is not null && item.Kind == SyntaxKind.Foreign && item.Nodes.Find(n => n.First <= token && token < n.End) is { Tree: not null } inner) item = inner;
        return (top, item);
    }

    Goal? Module(Syntax top, string name) => name == Checker.NameOf(top, 1) ? new(top, "", "", null, top) : modules(name) is { } other ? new(other, name, "", null, other) : null;

    /// <summary>The bare names at a place: the parameters or members of its item, and what the module declares.</summary>
    IEnumerable<(string Name, Goal To)> Here(Syntax top, Syntax item) {
        if (top.Tree is null) return [];
        var own = new Goal(top, "", "", null, top);
        var all = Things(own, true);
        return (item.Tree is null ? [] : Parameters(item)).Select(p => (Checker.NameOf(p, 0) ?? "", own with { Item = p }))
            .Concat(all.Where(t => t.To.Item == item).SelectMany(t => Within(t.To))).Concat(all).Concat(all.Where(t => t.To.Item.Kind == SyntaxKind.State).SelectMany(t => Within(t.To)));
    }

    /// <summary>What a module declares, or only what others may name of it.</summary>
    List<(string Name, Goal To)> Things(Goal of, bool own) {
        if (things.TryGetValue((of.Top, of.Home, own), out var known)) return known;
        var nodes = of.Top.Kind is not (SyntaxKind.Module or SyntaxKind.Interface) ? [] : own ? of.Top.Nodes.SelectMany(n => n.Kind == SyntaxKind.Foreign ? n.Nodes : [n]) : Seen(of.Top);
        return things[(of.Top, of.Home, own)] = [.. nodes.Where(n => n.Kind is not (SyntaxKind.Import or SyntaxKind.Takes or SyntaxKind.Raw or SyntaxKind.Example))
            .Select(n => (Name: n.Kind == SyntaxKind.State ? "State" : n.Declared is { } d ? n.TextOf(d) : "", n)).Select(n => (n.Name, of with { Name = n.Name, Item = n.n }))];
    }

    /// <summary>What can stand after the dot: the exports of a module, the members of a type, or those of the type that a parameter, member or field has.</summary>
    IEnumerable<(string Name, Goal To)> Within(Goal of) {
        if (of.Item == of.Top) return Things(of, of.Home.Length == 0);
        if (of.Item.Kind is not (SyntaxKind.Parameter or SyntaxKind.Member or SyntaxKind.Field)) {
            return Members(of.Item).Select(m => (Checker.NameOf(m, 0) ?? "", of with { Name = of.Item.Kind == SyntaxKind.State ? "state" : of.Name, Member = Checker.NameOf(m, 0), Item = m }));
        }
        var type = of.Item.Nodes.FirstOrDefault();
        if (type.Tree is not null && type.Kind == SyntaxKind.ReferenceType) type = type.Nodes.FirstOrDefault();
        if (type.Tree is null || type.Kind != SyntaxKind.NamedType || Checker.NameOf(type, 0) is not { } first) return [];
        // What the host offers is in no module that a program must hold.
        if (first == "Host") return Puck.Formats.HostTable.Entries.Select(e => (e.Name, of with { Home = "host", Name = e.Name, Member = null, Item = type }));
        var (away, home) = (Checker.NameOf(type, 1), of with { Name = "", Member = null, Item = of.Top });
        return away is null ? Declared(home, first) : Module(of.Top, first) is { } other ? Declared(other, away) : [];

        IEnumerable<(string, Goal)> Declared(Goal module, string name) => Things(module, true).Where(t => t.Name == name).Take(1).SelectMany(t => Within(t.To));
    }

    /// <summary>The parameters of a function, and those of a behaviour that it takes.</summary>
    static IEnumerable<Syntax> Parameters(Syntax item) =>
        (item.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? []).SelectMany(p => p.Child(SyntaxKind.BehaviourType) is { } takes ? Parameters(takes).Prepend(p) : [p]);
}
