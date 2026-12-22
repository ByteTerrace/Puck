namespace Puck.Compiler;

/// <summary>Updates function parameter lists and moves declarations between modules across all loaded programs.</summary>
public sealed partial class ReferencePages {
    /// <summary>Returns source text for <paramref name="at"/> with nested pending edits applied and consumed.</summary>
    string Slice(Source source, Span at) {
        var text = source.Slice(at);
        if (!changed.TryGetValue(source.Path, out var c)) return text;
        foreach (var e in c.Edits.Where(e => at.Start <= e.At.Start && e.At.End <= at.End).OrderByDescending(e => e.At.Start).ThenByDescending(e => e.At.End).ToList()) {
            text = text[..(e.At.Start - at.Start)] + e.Text + text[(e.At.End - at.Start)..];
            c.Edits.Remove(e);
        }
        return text;
    }

    /// <summary>Resolves a unique module declaration matching <paramref name="asked"/>, reporting if missing or ambiguous.</summary>
    Named? Only(string asked, Action<string> say) {
        var found = Names().Where(n => n.Path.Length == 2 && n.Ends(asked.Split('.'))).ToList();
        if (found.Count > 0 && found.All(n => n.Page == found[0].Page && n.Text == found[0].Text)) return found[0];  // Float overload shares the same symbol.
        say(found.Count == 0 ? $"No module-level declaration matches `{asked}`" : $"`{asked}` matches {found.Count} declarations; specify one of {string.Join(", ", found.Select(n => $"`{n.Text}`"))}");
        return null;
    }

    string Line(Page p, Span at) => $"{p.File}:{p.Syntax.Tree.Source.Position(at.Start).Line}";

