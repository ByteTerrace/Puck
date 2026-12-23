using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Records what each function's generated code depends on (<c>spec/plan.md §1</c>, "What a function relies on"): callee signatures and reachable imported bodies.
/// </summary>
/// <remarks>
/// Build keys include each function's record, so signature edits rebuild callers even when callee code bytes stay identical.
/// Keys follow <see cref="Doors"/> naming: <c>Module.name</c> hashes a declaration signature, and <c>Module.name()</c> hashes an imported body.
/// <c>property</c> properties are sampled rather than proved and never appear as dependencies.
/// </remarks>
public static class Relied {
    /// <summary>Returns each function's questions and their answers, sorted by question, for the module's functions, tick, begin, migrate, entry and shader stages.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<(string Question, Digest Answer)>> Of(ModuleSymbol m, Func<string, ModuleInterface?> faces, IReadOnlyDictionary<string, ModuleProduct> below) {
        var all = new Dictionary<string, IReadOnlyList<(string, Digest)>>(StringComparer.Ordinal);
        foreach (var f in m.Functions.Concat(new[] { m.Tick, m.Begin, m.Migrate, m.Entry }.OfType<FunctionSymbol>()).Concat(m.Passes.SelectMany(p => p.Stages))) {
            var facts = new SortedDictionary<string, Digest>(StringComparer.Ordinal);
            foreach (var (g, _) in f.Calls) {
                if (g != f) {
                    facts[$"{m.Name}.{g.Name}"] = Sentence(m, g);
                }
            }
            foreach (var (e, _) in f.OutsideCalls) {
                if (e.Convention == Convention.Puck && e.Library is { } library) {
                    var named = e.Symbol.Split(FunctionSymbol.Made)[0];
                    facts[$"{library}.{named}"] = faces(library)?.HashOf(named) ?? Digest.Zero;
                    facts[$"{library}.{e.Symbol}()"] = Doors.Called(library, e.Symbol, faces, below);
                }
            }
            all.TryAdd(f.Name, [.. facts.Select(x => (x.Key, x.Value))]);
        }
        return all;
    }

    /// <summary>The same records with the functions of other modules that <paramref name="pir"/> calls and C# does not, as where the checker in Puck compares bytes by <c>Views.equal</c>.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<(string Question, Digest Answer)>> With(Module pir, IReadOnlyDictionary<string, IReadOnlyList<(string Question, Digest Answer)>> relied, Func<string, ModuleInterface?> faces, IReadOnlyDictionary<string, ModuleProduct> below) {
        var externals = pir.Externals.Where(e => e.Convention == Convention.Puck).ToDictionary(e => e.Name, StringComparer.Ordinal);
        var all = relied.ToDictionary(StringComparer.Ordinal);
        foreach (var f in pir.Functions) {
            string[] names = [Cycle.Written(f.Name.Split(FunctionSymbol.Block)[0]), f.Name.Split(FunctionSymbol.Made)[0]];
            // C# has no function that begins the state for tests of other modules.
            var begins = f.Name == "state'begun";
            if ((names.FirstOrDefault(all.ContainsKey) ?? (begins ? f.Name : null)) is not { } name) continue;
            var facts = new SortedDictionary<string, Digest>((all.GetValueOrDefault(name) ?? []).ToDictionary(r => r.Question, r => r.Answer), StringComparer.Ordinal);
            if (begins) facts.TryAdd($"{pir.Name}.begin", Digest.Zero);
            foreach (var c in Rewrite.All(f.Body).OfType<Call>()) {
                if (!externals.TryGetValue(c.Callee, out var e) || e.Library is not { } library) continue;
                var named = e.Symbol.Split(FunctionSymbol.Made)[0];
                facts.TryAdd($"{library}.{named}", faces(library)?.HashOf(named) ?? Digest.Zero);
                facts.TryAdd($"{library}.{e.Symbol}()", Doors.Called(library, e.Symbol, faces, below));
            }
            all[name] = [.. facts.Select(x => (x.Key, x.Value))];
        }
        return all;
    }

    /// <summary>Returns a local function's signature encoded as an interface entry, including ranges, result bound, and effect.</summary>
    public static Digest Sentence(ModuleSymbol m, FunctionSymbol f) => new ModuleInterface(m.Name, Seq<(string, Ty)>.Empty,
        new[] { new InterfaceExport(f.Name, Signature.Of([], []), f.Parameters.Select(p => m.Outward(f.Told(p.Type))).ToArray(), m.Outward(f.Told(f.Result)), f.Effect) { Names = f.Names, Facts = f.Facts, OutsideGpu = f.OutsideGpu?.Type, Asker = f.Asker } },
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
        relied.Select(r => ($"relied {r.Key}", Hash(compiler, r.Value)));

    /// <summary>
    /// Rejects code that would rely on a callee fact missing from its function's dependency record (<c>PIR14</c>).
    /// </summary>
    /// <remarks>Local calls require the callee signature; imported calls require both signature and body. Compiler-generated specializations reuse the origin function's record (before <c>'</c>).</remarks>
    public static void Refuse(Module pir, string module, IReadOnlyDictionary<string, IReadOnlyList<(string Question, Digest Answer)>> relied) {
        var externals = pir.Externals.ToDictionary(e => e.Name, StringComparer.Ordinal);
        var local = pir.Functions.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var f in pir.Functions) {
            var origin = f.Name.Split(FunctionSymbol.Made)[0];
            // A block for a behaviour stands in the record of the function that it is written in.
            var held = (relied.GetValueOrDefault(Cycle.Written(f.Name.Split(FunctionSymbol.Block)[0])) ?? relied.GetValueOrDefault(origin) ?? []).Select(r => r.Question).ToHashSet(StringComparer.Ordinal);
            foreach (var c in Rewrite.All(f.Body).OfType<Call>()) {
                string[] needs = externals.TryGetValue(c.Callee, out var e)
                    ? e.Convention == Convention.Puck ? [$"{e.Library}.{e.Symbol.Split(FunctionSymbol.Made)[0]}", $"{e.Library}.{e.Symbol}()"] : []
                    : local.Contains(c.Callee) && c.Callee.Split(FunctionSymbol.Made)[0] is var callee && callee != origin ? [$"{module}.{Cycle.Written(c.Callee)}"] : [];
                if (needs.FirstOrDefault(n => !held.Contains(n)) is { } missing) {
                    throw new Refusal("PIR14", $"`@{f.Name}` calls `@{c.Callee}`, but its dependency record is missing `{missing}`; rebuild the module");
                }
            }
        }
    }
}
