using System.Text;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Caches per-function artifacts across builds in one session (<c>spec/plan.md §1</c>, "Pieces of a function"): lowered PIR,
/// post-inlining body, and emitted machine code, keyed by everything each pass reads so edits rebuild only affected functions.
/// </summary>
/// <remarks>
/// Content digests enable early cutoff: functions whose inputs produce identical outputs are reused even when their module rebuilds.
/// Source positions are excluded from keys; cached code remaps <see cref="FunctionCode.Lines"/> to updated offsets.
/// </remarks>
public sealed class Pieces {
    /// <summary>Maximum cached entries per kind before clearing that cache.</summary>
    public const int Most = 1 << 15;
    readonly Dictionary<Digest, Function> lowered = [];
    readonly Dictionary<Digest, Inlining> inlined = [];
    readonly Dictionary<Digest, (FunctionCode Code, int[] Marks)> emitted = [];
    readonly Lock gate = new();
    /// <summary>Counts of functions lowered, inlined, and emitted fresh vs. reused from cache since session creation.</summary>
    public int Lowered, Inlined, Emitted, KeptLowered, KeptInlined, KeptEmitted;
    // Fault-injection flags stay scoped to the current async context so parallel tests cannot interfere.
    static readonly AsyncLocal<bool> alone = new(), unsited = new(), tableless = new();
    /// <summary>Test-only fault injection: hashes only the function's own tokens, omitting dependency records and module context.</summary>
    public static bool Alone { get => alone.Value; set => alone.Value = value; }
    /// <summary>Test-only fault injection: reuses cached inlining without verifying callee site counts.</summary>
    public static bool Unsited { get => unsited.Value; set => unsited.Value = value; }
    /// <summary>Test-only fault injection: omits table values from the emitter cache key.</summary>
    public static bool Tableless { get => tableless.Value; set => tableless.Value = value; }

    /// <summary>
    /// Call-site record checked by the inliner: callee digest, call-site count and whether it stayed emitted (<see cref="Counted"/> when consulted), and whether the call was inlined.
    /// </summary>
    public readonly record struct Asked(string Callee, Digest Made, int Sites, bool Kept, bool Counted, bool Inlined);
    /// <summary>Inlined function result, its digest, whether it stayed emitted itself, and its ordered call-site records.</summary>
    public sealed record Inlining((Function Function, int Size, bool Leaf) Result, Digest Digest, bool KeptSelf, IReadOnlyList<Asked> Asked);

    /// <summary>Returns the inliner cache key for a function (module name and own PIR); callees are revalidated on hit (<see cref="Asked"/>).</summary>
    internal static Digest InlineKey(string module, Function f) => Bodies.Hash($"puck.inline.v1\n{module}\n{Printer.Print(new Module("", Seq<PushBlock>.Empty, new[] { f }))}");
    internal static Digest Of(Function f) => Bodies.Hash(Printer.Print(new Module("", Seq<PushBlock>.Empty, new[] { f })));

    internal Inlining? Inline(Digest key) {
        lock (gate) {
            return inlined.TryGetValue(key, out var hit) ? hit : null;
        }
    }

    internal void Inline(Digest key, Inlining made, bool fresh) {
        lock (gate) {
            if (fresh) {
                if (inlined.Count >= Most) inlined.Clear();
                inlined[key] = made;
                Inlined++;
            } else {
                KeptInlined++;
            }
        }
    }

    /// <summary>Lowers <paramref name="f"/>, or returns the cached PIR for <paramref name="key"/>.</summary>
    internal Function Lower(Digest key, Func<Function> make) {
        lock (gate) {
            if (lowered.TryGetValue(key, out var hit)) {
                KeptLowered++;
                return hit;
            }
        }
        var made = make();
        lock (gate) {
            if (lowered.Count >= Most) lowered.Clear();
            lowered[key] = made;
            Lowered++;
        }
        return made;
    }

