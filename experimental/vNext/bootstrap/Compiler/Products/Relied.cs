using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// What one function's code takes from others (<c>spec/plan.md §1</c>, "What a function relies on"): the sentence of each
/// function it calls, the facts that callee's declaration gives a caller, and the body of each imported callee it may copy
/// or run. A product's build key holds each function's record, so an edit to a sentence that keeps the callee's bytes still
/// rebuilds every caller that relied on it.
/// </summary>
/// <remarks>
/// Questions use the names of <see cref="Doors"/>: <c>Module.name</c> answers with the sentence of one declaration, an
/// imported one's interface entry or a local one's in the same encoding, and <c>Module.name()</c> with an imported body.
/// <c>every</c> sentences are sampled, never facts, so no question names them.
/// </remarks>
public static class Relied {
    // A law's plant reaches only the compiles of its own flow, never a law beside it.
    static readonly AsyncLocal<IReadOnlySet<string>?> forgotten = new(), unkeyed = new();
    static readonly IReadOnlySet<string> None = new HashSet<string>();
    /// <summary>For laws only: questions left out of each function's record, so that emission must refuse what relies on them.</summary>
    public static IReadOnlySet<string> Forgotten { get => forgotten.Value ?? None; set => forgotten.Value = value; }
    /// <summary>For laws only: questions left out of the build key and its reuse checks while the records keep them, as a key that forgot them would.</summary>
    public static IReadOnlySet<string> Unkeyed { get => unkeyed.Value ?? None; set => unkeyed.Value = value; }

    /// <summary>Returns each function's questions and their answers, sorted by question, for the module's functions, tick, begin, migrate, entry and shader stages.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<(string Question, Digest Answer)>> Of(ModuleSymbol m, IReadOnlyDictionary<string, ModuleInterface> imports, IReadOnlyDictionary<string, ModuleProduct> below) {
        var all = new Dictionary<string, IReadOnlyList<(string, Digest)>>(StringComparer.Ordinal);
        foreach (var f in m.Functions.Concat(new[] { m.Tick, m.Begin, m.Migrate, m.Entry }.OfType<FunctionSymbol>()).Concat(m.Passes.SelectMany(p => new[] { p.Vertex, p.Fragment }.OfType<FunctionSymbol>()))) {
            var facts = new SortedDictionary<string, Digest>(StringComparer.Ordinal);
            foreach (var (g, _) in f.Calls) {
                if (g != f) {
                    facts[$"{m.Name}.{g.Name}"] = Sentence(m, g);
                }
            }
            foreach (var (e, _) in f.OutsideCalls) {
                if (e.Convention == Convention.Puck && e.Library is { } library) {
                    var named = e.Symbol.Split(FunctionSymbol.Made)[0];
                    facts[$"{library}.{named}"] = imports.GetValueOrDefault(library)?.HashOf(named) ?? Digest.Zero;
                    facts[$"{library}.{e.Symbol}()"] = Doors.Called(library, e.Symbol, imports, below);
                }
            }
            all.TryAdd(f.Name, [.. facts.Where(x => !Forgotten.Contains(x.Key)).Select(x => (x.Key, x.Value))]);
        }
        return all;
    }

    /// <summary>The sentence of a local function: its declaration in the encoding of an interface entry, with ranges, result bound and effect.</summary>
    public static Digest Sentence(ModuleSymbol m, FunctionSymbol f) => new ModuleInterface(m.Name, Seq<(string, Ty)>.Empty,
        new[] { new InterfaceExport(f.Name, Signature.Of([], []), f.Parameters.Select(p => m.Outward(p.Type)).ToArray(), m.Outward(f.Result), f.Effect) { Names = f.Names, End = f.End, OutsideGpu = f.OutsideGpu?.Type, Asker = f.Asker } },
        Seq<Ty>.Empty, Seq<InterfaceConstant>.Empty, m.Raw).Hash;

    /// <summary>One function's record: SHA-256(tag("puck.relied.v1") ‖ compiler_id ‖ u32 n ‖ (str question ‖ D answer)*n).</summary>
    public static Digest Hash(Digest compiler, IReadOnlyList<(string Question, Digest Answer)> facts) {
        var w = new ByteWriter().D(compiler).U32((uint)facts.Count);
        foreach (var (q, a) in facts) {
            w.Str(q).D(a);
        }
        return Formats.Hash.Tagged("puck.relied.v1", w.ToArray());
    }

    /// <summary>Pairs for the build key, one <c>relied name</c> per function in declaration order.</summary>
    public static IEnumerable<(string Name, Digest Of)> Keyed(Digest compiler, IReadOnlyDictionary<string, IReadOnlyList<(string Question, Digest Answer)>> relied) =>
        relied.Select(r => ($"relied {r.Key}", Hash(compiler, [.. r.Value.Where(x => !Unkeyed.Contains(x.Question))])));

    /// <summary>
    /// Refuses code whose emission would take a fact from a callee that its function's record does not hold (<c>PIR14</c>):
    /// a call to a local function needs that function's sentence, and a call to an imported one its sentence and body.
    /// </summary>
    /// <remarks>Functions the compiler makes answer to the record of the one they were made from (the name before <c>'</c>).</remarks>
    public static void Refuse(Module pir, string module, IReadOnlyDictionary<string, IReadOnlyList<(string Question, Digest Answer)>> relied) {
        var externals = pir.Externals.ToDictionary(e => e.Name, StringComparer.Ordinal);
        var local = pir.Functions.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var f in pir.Functions) {
            var origin = f.Name.Split(FunctionSymbol.Made)[0];
            var held = (relied.GetValueOrDefault(f.Name) ?? relied.GetValueOrDefault(origin) ?? []).Select(r => r.Question).ToHashSet(StringComparer.Ordinal);
            foreach (var c in Rewrite.All(f.Body).OfType<Call>()) {
                string[] needs = externals.TryGetValue(c.Callee, out var e)
                    ? e.Convention == Convention.Puck ? [$"{e.Library}.{e.Symbol.Split(FunctionSymbol.Made)[0]}", $"{e.Library}.{e.Symbol}()"] : []
                    : local.Contains(c.Callee) && c.Callee.Split(FunctionSymbol.Made)[0] is var callee && callee != origin ? [$"{module}.{c.Callee}"] : [];
                if (needs.FirstOrDefault(n => !held.Contains(n)) is { } missing) {
                    throw new Refusal("PIR14", $"`@{f.Name}` calls `@{c.Callee}`, but its key does not record `{missing}`; the facts it would take from that callee are refused");
                }
            }
        }
    }
}