    /// <summary>Rewrites a function's parameter list to <paramref name="list"/> and updates call sites in place.</summary>
    /// <remarks>Supply a parenthesized list with a colon per parameter and a value for each new argument. Omissions remove parameters. Saves edits even if rechecking finds errors.</remarks>
    public static int Change(IReadOnlyList<IReadOnlyList<string>> programs, string asked, string list, Shelf shelf, Pieces? pieces, Action<string> say) {
        var made = new ReferencePages { Uncoded = true, Shelf = shelf, Pieces = pieces };
        if (made.Load(programs, out var root) is { Count: > 0 } wrong) {
            foreach (var d in wrong) say($"{d}");
            return 1;
        }
        if (made.Only(asked, say) is not { } f) return 1;
        if (f.Item.Child(SyntaxKind.Parameters) is null) {
            say($"`{f.Text}` takes no parameters; no files changed");
            return 1;
        }
        if (list.Trim() is not ['(', .., ')'] || Parted(list.Trim()[1..^1]) is not { } now) {
            say("Write the parameters as in the declaration, for example `(a: u32, b: fixed64 = 0)`. No files changed.");
            return 1;
        }
        var pages = made.pages.Values.Where(p => p == f.Page || p.Product?.Implements is { } i && (i == f.Page.Name || i == f.Page.Product?.Implements) || p.Name == f.Page.Product?.Implements).ToList();
        var was = f.Item.Child(SyntaxKind.Parameters)!.Value.All(SyntaxKind.Parameter).Select(p => Checker.NameOf(p, 0)!).ToList();
        if (made.Head(f.Item).SequenceEqual(now.Select(n => n.Head))) {
            say($"`{f.Text}` already has these parameters; no files changed");
            return 0;
        }
        if (now.Where(n => n.Value is null && !was.Contains(n.Name)).Select(n => n.Name).ToList() is { Count: > 0 } bare) {
            say($"Supply a call-site value for each new parameter ({string.Join(", ", bare)}), as in `{bare[0]}: type = value`. No files changed.");
            return 1;
        }
        var types = f.Item.Child(SyntaxKind.Parameters)!.Value.All(SyntaxKind.Parameter).Select(p => p.Nodes[^1].Text).ToList();
        var look = new List<string>();
        foreach (var n in made.Names().Where(n => pages.Contains(n.Page) && n.Path.Length == 2 && n.Path[1] == f.Path[1]).ToList()) {
            var old = n.Item.Child(SyntaxKind.Parameters)!.Value;
            // Keep existing types for the sibling float overload and for differing implementation signatures.
            string Of((string Name, string Head, string? Value) p) => n.Item == f.Item || n.Page != f.Page && was.IndexOf(p.Name) is >= 0 and var i && old.All(SyntaxKind.Parameter).Any(x => x.Text == $"{p.Name}: {types[i]}") ? p.Head : old.All(SyntaxKind.Parameter).FirstOrDefault(x => Checker.NameOf(x, 0) == p.Name) is { Tree: not null } there ? there.Text
                : f.Page == n.Page ? p.Head.Replace("fixed64", "float32", StringComparison.Ordinal).Replace("fixed32", "float32", StringComparison.Ordinal).Replace("unit64", "float32", StringComparison.Ordinal) : p.Head;
            made.Edit(old.Tree.Source, old.Span, $"({string.Join(", ", now.Select(Of))})");
        }
        var uses = pages.SelectMany(p => p.In).Where(u => u.Name.Name == f.Path[1] && u.Name.Member is null).Distinct().ToList();
        // A call that lies in another, in its arguments or before its dot, is the shorter one and comes first.
        foreach (var ((from, r), call) in uses.Select(u => (u, Call: u.Name.Use == Uses.Calls ? made.Call(u.From, u.Name.At) : null)).OrderBy(u => u.Call?.Span.Length).ThenByDescending(u => u.u.Name.At.Start)) {
            if (r.Use == Uses.Addresses) look.Add($"{made.Line(from, r.At)}: takes the function's address");
            if (call?.Child(SyntaxKind.Arguments) is not { } args) continue;
            var all = args.All(SyntaxKind.Argument).ToList();
            // `x` of `x.f(...)` stands for the first parameter, and goes on doing so while that is the first.
            var x = f.Item.Kind == SyntaxKind.Script ? null : made.Before(from, r);
            var leads = x is not null && now.Count > 0 && now[0].Name == was[0];
            if (x is not null) all.Insert(0, x.Value);
            bool Says(Syntax a) => a.Kind == SyntaxKind.Argument && a.Token(TokenKind.Assign) is not null;
            Syntax Given(string name) => was.IndexOf(name) is >= 0 and var at && at < all.Count && !Says(all[at]) ? all[at] : all.FirstOrDefault(a => Says(a) && Checker.NameOf(a, 0) == name);
            var named = !f.Item.Positional;
            string? Of(string name) {
                if (Given(name) is not { Tree: not null } a) return null;
                var first = x is { } value0 && a == value0;
                var (value, p) = (first ? made.Referred(f.Item, a) : made.Slice(args.Tree.Source, a.Nodes[^1].Span), was.IndexOf(name));
                var (before, type) = (types[p], now.First(n => n.Name == name).Head is var head ? head[(head.IndexOf(':') + 1)..].Trim() : "");
                // Treat an omitted parameter immediately following a pointer as its element count.
                var count = p + 1 < was.Count && now.All(n => n.Name != was[p + 1]) && Given(was[p + 1]) is { Tree: not null } c ? c.Nodes[^1].Text : null;
                if (before == "ptr" && type != "ptr") value = Viewed(a.Nodes[^1], value, type, count);
                return Says(a) || x is not null && named && !(leads && now.Count == 2) ? $"{name} = {value}" : value;
            }
            var kept = now.Skip(leads ? 1 : 0).Select(p => was.Contains(p.Name) && all.Count > 0 ? Of(p.Name) : named ? $"{p.Name} = {p.Value}" : p.Value).OfType<string>().ToList();
            if (args.Text.Contains("//")) look.Add($"{made.Line(from, r.At)}: check whether the argument rewrite removed a comment");
            if (!was.Where(w => now.Any(p => p.Name == w)).SequenceEqual(now.Select(p => p.Name).Where(was.Contains)) && all.Count(a => Calls(a)) > 1) look.Add($"{made.Line(from, r.At)}: argument evaluation order may have changed");
            if (was.Except(now.Select(p => p.Name)).Any(w => Given(w) is { Tree: not null } gone && Calls(gone) && types[was.IndexOf(w) - (was.IndexOf(w) > 0 ? 1 : 0)] != "ptr")) look.Add($"{made.Line(from, r.At)}: removed argument contained a call");
            if (x is { } before && !leads) {
                made.Edit(args.Tree.Source, new(before.Span.Start, r.At.Start), from == f.Page ? "" : $"{r.Module}.");
                if (from != f.Page) made.Imported(from, r.Module);
            }
            made.Edit(args.Tree.Source, args.Span, $"({string.Join(", ", kept)})");
        }
        return made.Kept(root, $"{f.Text}{list}", $"change {f.Text} \"{list}\"", f.Page, look, null, say) ? 0 : 1;
    }

