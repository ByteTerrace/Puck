using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Tells a function what every call of it hands over: where all arguments of a parameter lie in a smaller range than its type has, the function begins
/// with a proof of that range, and its loops have the limits that follow (<see cref="LoopLimits"/>).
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
        var known = new Dictionary<string, Dictionary<string, Range>>(StringComparer.Ordinal);
        var ready = new Queue<string>(callers.Where(c => c.Value == 0).Select(c => c.Key));
        while (ready.TryDequeue(out var name)) {
            var f = functions[name];
            if (given.TryGetValue(name, out var ranges) && !kept.Contains(name)) {
                // A view's length keeps its name, so a loop over the view is told the range by that.
                known[name] = f.Params.Zip(ranges).Where(g => !g.Second.IsEmpty).ToDictionary(g => g.First.Name, g => g.Second, StringComparer.Ordinal);
                functions[name] = f = Told(f, ranges);
            }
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
        return m with { Functions = m.Functions.Select(f => LoopLimits.Run(m, functions[f.Name], known.GetValueOrDefault(f.Name))).ToArray() };
    }

    static bool Counts(PType t) => t.IsInt;

    /// <summary>Whether a function can be told anything: shader code and functions that the system calls have their own rules.</summary>
    static bool Told(Function f) => f.Stage == Stage.None && f.Inbound == Convention.Puck && f.Params.Any(p => Counts(p.Type));

    static Function Told(Function f, Range[] ranges) {
        var (proofs, now) = (new List<Instr>(), new Dictionary<string, Prove>(StringComparer.Ordinal));
        foreach (var (p, r) in f.Params.Zip(ranges)) {
            // The length of a view stays the parameter that the view names (Function.Holds).
            if (!Counts(p.Type) || r.IsEmpty || Range.Of(p.Type).Within(r) || f.Holds.Any(h => h.Times == p)) continue;
            var told = new Value(p.Name + "'given", p.Type);
            now.Add(p.Name, new Prove(told, p, r.Low, r.High, r.ExcludesZero));
            proofs.Add(now[p.Name]);
        }
        if (proofs.Count == 0) return f;
        Value Of(Value v) => now.TryGetValue(v.Name, out var told) ? told.Result : v;
        // A branch that no call takes may claim the opposite of what all calls hand over. There the parameter stays as nothing is known of it.
        bool Never(Instr i) => i is Prove p && now.TryGetValue(p.A.Name, out var told) && (p.High < told.Low || p.Low > told.High || p.NotZero && told.Low == 0 && told.High == 0);
        Region Region(Region r) => r with { Body = r.Body.Select(i => Never(i) ? i : Rewrite.Map(i, Of, v => v, Region)).ToArray() };
        return f with { Body = f.Body with { Body = proofs.Concat(Region(f.Body).Body).ToArray() } };
    }
}
