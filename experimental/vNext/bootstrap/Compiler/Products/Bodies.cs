using System.Runtime.CompilerServices;
using System.Text;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>Computes content-addressed function hashes over PIR (<c>spec/plan.md §1</c>).</summary>
/// <remarks>
/// Hashes printed PIR (including names) together with each dependency name and available digest. Callees are hashed before callers. Import cycles (<c>N013</c>)
/// are forbidden. Functions on one cycle of calls are hashed together: each digest covers the text of all of them and what they call outside the cycle.
/// </remarks>
public static class Bodies {
    internal static Digest Hash(string text) => Digest.Of(Encoding.UTF8.GetBytes(text));

    /// <summary>What a function's own PIR says: the names it uses, in order of first use, and the digest of its text.</summary>
    /// <remarks>A <see cref="Function"/> never changes, so this is worked out once for each object. An edit leaves most functions the same objects.</remarks>
    internal sealed class Own(Function f) {
        static readonly ConditionalWeakTable<Function, Own> all = [];
        public static Own Of(Function f) => all.GetValue(f, static f => new(f));

        public string[] Uses => field ??= [.. Rewrite.All(f.Body).SelectMany<Instr, string>(i => i switch { Call c => [c.Callee, .. c.With.SelectMany(w => w.Symbols)], Lookup l => [l.Table], AddressOf a => [a.Symbol], Pir.Split s => [s.Body], HashValues => [Hashing.StartOutside, Hashing.FoldOutside], _ => [] }).Distinct()];
        public Digest Text => (text ??= new(Hash(Printer.Print(new Module("", Seq<PushBlock>.Empty, new[] { f }))))).Value;
        StrongBox<Digest>? text;
        /// <summary>How often it calls each function, and the symbols whose address it takes.</summary>
        public (IReadOnlyList<(string Callee, int Sites)> Calls, string[] Addressed) Sites => (sites ??= new(([.. Rewrite.All(f.Body).OfType<Call>().GroupBy(c => c.Callee, StringComparer.Ordinal).Select(g => (g.Key, g.Count()))],
            [.. Rewrite.All(f.Body).Select(i => i switch { AddressOf a => a.Symbol, Pir.Split s => s.Body, _ => null }).OfType<string>()]))).Value;
        StrongBox<(IReadOnlyList<(string, int)>, string[])>? sites;
        /// <summary>True once <see cref="WorkedOut"/> found no call in it with an argument that is a constant, so that no callee can change what it makes of it.</summary>
        public bool Unknowing { get; set; }
    }

