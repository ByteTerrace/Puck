using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Where a tick stores what its rule assigned. A member that an <c>if</c> gives its last value, and that nothing asks for after it, is stored in the
/// arms that assign it: the way through that leaves it alone then costs it neither a load nor a store, and no arm moves it into a register that both
/// must agree on. Each is stored as soon as its value is there.
/// </summary>
/// <remarks>
/// A store may come as early as that because a tick loads all it asks of its state and its inputs before its first statement (Lowering.Simulation), and
/// no other code runs meanwhile that reads them (spec/abi.md §1), so nothing can see the order.
/// </remarks>
static class Keeps {
    public static Function Run(Function tick, Pir.Store[] stores) {
        var loaded = tick.Body.Body.OfType<Load>().ToDictionary(l => l.Result.Name, l => (l.Address.Name, l.Offset));
        var uses = new Dictionary<string, int>(StringComparer.Ordinal);
        void Count(Region r) {
            foreach (var i in r.Body) {
                foreach (var v in i.Uses) { uses[v.Name] = uses.GetValueOrDefault(v.Name) + 1; }
                foreach (var inner in i.Regions) { Count(inner); }
            }
        }
        Count(tick.Body);
        return tick with { Body = In(tick.Body, stores) };

        Region In(Region region, IEnumerable<Pir.Store> list) {
            var body = region.Body.ToList();
            var made = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var n = 0; n < body.Count; n++) {
                foreach (var v in body[n] is If x ? x.Results : Seq<Value>.Empty) { made[v.Name] = n; }
            }
            var (here, within) = (new List<Instr>(), new Dictionary<int, List<Pir.Store>>());
            foreach (var s in list) {
                if (loaded.TryGetValue(s.Stored.Name, out var from) && from == (s.Address.Name, s.Offset)) {
                    continue;   // it holds this already
                }
                if (made.TryGetValue(s.Stored.Name, out var i) && uses.GetValueOrDefault(s.Stored.Name) == 0) {
                    if (!within.TryGetValue(i, out var there)) { within.Add(i, there = []); }
                    there.Add(s);
                } else {
                    here.Add(s);
                }
            }
            foreach (var (n, there) in within) {
                body[n] = Within((If)body[n], there);
            }
            // At once, so that a value waits in no register for the others; but after every load, since the member it overwrites may be loaded there.
            var first = body.FindLastIndex(i => i is Load) + 1;
            var after = new Dictionary<string, int>(StringComparer.Ordinal);
            for (var n = 0; n < body.Count; n++) {
                foreach (var v in body[n].Defines) { after[v.Name] = n + 1; }
            }
            var due = here.ToLookup(s => Math.Max(first, after.GetValueOrDefault(((Pir.Store)s).Stored.Name)));
            return region with { Body = body.SelectMany((i, n) => due[n].Append(i)).ToArray() };
        }

        If Within(If x, List<Pir.Store> list) {
            var at = x.Results.Select((v, i) => (v.Name, i)).ToDictionary(p => p.Name, p => p.i, StringComparer.Ordinal);
            var gone = list.Select(s => at[s.Stored.Name]).ToHashSet();
            Region Arm(Region r) {
                var yields = ((Yield)r.Body[^1]).Values;
                foreach (var i in gone) { uses[yields[i].Name]--; }
                var rest = r with { Body = r.Body.Take(r.Body.Count - 1).Append(new Yield(yields.Where((_, i) => !gone.Contains(i)).ToArray())).ToArray() };
                return In(rest, list.Select(s => s with { Stored = yields[at[s.Stored.Name]] }));
            }
            var made = x with { Results = x.Results.Where((_, i) => !gone.Contains(i)).ToArray(), Then = Arm(x.Then), Else = Arm(x.Else!) };
            return made.Results.Count == 0 && made.Else!.Body.Count == 1 ? made with { Else = null } : made;
        }
    }
}
