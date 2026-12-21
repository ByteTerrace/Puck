using System.Runtime.CompilerServices;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Computes content-addressed function hashes over PIR (<c>spec/plan.md §1</c>).</summary>
/// <remarks>
/// Hashes printed PIR (including names) together with each dependency name and available digest.
/// Because recursion (<c>E004</c>) and import cycles (<c>N013</c>) are forbidden, callees are hashed before callers.
/// </remarks>
public static class Bodies {
    internal static Digest Hash(string text) => Digest.Of(Encoding.UTF8.GetBytes(text));

    /// <summary>What a function's own PIR says: the names it uses, in order of first use, and the digest of its text.</summary>
    /// <remarks>A <see cref="Function"/> never changes, so this is worked out once for each object. An edit leaves most functions the same objects.</remarks>
    internal sealed class Own(Function f) {
        static readonly ConditionalWeakTable<Function, Own> all = [];
        public static Own Of(Function f) => all.GetValue(f, static f => new(f));

        public string[] Uses => field ??= [.. Rewrite.All(f.Body).Select(i => i switch { Call c => c.Callee, Lookup l => l.Table, AddressOf a => a.Symbol, _ => null }).OfType<string>().Distinct()];
        public Digest Text => (text ??= new(Hash(Printer.Print(new Module("", Seq<PushBlock>.Empty, new[] { f }))))).Value;
        StrongBox<Digest>? text;
    }

    static string[] Uses(Function f) => Own.Of(f).Uses;

    /// <summary>Computes the content digest of every function in <paramref name="m"/>.</summary>
    /// <param name="elsewhere">Returns the digest of an imported function, or null to fall back to its name and signature.</param>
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
            // Include the module name because loop-bound fault messages embed it (spec/pir.md §3.1).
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

    /// <summary>Filters functions, tables, cells and externals by reachability, in breadth-first order from <paramref name="roots"/>. Leaves push blocks intact.</summary>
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

    /// <summary>Links items reachable from <paramref name="roots"/> together with imported modules returned by <paramref name="find"/>; includes shader stages when <paramref name="stages"/> is true.</summary>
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
}
