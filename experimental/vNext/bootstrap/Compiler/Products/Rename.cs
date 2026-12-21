using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Puck.Executables;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Renames symbols using resolved references and text matches in comments. Rejects detected changes to code or shader bytes.</summary>
public sealed partial class ReferencePages {
    readonly Dictionary<string, (Source Source, HashSet<(Span At, string Text)> Edits)> changed = new(StringComparer.Ordinal);

    void Edit(Source source, Span at, string text) {
        if (!changed.TryGetValue(source.Path, out var c)) changed.Add(source.Path, c = (source, []));
        c.Edits.Add((at, text));
    }

    /// <summary>Renames the symbol identified by <paramref name="asked"/> (dotted suffix, parameter, or <c>File.puck:line:column</c>) to <paramref name="now"/>.</summary>
    public static int Rename(IReadOnlyList<IReadOnlyList<string>> programs, string asked, string now, Action<string> say) {
        var made = new ReferencePages();
        if (made.Load(programs, out var root) is { Count: > 0 } wrong) {
            foreach (var d in wrong) say($"{d}");
            return 1;
        }
        var path = asked.Split('.');
        var every = made.Names(parameters: true).ToList();
        List<Named> Ending(string[] path) => [.. every.Where(n => n.Ends(path))];
        var found = made.Placed(asked) is { } placed ? [placed] : Ending(path);
        if (path.Length == 1 && found.Any(n => n.Path.Length < 4)) found.RemoveAll(n => n.Path.Length == 4);
        if (found.Count == 0 && Ending([.. path[..^1], now]).Count > 0) {
            say($"`{asked}` is not present; `{string.Join('.', (string[])[.. path[..^1], now])}` already exists, so no files changed");
            return 0;
        }
        // Treat a fixed-point function and its float overload as one symbol.
        if (found.Count == 0 || found.Any(n => n.Text != found[0].Text || n.Page != found[0].Page)) {
            say(found.Count == 0 ? $"No declaration matches `{asked}`" : $"`{asked}` matches {found.Count} declarations; matches include {string.Join(", ", found.Take(12).Select(n => $"`{n.Text}` ({made.Line(n.Page, n.Item.Span)})"))}");
            return 1;
        }
        var of = found[0];
        if (!Regex.IsMatch(now, "^[A-Za-z_][A-Za-z0-9_]*$")) {
            say($"`{now}` must be a single identifier; use `puckc move` to move declarations between modules");
            return 1;
        }
        // Rename matching module items in the interface and its implementations together.
        var also = of.Path.Length < 2 ? [] : made.pages.Values.Where(p => p != of.Page && (p.Symbol?.Implements is { } i && (i == of.Page.Name || i == of.Page.Symbol?.Implements) || p.Name == of.Page.Symbol?.Implements)).ToList();
        if (of.Path.Length == 3 && made.Saved(of) && of.Page.In.Any(u => Is(of, u.Name) && u.From.Syntax.Child(SyntaxKind.Migrate) is { } m && m.Span.Start <= u.Name.At.Start && u.Name.At.End <= m.Span.End)) {
            say($"Rename canceled. Changing `{of.Text}` would alter a `migrate` block and could rerun it on upgraded saves. Keep the migration unchanged while older saves still need it.");
            return 1;
        }
        foreach (var n in found) made.Renamed(n, now);
        if (of.Path.Length == 2) {
            foreach (var n in made.Names().Where(n => also.Contains(n.Page) && n.Path.Length == 2 && n.Path[1] == of.Path[1]).ToList()) made.Renamed(n, now);
        }
        if (!made.Written(root, $"{of.Text} -> {now}", of, now, say)) return 1;
        say($"Refactoring (paths omitted): puckc rename {(made.Placed(asked) is null ? of.Text : asked)} {now}");
        return 0;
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
                Commented(n.Page, Parent(n.Page.Syntax, n.Item), [old], now);
            }
            return;
        }
        Edit(source, head, now);
        foreach (var (from, r) in n.Page.In.Where(u => Is(n, u.Name))) {
            var text = from.Syntax.Tree.Source.Text;
            if (n.Path.Length == 1) {  // Module name precedes the dot.
                if (from != n.Page && r.Use != Uses.Mentions && r.At.Start > old.Length && text.AsSpan(r.At.Start - old.Length - 1, old.Length + 1).SequenceEqual(old + ".")) Edit(from.Syntax.Tree.Source, new(r.At.Start - old.Length - 1, r.At.Start - 1), now);
                else if (r.Use == Uses.Mentions && text.AsSpan(r.At.Start).StartsWith(old + ".")) Edit(from.Syntax.Tree.Source, new(r.At.Start, r.At.Start + old.Length), now);
                continue;
            }
            // Doc comments store the full dotted path; code references store only the trailing segment.
            var at = r.At.Start;
            foreach (var part in text.Substring(r.At.Start, r.At.Length).Split('.')) {
                if (part == old) Edit(from.Syntax.Tree.Source, new(at, at + old.Length), now);
                at += part.Length + 1;
            }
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
                    if (top.All(SyntaxKind.Instance).Any(i => Checker.NameOf(i, 0) == e.Nodes[0].Text && Checker.NameOf(i, i.Token(TokenKind.Colon) is null ? 0 : 1) == n.Page.Name)) Edit(top.Tree.Source, e.Token(TokenKind.Name)!.Value.Span, now);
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
        foreach (var p in pages.Values) Commented(p, p.Syntax, p == n.Page ? n.Path.Length == 3 ? [$"{n.Path[1]}.{old}"] : [old, $"{p.Name}.{old}"] : n.Path.Length == 1 ? [old] : [string.Join('.', n.Path)], now);
        if (n.Path.Length == 3) Commented(n.Page, Parent(n.Page.Syntax, n.Item), [old], now);
    }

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

    /// <summary>Renames matching backticked paths in single-line comments preceding or inside <paramref name="item"/>.</summary>
    void Commented(Page p, Syntax item, string[] paths, string now) {
        var tree = p.Syntax.Tree;
        for (var i = item.First; i < item.End; i++) {
            var t = tree.TokenAt(i);
            var trivia = tree.Source.Text.Substring(t.Start - t.Trivia, t.Trivia);
            foreach (Match comment in Regex.Matches(trivia, "//[^\n]*")) {
                foreach (Match code in Regex.Matches(comment.Value, "`[^`]*`")) {
                    foreach (var path in paths) {
                        foreach (Match m in Regex.Matches(code.Value, Words.Quoted + $@"|(?<![\w.])(?<name>{Regex.Escape(path)})(?!\w)")) {
                            if (!m.Groups["name"].Success) continue;
                            var end = t.Start - t.Trivia + comment.Index + code.Index + m.Index + m.Length;
                            Edit(tree.Source, new(end - path.Split('.')[^1].Length, end), now);
                        }
                    }
                }
            }
        }
    }

    /// <summary>Estimates whether a field, member or variant belongs to state in a loaded world (<c>spec/layout.md §5</c>).</summary>
    bool Saved(Named n) {
        var played = tops.Where(t => t.Kind == SyntaxKind.World).SelectMany(w => w.All(SyntaxKind.Instance)).Select(i => Checker.NameOf(i, i.Token(TokenKind.Colon) is null ? 0 : 1)).ToHashSet();
        bool Holds(Ty t) => t switch { Ty.Record r => (r.Home is "" or null ? null : r.Home, r.Name) is var (home, name) && name == n.Path[1] && (home ?? n.Page.Name) == n.Page.Name || r.Members.Any(m => Holds(m.Type)), Ty.Enum e => e.Name == n.Path[1], Ty.Array a => Holds(a.Element), _ => false };
        return pages.Values.Any(p => played.Contains(p.Name) && p.Symbol is { } s && (p == n.Page && n.Path[1] == "state" || s.Fields.Any(f => Holds(f.Variable.Type))));
    }

    /// <summary>Applies queued edits and formats each modified source file when it parses cleanly.</summary>
    Dictionary<string, Source> Edited() => changed.ToDictionary(c => c.Key, c => {
        var text = c.Value.Source.Text;
        foreach (var (at, with) in c.Value.Edits.OrderByDescending(e => e.At.Start).ThenByDescending(e => e.At.End)) text = text[..at.Start] + with + text[at.End..];
        var (d, made) = (new Diagnostics(), new Source(c.Key, text));
        var tree = Parser.Parse(made, d);
        return d.Any ? made : new Source(c.Key, Formatter.Format(tree));
    }, StringComparer.Ordinal);

    static void Save(string root, Dictionary<string, Source> next) {
        foreach (var (file, source) in next) File.WriteAllText(Path.Combine(root, file), source.Text, new UTF8Encoding(false));
    }

    /// <summary>Checks affected programs and compares available code digests before writing. A later I/O failure can leave partial changes.</summary>
    bool Written(string root, string what, Named of, string now, Action<string> say) {
        var next = Edited();
        var touched = loaded.Where(p => p.Any(s => next.ContainsKey(s.Path))).ToList();
        var why = new string?[touched.Count];
        Checker.Nameless.Value = true;
        Parallel.For(0, touched.Count, i => {
            var now = new Session().Compile([.. touched[i].Select(s => next.GetValueOrDefault(s.Path, s))], false);
            why[i] = now.All.Count > 0 ? string.Join('\n', now.All.OrderBy(d => d.Code != "N002").Take(6)) : Codes(new Session().Compile(touched[i], false)).Zip(Codes(now)).FirstOrDefault(c => c.First.Code != c.Second.Code) is { First.Name: { } name } ? $"compiled bytes changed for `{name}`" : null;
        });
        if (why.FirstOrDefault(w => w is not null) is { } no) {
            say($"Refused (no files written): {what}\n{no}");
            return false;
        }
        var (file, named) = (of.Page.File, $"{of.Page.Name.ToLowerInvariant()}.puck");
        var moved = Path.Combine(Path.GetDirectoryName(file)!, $"{now.ToLowerInvariant()}.puck").Replace('\\', '/');
        if (of.Path.Length == 1 && file != moved && Path.GetFileName(file) == named
            && tops.Where(t => t.Tree.Source.Path == file).Select(t => t.Span).Distinct().Count() == 1) {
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
        say($"{what}: updated {changed.Values.Sum(c => c.Edits.Count)} {(changed.Values.Sum(c => c.Edits.Count) == 1 ? "place" : "places")} in {changed.Count} {(changed.Count == 1 ? "file" : "files")} under {root}: {string.Join(", ", next.Keys)}. No difference in compared code or shader bytes across {touched.Count} {(touched.Count == 1 ? "program" : "programs")}");
        // Report textual occurrences in docs and tests for manual review.
        var old = of.Path.Length is 2 or 1 ? of.Path[^1] : null;
        foreach (var page in old is null ? [] : new[] { "spec", "design", "src", "worlds", "bootstrap" }.Select(d => Path.Combine(root, d)).Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*.*", SearchOption.AllDirectories)).Where(f => f.EndsWith(".md", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal) && f.Contains("Laws") && !f.Contains("obj"))) {
            var line = 0;
            foreach (var l in File.ReadLines(page)) {
                line++;
                if (Regex.IsMatch(l, of.Path.Length == 2 ? $@"\b{of.Page.Name}\.{old}\b|`{old}`" : $@"\b{old}\b(?=[.`""])|\b{Regex.Escape(named)}")) say($"  look at {Path.GetRelativePath(root, page).Replace('\\', '/')}:{line}");
            }
        }
        return true;
    }

    /// <summary>Hashes image text and constants or available executable bytes, plus shaders, in source order. An entryless program can use standalone code and tables.</summary>
    static IEnumerable<(string Name, string Code)> Codes(Compiled c) => c.Modules.Values.OrderBy(m => m.Symbol!.Source.Path, StringComparer.Ordinal).ThenBy(m => m.Symbol!.Syntax.Span.Start).Select(m => {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (m.Code is { } image) {
            hash.AppendData(image.Text);
            hash.AppendData(image.Const);
        } else if (m.Symbol!.Entry is not null) {
            foreach (var platform in new[] { ExecutablePlatform.Windows, ExecutablePlatform.Linux }) {
                try {
                    var program = Builder.Executable(m, c.Modules, platform);
                    hash.AppendData(platform == ExecutablePlatform.Windows ? PeWriter.Write(program) : ElfWriter.Write(program));
                } catch (Refusal) { }  // Skip refused links, including incompatible OS targets.
            }
        } else if (c.Modules.Values.All(x => x.Symbol!.Entry is null)) {
            var code = X64.Linker.Compile(m.Pir!, [.. m.Pir!.Functions.Where(f => f.Stage == Stage.None && f.Effect != Effect.Gpu).Select(f => f.Name)], true, m.Pir.Externals.FirstOrDefault(e => e.Convention != Convention.Puck)?.Convention);
            hash.AppendData(code.Text);
            hash.AppendData(code.Tables);
        }
        foreach (var pass in m.Passes) {
            hash.AppendData(m.Bytes[pass.Vertex]);
            if (!pass.Fragment.IsZero) hash.AppendData(m.Bytes[pass.Fragment]);
        }
        return (m.Name, Convert.ToHexString(hash.GetHashAndReset()));
    });
}