    /// <summary>
    /// Returns a function-key builder for lowering that hashes each function's tokens, location, dependency record (callee signatures, effects, and reachable imported bodies), and surrounding module declarations, constant/table values, layouts, non-call queries, and number inputs.
    /// </summary>
    /// <remarks>
    /// Checked function bodies depend on callees only through their signatures (constant evaluation values are already hashed). Editing a signature re-lowers callers; editing a body re-lowers only that function.
    /// </remarks>
    internal static Func<FunctionSymbol, string, Digest> LowerKeys(ModuleSymbol m, Seq<Seq<UInt128>> numbers, IReadOnlyDictionary<string, IReadOnlyList<(string Question, Digest Answer)>> relied) {
        var around = new StringBuilder("puck.lower.v2\n").Append(m.Name).Append('\n').Append(m.Source.Path).Append('\n');
        around.Append(string.Join(' ', numbers.Select(n => string.Join(',', n)))).Append('\n');
        foreach (var item in m.Syntax.Nodes.Where(i => i.Kind is not (SyntaxKind.Function or SyntaxKind.Tick or SyntaxKind.Begin or SyntaxKind.Migrate or SyntaxKind.Entry or SyntaxKind.Pass))) {
            around.Append(Builder.Tokens(item)).Append('\n');
        }
        foreach (var (name, c) in m.Constants) around.Append(name).Append(' ').Append(string.Join(',', c.Values)).Append('\n');
        foreach (var t in m.Tables) around.Append(t.Name).Append(' ').Append(t.Element).Append(' ').Append(string.Join(',', t.Values)).Append('\n');
        around.Append(m.State?.Hash).Append(' ').Append(m.Previous?.Hash).Append('\n');
        var called = relied.Values.SelectMany(r => r.Select(q => q.Question)).ToHashSet(StringComparer.Ordinal);
        foreach (var (q, a) in m.Asked.Where(q => !called.Contains(q.Question))) around.Append(q).Append(' ').Append(a).Append('\n');
        var context = Bodies.Hash(around.ToString());
        return (f, kind) => {
            var text = new StringBuilder();
            if (!Alone) {
                text.Append(context).Append(' ').Append(Relied.Sentence(m, f)).Append('\n');
                foreach (var (q, a) in relied.GetValueOrDefault(f.Name) ?? []) text.Append(q).Append(' ').Append(a).Append('\n');
            }
            return Bodies.Hash(text.Append($"{m.Name} {kind} {f.Name} {f.Chosen} {f.Inbound} {f.Syntax.Span.Start}\n{Builder.Tokens(f.Syntax)}").ToString());
        };
    }

    /// <summary>Returns instruction marks in walk order for remapping statement offsets on cache hits.</summary>
    static int[] Marks(Function f) => [.. Rewrite.All(f.Body).Select(i => i.Mark.At)];

    /// <summary>Emits <paramref name="f"/>, or returns cached machine code when emission inputs are unchanged.</summary>
    internal FunctionCode Emit(Module module, Function f, bool executable, Convention target, Tier tier, Func<FunctionCode> make) {
        var key = EmitKey(module, f, executable, target, tier);
        var marks = Marks(f);
        lock (gate) {
            if (emitted.TryGetValue(key, out var hit)) {
                KeptEmitted++;
                return hit.Marks.SequenceEqual(marks) ? hit.Code : Moved(hit.Code, hit.Marks, marks);
            }
        }
        var made = make();
        lock (gate) {
            if (emitted.Count >= Most) emitted.Clear();
            emitted[key] = (made, marks);
            Emitted++;
        }
        return made;
    }

    /// <summary>Remaps cached statement offsets when source positions shifted between identical instruction sequences.</summary>
    static FunctionCode Moved(FunctionCode code, int[] was, int[] now) {
        var map = new Dictionary<int, int>();
        foreach (var (a, b) in was.Zip(now)) map.TryAdd(a, b);
        return code with { Lines = [.. code.Lines.Select(l => (l.At, map.TryGetValue(l.Statement, out var s) ? s : l.Statement))] };
    }

    /// <summary>
    /// Hashes instruction-selection and emission inputs: the function's PIR, target settings, referenced externals, table elements and values (value numbering folds constant lookups), cells, and callee conventions and effects (value numbering merges pure calls).
    /// </summary>
    static Digest EmitKey(Module module, Function f, bool executable, Convention target, Tier tier) {
        var bare = new Module("", Seq<PushBlock>.Empty, Seq<Function>.Empty);
        var text = new StringBuilder("puck.emit.v1\n").Append(executable).Append(' ').Append(target).Append(' ').Append(tier).Append('\n')
            .Append(Printer.Print(bare with { Functions = new[] { f } }));
        foreach (var name in Rewrite.All(f.Body).Select(i => i switch { Call c => c.Callee, Lookup l => l.Table, AddressOf a => a.Symbol, _ => null }).OfType<string>().Distinct()) {
            text.Append(name).Append(' ');
            if (module.Externals.FirstOrDefault(e => e.Name == name) is { } e) text.Append(Printer.Print(bare with { Externals = new[] { e } }));
            else if (module.Tables.FirstOrDefault(t => t.Name == name) is { } t) text.Append($"table {t.Element} {(Tableless ? t.Values.Count : string.Join(',', t.Values))}");
            else if (module.Cells.Contains(name)) text.Append("cell");
            else if (module.Functions.FirstOrDefault(g => g.Name == name) is { } g) text.Append($"fn {g.Inbound} {g.Effect}");
            text.Append('\n');
        }
        return Bodies.Hash(text.ToString());
    }
}