    /// <summary>The value <c>x</c> of a call <c>x.f(...)</c>, or null where the call names the module of <c>f</c> or none.</summary>
    Syntax? Before(Page p, Reference r) {
        var text = p.Syntax.Tree.Source.Text.AsSpan(0, r.At.Start);
        return r.Use == Uses.Calls && text.EndsWith(".") && Call(p, r.At) is { } call && call.Nodes[0] is { Kind: SyntaxKind.Select, Nodes: [var x] } && x.Text != r.Module ? x : null;
    }

    /// <summary>What stands before the dot of a call of <paramref name="function"/>, as its first argument says it.</summary>
    string Referred(Syntax function, Syntax x) => (First(function).StartsWith('&') && x.Kind is SyntaxKind.Name or SyntaxKind.Select or SyntaxKind.Element or SyntaxKind.Part ? "&" : "") + Slice(x.Tree.Source, x.Span);

    /// <summary>The type of the first parameter of a function, as it is written.</summary>
    static string First(Syntax function) => function.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter).FirstOrDefault() is { Tree: not null } p ? p.Nodes[^1].Text : "";

    /// <summary>Writes <c>x.f(...)</c> as a call that names its first argument, after <paramref name="module"/>.</summary>
    void Long(Page p, Reference r, Syntax x, Syntax function, string module) {
        var (args, names) = (Call(p, r.At)!.Value.Child(SyntaxKind.Arguments)!.Value, function.Child(SyntaxKind.Parameters)!.Value.All(SyntaxKind.Parameter).Select(n => Checker.NameOf(n, 0)).ToList());
        var (given, says) = (args.All(SyntaxKind.Argument).ToList(), !function.Positional);
        var alone = given is [var one] && says && one.Token(TokenKind.Assign) is null ? $"{names[1]} = " : "";
        Edit(args.Tree.Source, Span.At(args.Span.Start + 1), $"{(says ? $"{names[0]} = " : "")}{Referred(function, x)}{(given.Count > 0 ? ", " : "")}{alone}");
        Edit(args.Tree.Source, new(x.Span.Start, r.At.Start), module);
    }

    /// <summary>Adapts pointer arguments to references or views, leaving string literals and null unchanged.</summary>
    static string Viewed(Syntax given, string value, string type, string? count) {
        var of = given.Kind == SyntaxKind.Invoke && given.Nodes[0].Text == "address" ? value[(value.IndexOf('(') + 1)..^1].Trim() : null;
        if (given.Kind == SyntaxKind.Text || value == "null") return value;
        if (type.StartsWith('&') && !type.StartsWith("&[")) return of is null ? $"&{type[1..]}({value})" : of.StartsWith('&') ? of : $"&{of}";
        var fixedly = type.IndexOf(';') is >= 0 and var s ? type[(s + 1)..^1].Trim() : null;
        if (of is not null && count?.StartsWith("size(", StringComparison.Ordinal) != true) return count is null || count == fixedly || count == $"length({of})" ? of : $"{of}[0..{count}]";
        return $"view_from_pointer({(fixedly is null ? type : $"{type[..type.IndexOf(';')]}]")}, {value}, {fixedly ?? count ?? "0"})";
    }

    static bool Calls(Syntax s) => s.Kind == SyntaxKind.Invoke || s.Nodes.Any(Calls);

    IEnumerable<string> Head(Syntax function) => function.Child(SyntaxKind.Parameters)!.Value.All(SyntaxKind.Parameter).Select(p => p.Text);

    /// <summary>Splits parameters and call-site defaults at top-level punctuation.</summary>
    static List<(string Name, string Head, string? Value)>? Parted(string list) {
        var errors = new Diagnostics();
        using var scanned = Front.Scan(new Source("parameters", list), errors);
        if (errors.Any) return null;
        var parts = new List<(string, string, string?)>();
        var (depth, from, colon, equal) = (0, 0, -1, -1);
        foreach (var t in scanned.Tokens) {
            if (t.Kind is TokenKind.OpenParen or TokenKind.OpenBracket or TokenKind.OpenBrace) depth++;
            if (t.Kind is TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.CloseBrace) depth--;
            if (depth < 0) return null;
            if (depth != 0) continue;
            if (t.Kind == TokenKind.Colon && colon < 0) colon = t.Start;
            if (t.Kind == TokenKind.Assign && equal < 0) equal = t.Start;
            if (t.Kind is not (TokenKind.Comma or TokenKind.End)) continue;
            var end = equal < 0 ? t.Start : equal;
            if (list.AsSpan(from, t.Start - from).Trim().Length > 0) {
                if (colon <= from || colon >= end) return null;
                parts.Add((list[from..colon].Trim(), list[from..end].Trim(), equal < 0 ? null : list[(equal + 1)..t.Start].Trim()));
            }
            (from, colon, equal) = (t.End, -1, -1);
        }
        return depth == 0 ? parts : null;
    }

    Syntax? Call(Page p, Span callee) {
        for (var i = 0; i < p.Syntax.Tree.NodeCount; i++) {
            if (new Syntax(p.Syntax.Tree, i) is { Kind: SyntaxKind.Invoke } call && call.Nodes[0].Span.End == callee.End) return call;
        }
        return null;
    }

    /// <summary>Moves declarations with adjacent leading comments, following examples and exclusive helpers. Writes only if affected programs pass rechecking.</summary>
    public static int Move(IReadOnlyList<IReadOnlyList<string>> programs, string asked, string into, Shelf shelf, Pieces? pieces, Action<string> say) {
        var made = new ReferencePages { Uncoded = true, Shelf = shelf, Pieces = pieces };
        if (made.Load(programs, out var root) is { Count: > 0 } wrong) {
            foreach (var d in wrong) say($"{d}");
            return 1;
        }
        if (made.pages.Values.Where(p => p.Name == into).ToList() is not [var to]) {
            say($"Expected a single destination module named `{into}`; no files changed");
            return 1;
        }
        var all = asked.Split(' ');
        if (all.All(a => made.Names().Any(n => n.Page == to && n.Path.Length == 2 && n.Path[1] == a.Split('.')[^1]) && !made.Names().Any(n => n.Page != to && n.Path.Length == 2 && n.Ends(a.Split('.'))))) {
            say($"Module `{into}` already declares {string.Join(", ", all.Select(a => $"`{a.Split('.')[^1]}`"))}; no files changed");
            return 0;
        }
        var chosen = new List<Named>();
        foreach (var a in all) {
            if (made.Only(a, say) is not { } one) return 1;
            chosen.Add(one);
        }
        var from = chosen[0].Page;
        if (chosen.Any(c => c.Page != from)) {
            say("Selected declarations belong to different modules; move one module's declarations at a time");
            return 1;
        }
        var own = made.Names().Where(n => n.Page == from && n.Path.Length == 2).ToLookup(n => n.Path[1], n => n.Item);
        var moved = chosen.Select(c => c.Path[1]).ToHashSet();
        // Transitively pull in private helpers used exclusively by moved declarations.
        while (from.Out.Where(o => o.To == from && moved.Contains(o.Name.Owner)).Select(o => o.Name.Name).FirstOrDefault(n => !moved.Contains(n) && own[n].Any() && !own[n].First().Exported
            && from.In.Where(u => u.Name.Name == n).All(u => u.Name.Owner == n || moved.Contains(u.Name.Owner))) is { } next) {
            moved.Add(next);
        }
        bool Inside(Page p, Reference r) => p == from && moved.SelectMany(m => own[m]).Any(i => Whole(i) is var w && w.Start <= r.At.Start && r.At.End <= w.End);
        var (needs, look) = (new HashSet<(Page, string)>(), new List<string>());
        // `x.f(...)` finds `f` beside the type of `x`. Where only one of the two moves, the call names the module of `f`.
        var led = from.In.Select(u => (u.From, u.Name, Of: own[u.Name.Name].FirstOrDefault())).Where(u => u.Of is { Tree: not null, Kind: SyntaxKind.Function }).Select(u => (u.From, u.Name, u.Of, X: made.Before(u.From, u.Name))).Where(u => u.X is not null).ToList();
        foreach (var (p, r, f, x) in led.Where(u => moved.Contains(u.Name.Name) != moved.Contains(First(u.Of).TrimStart('&').Split('(')[0])).OrderBy(u => u.X!.Value.Span.Length)) {
            var (home, there) = (moved.Contains(r.Name) ? to : from, Inside(p, r) ? to : p);
            made.Long(p, r, x!.Value, f, home == there ? "" : $"{home.Name}.");
            if (home != there) needs.Add((there, home.Name));
        }
        var leads = led.Select(u => (u.From, u.Name.At)).ToHashSet();
        foreach (var r in from.Notes.Concat(from.Out.Select(o => o.Name)).Distinct().Where(r => Inside(from, r) && r.Module is not ("local" or "host") && (r.Member is null || r is { Use: Uses.Links, Name: "state" })).ToList()) {
            if (r.Use == Uses.Links) {
                // From outside, a link cannot name what the module keeps for itself.
                var stays = r.Module.Length == 0 && !moved.Contains(r.Name);
                if (r.Name.Length > 0) made.Linked(from, r, !stays ? r.Module == to.Name ? "" : r.Module : own[r.Name].Any(i => i.Exported) ? from.Name : null);
            } else if (r.Module.Length == 0 && !moved.Contains(r.Name) && own[r.Name].Any()) {
                if (!own[r.Name].First().Exported) look.Add($"{made.Line(from, r.At)}: uses private `{from.Name}.{r.Name}`, which is outside the move; move it too or export it first");
                if (leads.Contains((from, r.At))) continue;
                made.Edit(from.Syntax.Tree.Source, Span.At(r.At.Start), $"{from.Name}.");
                needs.Add((to, from.Name));
            } else if (r.Module == to.Name) {
                made.Prefixed(from, r, "");
            } else if (r.Module.Length > 0 && made.Before(from, r) is null) {
                needs.Add((to, r.Module));
            }
        }
        if (look.Count > 0) {
            foreach (var l in look) say(l);
            return 1;
        }
        var outside = from.In.Where(u => moved.Contains(u.Name.Name) && !Inside(u.From, u.Name) && u.Name.Member is null).ToList();
        foreach (var (p, r) in outside) {
            if (r.Use == Uses.Links) {
                // Only code exports what it names.
                var seen = own[r.Name].Any(i => i.Exported) || outside.Any(u => u.Name.Name == r.Name && u.Name.Use != Uses.Links && u.From != to);
                made.Linked(p, r, p == to ? "" : seen ? to.Name : null);
                continue;
            }
            if (p == to) {
                made.Prefixed(p, r, "");
                continue;
            }
            if (!leads.Contains((p, r.At))) {
                if (p == from) made.Edit(p.Syntax.Tree.Source, Span.At(r.At.Start), $"{to.Name}."); else made.Prefixed(p, r, $"{to.Name}.");
                needs.Add((p, to.Name));
            }
            foreach (var item in own[r.Name].Where(i => !i.Exported)) made.Edit(p.Syntax.Tree.Source, Span.At(item.Span.Start), "export ");
        }
        foreach (var (p, name) in needs.Distinct()) made.Imported(p, name);
        // Remove imports whose recorded uses all move or change targets, unless new references need them.
        foreach (var p in made.pages.Values.Where(p => made.changed.ContainsKey(p.File))) {
            foreach (var i in p.Syntax.All(SyntaxKind.Import)) {
                var uses = p.Notes.Concat(p.Out.Select(o => o.Name)).Where(r => r.Use != Uses.Links && r.Module == Checker.NameOf(i, 1)).ToList();
                if (uses.Count > 0 && uses.All(r => Inside(p, r) || r.Module == from.Name && moved.Contains(r.Name)) && !needs.Contains((p, Checker.NameOf(i, 1)!))) made.Edit(p.Syntax.Tree.Source, new(i.Span.Start, i.Span.End + 1), "");
            }
        }
        var text = string.Concat(moved.SelectMany(m => own[m]).OrderBy(i => i.Span.Start).Select(i => {
            var whole = Whole(i);
            var words = made.Slice(from.Syntax.Tree.Source, whole);
            made.Edit(from.Syntax.Tree.Source, whole, "");
            return $"\n\n{words}";
        }));
        made.Edit(to.Syntax.Tree.Source, Span.At(to.Syntax.Span.End), text);
        return made.Kept(root, $"{string.Join(", ", moved.Select(m => $"{from.Name}.{m}"))} to {to.Name}", $"move {asked} {to.Name}", to, look, [from, to], say) ? 0 : 1;
    }

    /// <summary>Imports a module where it is not imported yet, in the order of the names.</summary>
    void Imported(Page p, string name) {
        if (p.Name == name || Checker.ImportsOf(p.Syntax).Any(i => i.Name == name)) return;
        var imports = p.Syntax.All(SyntaxKind.Import).ToList();
        var before = imports.FirstOrDefault(i => string.CompareOrdinal(Checker.NameOf(i, 1), name) > 0);
        if (before.Tree is not null) Edit(p.Syntax.Tree.Source, Span.At(before.Span.Start), $"import {name}\n");
        else Edit(p.Syntax.Tree.Source, Span.At(imports.Count > 0 ? imports[^1].Span.End : p.Syntax.All(SyntaxKind.Takes).Concat(p.Syntax.All(SyntaxKind.Raw)).Select(s => s.Span.End).Append(p.Syntax.Token(TokenKind.Name, 1)!.Value.End).Max()), $"\nimport {name}");
    }

    /// <summary>Has the link with <paramref name="r"/> name <paramref name="module"/> first, or no module if that is empty. Without one it becomes plain code.</summary>
    void Linked(Page p, Reference r, string? module) {
        var source = p.Syntax.Tree.Source;
        var (open, close) = (source.Text.LastIndexOf('[', r.At.Start), source.Text.IndexOf(']', r.At.End));
        if (module is null) {
            Edit(source, new(open, open + 1), "`");
            Edit(source, new(close, close + 1), "`");
        } else if (new Span(open + 1, r.At.Start) is var before && (module.Length > 0 ? module + "." : "") is var now && source.Slice(before) != now) {
            Edit(source, before, now);
        }
    }

    /// <summary>Replaces the module before a name in code with <paramref name="prefix"/>.</summary>
    void Prefixed(Page p, Reference r, string prefix) {
        var (source, was) = (p.Syntax.Tree.Source, r.Module + ".");
        var start = r.At.Start - was.Length;
        if (start >= 0 && source.Text.AsSpan(start).StartsWith(was)) Edit(source, new(start, start + was.Length), prefix);
    }

    /// <summary>Returns the span covering <paramref name="item"/>, its leading comment lines, and its trailing <c>example</c> blocks.</summary>
    static Span Whole(Syntax item) {
        var tree = item.Tree;
        var (first, text) = (tree.TokenAt(item.First), tree.Source.Text);
        var start = first.Start;
        while (text.LastIndexOf('\n', Math.Max(0, start - 1)) is var end && end > 0 && text.LastIndexOf('\n', end - 1) + 1 is var line && line >= first.Start - first.Trivia && text.AsSpan(line, end - line).TrimStart().StartsWith("//")) start = line;
        var last = item.Span.End;
        for (var i = item.End; new Syntax(tree, Enumerable.Range(0, tree.NodeCount).FirstOrDefault(n => tree.KindOf(n) == SyntaxKind.Example && tree.NodeAt(n).First == i, -1)) is { Id: >= 0 } example; i = example.End) last = example.Span.End;
        return new(start, last);
    }

    /// <summary>
    /// Checks affected programs without running examples. A move, which names the modules it goes between as <paramref name="moved"/>, is written only without errors and
    /// if each function means the same as before. A change alters what calls do, so nothing is compared, and it is written with its errors told.
    /// </summary>
    bool Kept(string root, string what, string run, Page near, List<string> look, IReadOnlyCollection<Page>? moved, Action<string> say) {
        var next = Edited();
        var wrong = Afterwards(next, moved, out var changes).OrderBy(d => d.Code != "N013").ThenBy(d => d.Source.Path != near.File).Select(d => $"{d}").Distinct().ToList();
        if (changes is not null) {
            say($"Refused (no files written): {what}\nThis move would change what the code does: {changes}");
            return false;
        }
        if (wrong.Count > 0 && moved is not null) {
            say($"Refused (no files written): {what}\n{string.Join('\n', wrong.Take(6))}");
            return false;
        }
        Save(root, next);
        say($"{what}: updated {next.Count} {(next.Count == 1 ? "file" : "files")}{(wrong.Count == 0 ? ", checks passed (tests not run)" : $"; {wrong.Count} {(wrong.Count == 1 ? "error remains" : "errors remain")}")}. Updated paths under {root}: {string.Join(", ", next.Keys)}");
        foreach (var l in look.Concat(wrong.Take(20))) say($"  {l}");
        say($"Refactoring (paths omitted): puckc {run}");
        return wrong.Count == 0;
    }
}
