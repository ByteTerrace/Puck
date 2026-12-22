using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Tells a function what every call of it hands over: where all arguments of a parameter lie in a smaller range than its type has, the function begins
/// with a proof of that range.
/// </summary>
/// <remarks>
/// Interprocedural range propagation (Callahan, Cooper, Kennedy, and Torczon, <i>Interprocedural Constant Propagation</i>, 1986, with ranges for constants).
/// A division of <c>i128</c> that only gets positive divisors of one word is then one instruction instead of a call. Callers are read before the
/// functions that they call, so ranges travel down a chain of calls. A function on a cycle of calls learns nothing, and neither does one that only such a one calls.
/// </remarks>
static class ArgumentRanges {
    /// <param name="kept">The functions that are called from elsewhere too, or whose address is taken.</param>
    public static Module Run(Module m, IReadOnlySet<string> kept) {
        var functions = m.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var callers = m.Functions.ToDictionary(f => f.Name, _ => 0, StringComparer.Ordinal);
        List<string> Callees(Function f) => [.. Bodies.Own.Of(f).Sites.Calls.Select(c => c.Callee).Where(functions.ContainsKey)];
        foreach (var callee in m.Functions.SelectMany(Callees)) callers[callee]++;
        var given = new Dictionary<string, Range[]>(StringComparer.Ordinal);
        var ready = new Queue<string>(callers.Where(c => c.Value == 0).Select(c => c.Key));
        while (ready.TryDequeue(out var name)) {
            var f = functions[name];
            if (given.TryGetValue(name, out var ranges) && !kept.Contains(name)) functions[name] = f = Told(f, ranges);
            if (Callees(f) is not { Count: > 0 } callees) continue;
            var bounds = Selector.Bounds(m, f);
            foreach (var c in Rewrite.All(f.Body).OfType<Call>().Where(c => functions.TryGetValue(c.Callee, out var g) && !kept.Contains(c.Callee) && Told(g))) {
                var had = given.TryGetValue(c.Callee, out var r) ? r : given[c.Callee] = [.. c.Args.Select(_ => Range.Nothing)];
                for (var k = 0; k < had.Length; k++) {
                    if (Counts(c.Args[k].Type)) had[k] = had[k].Join(bounds(c.Args[k]));
                }
            }
            foreach (var callee in callees) {
                if (--callers[callee] == 0) ready.Enqueue(callee);
            }
        }
        return m with { Functions = m.Functions.Select(f => functions[f.Name]).ToArray() };
    }

    static bool Counts(PType t) => t.IsInt;

    /// <summary>Whether a function can be told anything: shader code and functions that the system calls have their own rules.</summary>
    static bool Told(Function f) => f.Stage == Stage.None && f.Inbound == Convention.Puck && f.Params.Any(p => Counts(p.Type));

    static Function Told(Function f, Range[] ranges) {
        var (proofs, now) = (new List<Instr>(), new Dictionary<string, Value>(StringComparer.Ordinal));
        foreach (var (p, r) in f.Params.Zip(ranges)) {
            // The length of a view stays the parameter that the view names (Function.Holds).
            if (!Counts(p.Type) || r.IsEmpty || Range.Of(p.Type).Within(r) || f.Holds.Any(h => h.Times == p)) continue;
            var told = new Value(p.Name + "'given", p.Type);
            proofs.Add(new Prove(told, p, r.Low, r.High, r.ExcludesZero));
            now.Add(p.Name, told);
        }
        if (proofs.Count == 0) return f;
        Value Of(Value v) => now.GetValueOrDefault(v.Name, v);
        Region Region(Region r) => r with { Body = r.Body.Select(i => Rewrite.Map(i, Of, v => v, Region)).ToArray() };
        return f with { Body = f.Body with { Body = proofs.Concat(Region(f.Body).Body).ToArray() } };
    }
}