    internal static string[] Uses(Function f) => Own.Of(f).Uses;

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
        var recursion = new Recursion(functions.Keys, name => Uses(functions[name]), name => functions[name].Counted);
        var cycles = recursion.IsEmpty ? [] : m.Functions.Where(f => recursion.Cycle(f.Name) != 0).GroupBy(f => recursion.Cycle(f.Name)).ToDictionary(c => c.Key, c => c.ToList());
        var together = new Dictionary<int, Digest>();
        // The digest of a cycle: every function of it, and the digests of what they call outside.
        Digest Cycle(int cycle) {
            if (!together.TryGetValue(cycle, out var all)) {
                together.Add(cycle, all = Hash(string.Concat(cycles[cycle].Select(f => Text(f, name => functions.ContainsKey(name) && recursion.Cycle(name) == cycle)))));
            }
            return all;
        }
        Digest One(Function f) {
            if (bodies.TryGetValue(f.Name, out var known)) {
                return known;
            }
            return bodies[f.Name] = Hash(recursion.Cycle(f.Name) is not 0 and var cycle ? $"{f.Name} {Cycle(cycle)}" : Text(f, _ => false));
        }
        string Text(Function f, Func<string, bool> inside) {
            // Include the module name because loop-bound fault messages embed it (spec/pir.md §3.1).
            var text = new StringBuilder(m.Name).Append('\n').Append(Printer.Print(bare with {
                Functions = new[] { f }, PushBlocks = m.PushBlocks.Where(p => p.Name == f.Push).ToArray(),
            }));
            foreach (var name in Uses(f)) {
                text.Append(name).Append(' ').Append(inside(name) ? "" : functions.TryGetValue(name, out var callee) ? One(callee) : others.TryGetValue(name, out var other) ? other : "").Append('\n');
            }
            return text.ToString();
        }
        // What a function calls is done before it, from a list and not by a call for each function of a chain, which
        // for a chain of thousands would not fit the stack. A cycle waits for what its functions call outside it.
        var waiting = new Stack<Function>();
        foreach (var f in m.Functions) {
            waiting.Push(f);
            while (waiting.Count > 0) {
                var next = waiting.Peek();
                if (bodies.ContainsKey(next.Name)) {
                    waiting.Pop();
                    continue;
                }
                var cycle = recursion.Cycle(next.Name);
                var first = (cycle == 0 ? [next] : cycles[cycle]).SelectMany(Uses)
                    .Where(name => functions.ContainsKey(name) && !bodies.ContainsKey(name) && (cycle == 0 || recursion.Cycle(name) != cycle)).Distinct(StringComparer.Ordinal).ToList();
                if (first.Count == 0) {
                    waiting.Pop();
                    One(next);
                } else {
                    foreach (var name in first) waiting.Push(functions[name]);
                }
            }
        }
        return bodies;
    }

    /// <summary>The names reached from <paramref name="roots"/>, breadth first.</summary>
    internal static IEnumerable<string> Named(IEnumerable<string> roots, IReadOnlyDictionary<string, Function> functions) {
        var (seen, waiting) = (new HashSet<string>(StringComparer.Ordinal), new Queue<string>(roots));
        while (waiting.TryDequeue(out var name)) {
            if (!seen.Add(name)) continue;
            yield return name;
            if (functions.TryGetValue(name, out var f)) {
                foreach (var used in Uses(f)) waiting.Enqueue(used);
            }
        }
    }

    /// <summary>Those of <see cref="Named"/> that are functions here.</summary>
    internal static IEnumerable<string> Reached(IEnumerable<string> roots, IReadOnlyDictionary<string, Function> functions) => Named(roots, functions).Where(functions.ContainsKey);

    /// <summary>Filters functions, tables, cells and externals by reachability, in breadth-first order from <paramref name="roots"/>. Leaves push blocks intact.</summary>
    public static Module Ordered(Module m, IEnumerable<string> roots) {
        var functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var places = Named(roots, functions).Select((name, at) => (name, at)).ToDictionary(StringComparer.Ordinal);
        T[] Reached<T>(Seq<T> all, Func<T, string> name) => [.. all.Where(x => places.ContainsKey(name(x))).OrderBy(x => places[name(x)])];
        return m with {
            Functions = Reached(m.Functions, f => f.Name), Tables = Reached(m.Tables, t => t.Name),
            Cells = Reached(m.Cells, c => c), Externals = Reached(m.Externals, e => e.Name),
        };
    }

    /// <summary>The text of a module that has the functions <paramref name="names"/> of others, such as <c>Primes.next</c>, by these names, and all that they call.</summary>
    internal static string Lent(IReadOnlyList<string> names, Func<string, Module?> find) {
        var others = new Dictionary<string, Module>(StringComparer.Ordinal);
        var waiting = new Queue<string>(names.Select(n => n[..n.IndexOf('.')]).Distinct());
        while (waiting.TryDequeue(out var library)) {
            if (others.ContainsKey(library) || find(library) is not { } found) continue;
            others.Add(library, found);
            foreach (var e in found.Externals.Where(e => e.Convention == Convention.Puck)) waiting.Enqueue(e.Library);
        }
        var none = new Module("lent", Seq<PushBlock>.Empty, Seq<Function>.Empty);
        if (others.Count == 0) return Printer.Print(none);
        var whole = Ordered(X64.Linker.Merge([none, .. others.Values]), names);
        var made = Versions.Made(whole);
        // `Versions` leaves an empty body for a function that takes others. The checker hands those over itself, so it
        // gets what was written, and nothing at all where a type is open too.
        var closed = made.Functions.Select(f => f.Name).Except(whole.Functions.Where(f => f.IsOpen).Select(f => f.Name)).ToHashSet(StringComparer.Ordinal);
        return Printer.Print(Ordered(made with {
            Functions = [.. made.Functions.Where(f => closed.Contains(f.Name)), .. whole.Functions.Where(f => f.Types == 0 && !closed.Contains(f.Name))],
        }, names));
    }

    /// <summary>Links items reachable from <paramref name="roots"/> together with imported modules returned by <paramref name="find"/>; includes shader stages when <paramref name="stages"/> is true.</summary>
    public static Module Linked(Module m, IReadOnlyList<string> roots, Func<string, Module?> find, bool stages = false, Versions.Origin? origin = null) {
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
        var whole = others.Count == 0 ? m : X64.Linker.Merge([m, .. others.Values], stages);
        return Versions.Made(whole, origin) is var made && (made != whole || others.Count > 0) ? Ordered(made, roots) : m;
    }
}
