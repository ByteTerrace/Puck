using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// The one key (spec/plan.md §1). A function is the hash of its PIR, where each function and table that it uses stands by its own hash and not by
/// its name: Unison's way. What is made of some functions has their hashes as its key, so it is made again when one of them changed, however far
/// below, and not when anything else did. The hash is taken before a body is put anywhere, no function calls itself (<c>E004</c>) and no imports go
/// round (<c>N013</c>), so each callee has its hash first.
/// </summary>
public static class Bodies {
    internal static Digest Hash(string text) => Digest.Of(Encoding.UTF8.GetBytes(text));

    static IEnumerable<string> Uses(Function f) =>
        Rewrite.All(f.Body).Select(i => i switch { Call c => c.Callee, Lookup l => l.Table, AddressOf a => a.Symbol, _ => null }).OfType<string>().Distinct();

    /// <summary>
    /// The hash of every function of a module. <paramref name="elsewhere"/> has those of the functions it imports; where it has none, the import
    /// stands by its name and signature.
    /// </summary>
    public static Dictionary<string, Digest> Of(Module m, Func<External, Digest?> elsewhere) {
        var bodies = new Dictionary<string, Digest>(StringComparer.Ordinal);
        var functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var others = new Dictionary<string, Digest>(StringComparer.Ordinal);
        var bare = new Module("", Seq<PushBlock>.Empty, Seq<Function>.Empty);
        foreach (var t in m.Tables) {
            others.Add(t.Name, Hash(Printer.Print(bare with { Tables = new[] { t } })));
        }
        foreach (var e in m.Externals) {
            others.Add(e.Name, elsewhere(e) ?? Hash(Printer.Print(bare with { Externals = new[] { e } })));
        }
        Digest One(Function f) {
            if (bodies.TryGetValue(f.Name, out var known)) {
                return known;
            }
            // Its own name is in it, for a loop that its bound ends says it (spec/pir.md §3.1).
            var text = new StringBuilder(m.Name).Append('\n').Append(Printer.Print(bare with {
                Functions = new[] { f }, PushBlocks = m.PushBlocks.Where(p => p.Name == f.Push).ToArray(),
            }));
            foreach (var name in Uses(f)) {
                text.Append(name).Append(' ').Append(functions.TryGetValue(name, out var callee) ? One(callee) : others.TryGetValue(name, out var other) ? other : "").Append('\n');
            }
            return bodies[f.Name] = Hash(text.ToString());
        }
        foreach (var f in m.Functions) {
            One(f);
        }
        return bodies;
    }

    /// <summary>
    /// What the roots reach, in the order in which they come to it. What is made of it then depends on their hashes alone, and not on where a
    /// function stands in its source.
    /// </summary>
    public static Module Ordered(Module m, IEnumerable<string> roots) {
        var places = new Dictionary<string, int>(StringComparer.Ordinal);
        var functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var waiting = new Queue<string>(roots);
        while (waiting.TryDequeue(out var name)) {
            if (places.TryAdd(name, places.Count) && functions.TryGetValue(name, out var f)) {
                foreach (var used in Uses(f)) {
                    waiting.Enqueue(used);
                }
            }
        }
        T[] Reached<T>(Seq<T> all, Func<T, string> name) => [.. all.Where(x => places.ContainsKey(name(x))).OrderBy(x => places[name(x)])];
        return m with {
            Functions = Reached(m.Functions, f => f.Name), Tables = Reached(m.Tables, t => t.Name),
            Cells = Reached(m.Cells, c => c), Externals = Reached(m.Externals, e => e.Name),
        };
    }

    /// <summary>What the roots reach, with the functions of others that they come to as far as <paramref name="find"/> has their modules; with <paramref name="stages"/> a shader's too.</summary>
    public static Module Linked(Module m, IReadOnlyList<string> roots, Func<string, Module?> find, bool stages = false) {
        m = Ordered(m, roots);
        var others = new Dictionary<string, Module>(StringComparer.Ordinal);
        void Include(Module caller) {
            foreach (var library in caller.Externals.Where(e => e.Convention == Convention.Puck).Select(e => e.Library)) {
                if (!others.ContainsKey(library) && find(library) is { } found) {
                    others.Add(library, found);
                    Include(found);
                }
            }
        }
        Include(m);
        return others.Count == 0 ? m : Ordered(X64.Linker.Merge([m, .. others.Values], stages), roots);
    }

    /// <summary>
    /// What a module's text names in others, each with the hash of how it is declared there. The checker reads no more of them, so a new export that
    /// nobody names checks nobody again. A name before a dot that is a module's and not imported is asked for too: it is refused. One that has an
    /// input from a module asks for all of its interface. What <paramref name="examples"/> ask for is told apart, since no product is made of them.
    /// </summary>
    public static IEnumerable<(string Name, Digest Declared)> Asked(Syntax module, IReadOnlyDictionary<string, ModuleInterface> imports, IReadOnlyCollection<string> known, bool examples = false) {
        var (tree, seen) = (module.Tree, new HashSet<string>(StringComparer.Ordinal));
        var asides = module.All(SyntaxKind.Example).ToList();
        string Text(int token) => tree.TokenAt(token) is var t ? tree.Source.Text.Substring(t.Start, t.Length) : "";
        foreach (var owner in examples ? [] : Checker.OwnersOf(module).Where(imports.ContainsKey)) {
            yield return ($"asks {owner}", imports[owner].Hash);
        }
        for (var i = module.First; i + 2 < module.End; i++) {
            if (tree.TokenAt(i).Kind != TokenKind.Name || tree.TokenAt(i + 1).Kind != TokenKind.Dot) {
                continue;
            }
            if (asides.Any(a => a.First <= i && i < a.End) != examples) {
                continue;
            }
            var (home, name) = (Text(i), Text(i + 2));
            if (imports.TryGetValue(home, out var face)) {
                if (seen.Add($"{home}.{name}")) {
                    yield return ($"{home}.{name}", face.HashOf(name));
                }
            } else if (known.Contains(home) && seen.Add(home)) {
                yield return (home, Digest.Zero);
            }
        }
    }
}
