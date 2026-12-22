using System.Text;
using System.Text.RegularExpressions;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Renames symbols in code and in the links of comments. Rejects a rename after which anything but a name differs.</summary>
public sealed partial class ReferencePages {
    readonly Dictionary<string, (Source Source, HashSet<(Span At, string Text)> Edits)> changed = new(StringComparer.Ordinal);

    bool Edit(Source source, Span at, string text) {
        if (!changed.TryGetValue(source.Path, out var c)) changed.Add(source.Path, c = (source, []));
        return c.Edits.Add((at, text));
    }

    /// <summary>
    /// Renames the symbol identified by <paramref name="asked"/> (dotted suffix, parameter, or <c>File.puck:line:column</c>) to <paramref name="now"/>.
    /// <c>all @file</c> reads many renames, one <c>name new</c> on each line, all as the names stand before the first of them. <c>anyway @file</c>
    /// writes them without a check, so that what it leaves can be mended by hand after <c>puckc check</c>.
    /// </summary>
    public static int Rename(IReadOnlyList<IReadOnlyList<string>> programs, string asked, string now, Shelf shelf, Pieces? pieces, Action<string> say) {
        var made = new ReferencePages { Uncoded = true, Shelf = shelf, Pieces = pieces };
        if (made.Load(programs, out var root) is { Count: > 0 } wrong) {
            foreach (var d in wrong) say($"{d}");
            return 1;
        }
        var wanted = new List<(string Asked, string Now)>();
        if (now.StartsWith('@')) {
            foreach (var line in File.ReadLines(now[1..])) {
                var words = line.Split('#')[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (words.Length == 2) wanted.Add((words[0], words[1]));
                else if (words.Length > 0) say($"`{line}` is not a name and its new name");
            }
        } else {
            wanted.Add((asked, now));
        }
        var every = made.Names(parameters: true).ToList();
        var (done, failed) = (new List<(Named Of, string Now)>(), false);
        foreach (var (name, next) in wanted) {
            var answer = made.Prepared(every, name, next, say);
            if (answer is { } of) done.Add((of, next));
            failed |= answer is null && (wanted.Count > 1 || !made.present);
        }
        if (failed || done.Count == 0) {
            if (wanted.Count > 1) say($"No files changed: {wanted.Count - done.Count} of {wanted.Count} names were not found or not clear");
            return failed ? 1 : 0;
        }
        if (!made.Written(root, done.Count == 1 ? $"{done[0].Of.Text} -> {done[0].Now}" : $"{done.Count} names", done, asked == "anyway", say)) return 1;
        say(done.Count == 1 ? $"Refactoring (paths omitted): puckc rename {(made.Placed(asked) is null ? done[0].Of.Text : asked)} {now}" : $"Refactoring (paths omitted): puckc rename {now}");
        return 0;
    }

    /// <summary>Whether the last name that was not found has its new name already.</summary>
    bool present;

    /// <summary>Finds one symbol and collects the edits of its rename. Null, with the reason said, where there is none or more than one.</summary>
    Named? Prepared(List<Named> every, string asked, string now, Action<string> say) {
        var path = asked.Split('.');
        List<Named> Ending(string[] path) => [.. every.Where(n => n.Ends(path))];
        var found = Placed(asked) is { } placed ? [placed] : Ending(path);
        if (path.Length == 1 && found.Any(n => n.Path.Length < 4)) found.RemoveAll(n => n.Path.Length == 4);
        present = found.Count == 0 && Ending([.. path[..^1], now]).Count > 0;
        if (present) {
            say($"`{asked}` is not present; `{string.Join('.', (string[])[.. path[..^1], now])}` already exists, so no files changed");
            return null;
        }
        // Treat a fixed-point function and its float overload as one symbol.
        if (found.Count == 0 || found.Any(n => n.Text != found[0].Text || n.Page != found[0].Page)) {
            say(found.Count == 0 ? $"No declaration matches `{asked}`" : $"`{asked}` matches {found.Count} declarations; matches include {string.Join(", ", found.Take(12).Select(n => $"`{n.Text}` ({Line(n.Page, n.Item.Span)})"))}");
            return null;
        }
        var of = found[0];
        if (!Regex.IsMatch(now, "^[A-Za-z_][A-Za-z0-9_]*$")) {
            say($"`{now}` must be a single identifier; use `puckc move` to move declarations between modules");
            return null;
        }
        // Rename matching module items in the interface and its implementations together.
        var also = of.Path.Length < 2 ? [] : pages.Values.Where(p => p != of.Page && (p.Product?.Implements is { } i && (i == of.Page.Name || i == of.Page.Product?.Implements) || p.Name == of.Page.Product?.Implements)).ToList();
        if (of.Path.Length == 3 && Saved(of) && of.Page.In.Any(u => Is(of, u.Name) && u.From.Syntax.Child(SyntaxKind.Migrate) is { } m && m.Span.Start <= u.Name.At.Start && u.Name.At.End <= m.Span.End)) {
            say($"Rename canceled. Changing `{of.Text}` would alter a `migrate` block and could rerun it on upgraded saves. Keep the migration unchanged while older saves still need it.");
            return null;
        }
        foreach (var n in found) Renamed(n, now);
        if (of.Path.Length == 2) {
            foreach (var n in Names().Where(n => also.Contains(n.Page) && n.Path.Length == 2 && n.Path[1] == of.Path[1]).ToList()) Renamed(n, now);
        }
        return of;
    }

    /// <summary>Resolves a <c>File.puck:line:column</c> location to its local, parameter, or referenced declaration.</summary>
    Named? Placed(string asked) {
        if (Regex.Match(asked, @"^(?<file>.+\.puck):(?<line>\d+):(?<column>\d+)$") is not { Success: true } m) return null;
        var file = m.Groups["file"].Value.Replace('\\', '/');
        foreach (var p in pages.Values.Where(p => p.File.EndsWith(file, StringComparison.Ordinal))) {
            var source = p.Syntax.Tree.Source;
            var token = p.Syntax.Tree.Tokens.FirstOrDefault(t => t.Kind == TokenKind.Name && source.Position(t.Start) == (int.Parse(m.Groups["line"].Value), int.Parse(m.Groups["column"].Value)));
            if (token.Length == 0) continue;
            var note = p.Notes.FirstOrDefault(r => r.At == token.Span);
            if (note.Module == "local") {
                var declaration = Leaf(p.Syntax, int.Parse(note.Name));
                var function = declaration.Kind == SyntaxKind.Parameter ? Parent(p.Syntax, declaration).Declared : null;
                return new(p, [p.Name, function is { } f ? p.Syntax.TextOf(f) : "", "", note.Member!], declaration);
            }
            return Names(parameters: true).Where(n => n.Page == p && Head(n).Start == token.Start || note.At == token.Span && n.Page.In.Any(i => i.From == p && i.Name.At == token.Span && Is(n, i.Name))).Select(n => (Named?)n).FirstOrDefault();
        }
        return null;
    }

    static Syntax Leaf(Syntax s, int start) => s.Nodes.FirstOrDefault(n => n.Span.Start <= start && start < n.Span.End) is { Tree: not null } inner ? Leaf(inner, start) : s;

    /// <summary>Returns the declaring name token span for <paramref name="n"/>.</summary>
    static Span Head(Named n) => n.Item.Kind is SyntaxKind.Field or SyntaxKind.Member or SyntaxKind.EnumValue or SyntaxKind.Parameter ? n.Item.Token(TokenKind.Name)!.Value.Span
        : n.Path.Length == 1 ? n.Item.All(SyntaxKind.Raw).Any() ? n.Item.Tree.Tokens.First(t => t.Start > n.Item.Span.Start && n.Item.TextOf(t) == n.Path[0]).Span : n.Item.Token(TokenKind.Name, 1)!.Value.Span : n.Item.Declared!.Value.Span;

    static bool Is(Named n, Reference r) => n.Path.Length == 1 || n.Path.Length < 4 && (r.Name == n.Path[1] || r.Name == "State" && n.Path[1] == "state") && (n.Path.Length < 3 || r.Member == n.Path[2]);

    void Renamed(Named n, string now) {
        var (source, old) = (n.Page.Syntax.Tree.Source, n.Path[^1]);
        var local = n.Path.Length == 4;
        var head = local && n.Item.Kind != SyntaxKind.Parameter ? Span.At(0) : Head(n);
        if (local) {
            var start = n.Item.Kind == SyntaxKind.Parameter ? head.Start : n.Page.Notes.First(r => r.Module == "local" && r.Member == old && Leaf(n.Page.Syntax, int.Parse(r.Name)) == n.Item).Name is var at ? int.Parse(at) : 0;
            Edit(source, new(start, start + old.Length), now);
            foreach (var r in n.Page.Notes.Where(r => r.Module == "local" && r.Name == $"{start}")) Edit(source, r.At, now);
            if (n.Item.Kind == SyntaxKind.Parameter) {
                foreach (var (from, r) in n.Page.In.Where(u => u.Name.Name == n.Path[1] && u.Name.Use == Uses.Calls)) Named_(from, r.At, old, now);
                foreach (var (from, r) in n.Page.In.Where(u => u.Name.Name == $"{n.Path[1]}.question" && u.Name.Member == old)) Edit(from.Syntax.Tree.Source, r.At, now);
                // The key of a world has one name, in its head and in each function that it exports.
                foreach (var top in tops.Where(t => t.Kind == SyntaxKind.World && Checker.NameOf(t, 3) == old)) {
                    var exported = Exported(top).Select(e => (Of(top, e.Nodes[0].Text), e.TextOf(e.Token(TokenKind.Name)!.Value))).ToHashSet();
                    if (!exported.Contains((n.Page.Name, n.Path[1])) || !Edit(top.Tree.Source, top.Token(TokenKind.Name, 3)!.Value.Span, now)) continue;
                    foreach (var other in Names(parameters: true).Where(x => x.Path.Length == 4 && x.Path[3] == old && exported.Contains((x.Page.Name, x.Path[1]))).ToList()) Renamed(other, now);
                }
            }
            return;
        }
        Edit(source, head, now);
        foreach (var (from, r) in n.Page.In.Where(u => Is(n, u.Name))) {
            var text = from.Syntax.Tree.Source.Text;
            if (n.Path.Length == 1) {  // Module name precedes the dot.
                if (r.Use == Uses.Links) {
                    if (r.Name.Length == 0) Edit(from.Syntax.Tree.Source, r.At, now);
                } else if (from != n.Page && r.At.Start > old.Length && text.AsSpan(r.At.Start - old.Length - 1, old.Length + 1).SequenceEqual(old + ".")) {
                    Edit(from.Syntax.Tree.Source, new(r.At.Start - old.Length - 1, r.At.Start - 1), now);
                }
            } else if (text.AsSpan(r.At.Start, r.At.Length).SequenceEqual(old)) {
                Edit(from.Syntax.Tree.Source, r.At, now);
            }
        }
        if (n.Path.Length == 3) {
            // The member's name is a label where the struct is made, which has no reference of its own in a struct open in its lanes.
            foreach (var (from, r) in n.Page.In.Where(u => u.Name.Name == n.Path[1])) Named_(from, r.At, old, now);
        }
        if (n.Path.Length == 1) {
            foreach (var p in pages.Values) {
                foreach (var t in p.Syntax.All(SyntaxKind.Import).Concat(p.Syntax.All(SyntaxKind.Takes)).SelectMany(i => Enumerable.Range(i.First, i.End - i.First)).Select(p.Syntax.Tree.TokenAt).Append(p.Syntax.Has("implements") ? p.Syntax.Token(TokenKind.Name, 3) ?? default : default)) {
                    if (t.Length == old.Length && p.Syntax.TextOf(t) == old) Edit(p.Syntax.Tree.Source, t.Span, now);
                }
                // Update inputs and parameters referencing an instance of this module.
                foreach (var asks in p.Syntax.All(SyntaxKind.Input).Concat(p.Syntax.All(SyntaxKind.Function).SelectMany(f => f.Child(SyntaxKind.Parameters)?.All(SyntaxKind.Parameter) ?? [])).Where(x => x.Nodes.Count > 0 && x.Nodes[^1].Text == old)) {
                    Edit(p.Syntax.Tree.Source, asks.Nodes[^1].Span, now);
                }
            }
            foreach (var top in tops.Where(t => t.Kind is SyntaxKind.World or SyntaxKind.Node)) {
                foreach (var i in top.All(SyntaxKind.Instance).Concat(top.All(SyntaxKind.NodeEntry).SelectMany(e => e.All(SyntaxKind.Instance)))) {
                    if (i.Token(TokenKind.Name, i.Token(TokenKind.Colon) is null ? 0 : 1) is not { } t || i.TextOf(t) != old) continue;
                    Edit(top.Tree.Source, t.Span, now);
                    // Unaliased instances use their module name as their saved identity key.
                    if (top.Kind == SyntaxKind.World && i.Token(TokenKind.Colon) is null) {
                        Edit(top.Tree.Source, Span.At(i.Span.End), Lineage(i, old));
                        foreach (var given in top.All(SyntaxKind.Instance).SelectMany(x => x.Child(SyntaxKind.Arguments)?.All(SyntaxKind.Argument) ?? []).Where(x => x.Nodes[^1].Text == old)) {
                            Edit(top.Tree.Source, given.Nodes[^1].Span, now);
                        }
                        foreach (var instance in Exported(top).Select(e => e.Nodes[0]).Where(x => x.Text == old)) Edit(top.Tree.Source, instance.Span, now);
                    }
                }
            }
        }
        if (n.Path.Length == 2 || n.Path.Length == 3 && n.Path[1] == "state") {
            // Update the state fields and functions of this module that worlds export.
            foreach (var top in tops.Where(t => t.Kind == SyntaxKind.World)) {
                foreach (var e in Exported(top).Where(e => e.TextOf(e.Token(TokenKind.Name)!.Value) == old)) {
                    if (Of(top, e.Nodes[0].Text) == n.Page.Name) Edit(top.Tree.Source, e.Token(TokenKind.Name)!.Value.Span, now);
                }
            }
        }
        if (n.Path.Length == 1) {
        } else if (n.Item.Kind == SyntaxKind.Input) {
            // Update world and node argument bindings for the renamed input.
            foreach (var i in tops.SelectMany(t => t.All(SyntaxKind.Instance).Concat(t.All(SyntaxKind.NodeEntry).SelectMany(e => e.All(SyntaxKind.Instance))))) {
                if (Checker.NameOf(i, i.Token(TokenKind.Colon) is null ? 0 : 1) != n.Page.Name) continue;
                foreach (var a in i.Child(SyntaxKind.Arguments)?.All(SyntaxKind.Argument) ?? []) {
                    if (a.Token(TokenKind.Name) is { } name && a.TextOf(name) == old) Edit(i.Tree.Source, name.Span, now);
                }
            }
        } else if (n.Path.Length == 3 && Saved(n)) {
            Edit(source, Span.At(n.Item.Child(SyntaxKind.Lineage)?.Span.End ?? n.Item.Span.End), Lineage(n.Item, old));
        } else if (n.Item.Kind == SyntaxKind.ForeignFunction && !n.Item.Has("as") && Parent(n.Page.Syntax, n.Item).Token(TokenKind.String) is not null) {
            Edit(source, Span.At(n.Item.Span.End), $" as \"{old}\"");  // Preserve the external symbol name in the OS library.
        }
    }

    /// <summary>The module of an instance of a world.</summary>
    static string? Of(Syntax world, string instance) => world.All(SyntaxKind.Instance).FirstOrDefault(i => Checker.NameOf(i, 0) == instance) is { } i ? Checker.NameOf(i, i.Token(TokenKind.Colon) is null ? 0 : 1) : null;

    /// <summary>Returns the values <c>Instance.name</c> that a world exports.</summary>
    static IEnumerable<Syntax> Exported(Syntax world) => world.All(SyntaxKind.Export).Select(WorldChecker.ValueOf).Where(v => v is { Kind: SyntaxKind.Select, Nodes: [{ Kind: SyntaxKind.Name }] } && v.Token(TokenKind.Name) is not null);

    static string Lineage(Syntax item, string old) => item.Child(SyntaxKind.Lineage) is null ? $" from {old}" : $", {old}";

    static Syntax Parent(Syntax s, Syntax child) => s.Nodes.First(n => n.Span.Start <= child.Span.Start && child.Span.End <= n.Span.End) is var inner && inner.Nodes.Contains(child) || inner.Nodes.Count == 0 ? inner : inner.Kind is SyntaxKind.Parameters ? s : Parent(inner, child) is { Kind: SyntaxKind.Parameters } ? inner : Parent(inner, child);

    /// <summary>Renames matching named arguments at a call site.</summary>
    void Named_(Page p, Span callee, string old, string now) {
        if (Call(p, callee)?.Child(SyntaxKind.Arguments) is not { } args) return;
        foreach (var a in args.All(SyntaxKind.Argument)) {
            if (a.Token(TokenKind.Assign) is not null && a.Token(TokenKind.Name) is { } name && a.TextOf(name) == old) {
                Edit(args.Tree.Source, name.Span, now);
            }
        }
    }

    /// <summary>The modules that a loaded world plays.</summary>
    HashSet<string> Stateful => tops.Where(t => t.Kind == SyntaxKind.World).SelectMany(w => w.All(SyntaxKind.Instance)).Select(i => Checker.NameOf(i, i.Token(TokenKind.Colon) is null ? 0 : 1)!).ToHashSet(StringComparer.Ordinal);

    /// <summary>Estimates whether a field, member or variant belongs to state in a loaded world (<c>spec/layout.md §5</c>).</summary>
    bool Saved(Named n) {
        bool Its(string name, string? home, string at) => name == n.Path[1] && (home is "" or null ? at : home) == n.Page.Name;
        bool Holds(Ty t, string at) => t switch {
            Ty.Record r => Its(r.Name, r.Home, at) || r.Members.Any(m => Holds(m.Type, at)), Ty.Enum e => Its(e.Name, e.Home, at) || e.Values.Any(v => v.Of is { } of && Holds(of, at)),
            Ty.Array a => Holds(a.Element, at), Ty.Population p => Holds(p.Element, at), Ty.Maybe m => Holds(m.Of, at), _ => false,
        };
        var played = Stateful;
        return pages.Values.Any(p => played.Contains(p.Name) && p.Symbol is { } s && (p == n.Page && n.Path[1] == "state" || s.Fields.Any(f => Holds(f.Variable.Type, p.Name))));
    }

    /// <summary>Applies queued edits and formats each modified source file when it parses cleanly.</summary>
    Dictionary<string, Source> Edited() => changed.ToDictionary(c => c.Key, c => {
        var text = c.Value.Source.Text;
        foreach (var (at, with) in c.Value.Edits.OrderByDescending(e => e.At.Start).ThenByDescending(e => e.At.End)) text = text[..at.Start] + with + text[at.End..];
        var (d, made) = (new Diagnostics(), new Source(c.Key, text));
        return Front.Format(made, d) is { } formatted ? new Source(c.Key, formatted) : made;
    }, StringComparer.Ordinal);

    /// <summary>
    /// Checks the programs that hold an edited source as they will be, each module once, and gives their messages. Without any, <paramref name="changes"/> says
    /// what is no longer the same in one, where nothing may be: see <see cref="Unnamed"/> for what that leaves out. <paramref name="moved"/> are modules between which functions move.
    /// </summary>
    List<Diagnostic> Afterwards(Dictionary<string, Source> next, IReadOnlyCollection<Page>? moved, out string? changes) {
        // Links lead also to modules that a program does not hold.
        var standard = new Session();
        var after = new Session(Shelf, session.FunctionPieces) {
            Uncoded = true, Beyond = name => next.Values.FirstOrDefault(s => Regex.IsMatch(s.Text, $@"(?m)^(raw )?(module|interface) {name}\b")) ?? standard.Beyond(name),
        };
        after.Follow(session, alone: true);
        var programs = loaded.Zip(compiled).Where(p => p.First.Any(s => next.ContainsKey(s.Path))).Select(p => (Was: p.First, Now: p.First.Select(s => next.GetValueOrDefault(s.Path, s)).ToList(), Before: p.Second)).ToList();
        var made = programs.Select(p => after.Check(p.Now)).ToList();
        var wrong = made.SelectMany(c => c.All).Distinct().ToList();
        changes = null;
        if (wrong.Count > 0 || moved is null) return wrong;
        var places = moved.Select(p => $"{p.File} {tops.Where(t => t.Tree.Source.Path == p.File && t.Kind is SyntaxKind.Module or SyntaxKind.Interface).Select(t => t.Span.Start).Distinct().Order().ToList().IndexOf(p.Syntax.Span.Start)}").ToList();
        changes = programs.Zip(made).Select(p => Unnamed.Changed(p.First.Before, p.First.Was, p.Second, p.First.Now, places, Stateful)).FirstOrDefault(c => c is not null);
        return wrong;
    }

    static void Save(string root, Dictionary<string, Source> next) {
        foreach (var (file, source) in next) File.WriteAllText(Path.Combine(root, file), source.Text, new UTF8Encoding(false));
    }

    /// <summary>Checks the programs that hold an edited source, and that they mean the same, before writing. A later I/O failure can leave partial changes.</summary>
    bool Written(string root, string what, List<(Named Of, string Now)> done, bool anyway, Action<string> say) {
        var next = Edited();
        string? changes = null;
        var wrong = anyway ? [] : Afterwards(next, [], out changes);
        if (wrong.Count > 0 || changes is not null) {
            var why = wrong.OrderBy(d => d.Code != "N002").Select(d => $"{d}").Distinct().Take(done.Count > 1 ? 60 : 6);
            say($"Refused (no files written): {what}\n{string.Join('\n', changes is null ? why : [$"This rename would change more than names: {changes}"])}");
            return false;
        }
        foreach (var (of, now) in done.Where(d => d.Of.Path.Length == 1)) {
            var file = of.Page.File;
            var moved = Path.Combine(Path.GetDirectoryName(file)!, $"{now.ToLowerInvariant()}.puck").Replace('\\', '/');
            if (file == moved || Path.GetFileName(file) != $"{of.Page.Name.ToLowerInvariant()}.puck" || tops.Where(t => t.Tree.Source.Path == file).Select(t => t.Span).Distinct().Count() != 1) continue;
            if (Path.Exists(Path.Combine(root, moved))) {
                say($"`{moved}` already exists; choose a different module name or move that file first");
                return false;
            }
            File.Move(Path.Combine(root, file), Path.Combine(root, moved));
            next.Add(moved, next[file]);
            next.Remove(file);
            say($"  renamed {file} to {moved}");
        }
        Save(root, next);
        say($"{what}: updated {changed.Values.Sum(c => c.Edits.Count)} {(changed.Values.Sum(c => c.Edits.Count) == 1 ? "place" : "places")} in {changed.Count} {(changed.Count == 1 ? "file" : "files")} under {root}");
        // Report textual occurrences in docs and tests for manual review.
        var patterns = done.Where(d => d.Of.Path.Length is 1 or 2).Select(d => (Old: d.Of.Path[^1], d.Of)).Select(d => new Regex(d.Of.Path.Length == 2 ? $@"\b{d.Of.Page.Name}\.{d.Old}\b|`{d.Old}`" : $@"\b{d.Old}\b(?=[.`""])|\b{Regex.Escape($"{d.Of.Page.Name.ToLowerInvariant()}.puck")}")).ToList();
        foreach (var page in patterns.Count == 0 ? [] : new[] { "spec", "design", "src", "worlds", "bootstrap" }.Select(d => Path.Combine(root, d)).Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*.*", SearchOption.AllDirectories)).Where(f => f.EndsWith(".md", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal) && f.Contains("Laws") && !f.Contains("obj"))) {
            var line = 0;
            foreach (var l in File.ReadLines(page)) {
                line++;
                if (patterns.Exists(p => p.IsMatch(l))) say($"  look at {Path.GetRelativePath(root, page).Replace('\\', '/')}:{line}");
            }
        }
        return true;
    }
}
