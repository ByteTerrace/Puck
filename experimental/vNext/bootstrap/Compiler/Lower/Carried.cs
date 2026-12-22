using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Carries a loop's vector lane by lane where the loop reads it only by lane and makes the next one from scalars: scalar
/// replacement of aggregates (Muchnick, <i>Advanced Compiler Design and Implementation</i>, §12.2) for loop-carried vectors.
/// </summary>
/// <remarks>
/// A vector carried whole stays in a vector register every iteration: its lanes are extracted for use and reinserted to be
/// carried, putting those moves on the loop's critical path. Carried by lane, each lane stays in its own register. The
/// loop's result is reconstructed once after the loop, and lanes extracted from it there read directly from the carried lanes.
/// </remarks>
public sealed class Carried {
    int copies;

    public static Function Run(Function f) => Rewrite.All(f.Body).Any(i => i is Loop l && l.Body.Params.Any(p => Whole(p.Type)))
        ? f with { Body = new Carried().Of(f.Body, new(StringComparer.Ordinal), new(StringComparer.Ordinal)) } : f;

    /// <summary>
    /// Returns whether a value of type <paramref name="t"/> can be carried as its lanes: an integer vector, but none of 32 bytes in more than
    /// four lanes, which no operation makes from as many scalars again.
    /// </summary>
    static bool Whole(PType t) => t.IsVector && t.IsInt && !(t.IsFull && t.Lanes > 4);

    /// <summary>
    /// Rewrites <paramref name="r"/> innermost loops first. <paramref name="lanes"/> maps constructed vectors in scope to their scalar lanes,
    /// and <paramref name="now"/> maps eliminated extracts in scope to their replacement lane values, visible to nested regions.
    /// </summary>
    Region Of(Region r, Dictionary<string, Value[]> lanes, Dictionary<string, Value> now) {
        var made = new List<Instr>();
        Value Use(Value v) => now.GetValueOrDefault(v.Name, v);
        foreach (var i in r.Body) {
            var next = Rewrite.Map(i, Use, v => v, inner => Of(inner, new(lanes, StringComparer.Ordinal), new(now, StringComparer.Ordinal)));
            switch (next) {
                case Construct c when c.Parts.All(p => !p.Type.IsVector) && c.Parts.Count == c.Result.Type.Lanes:
                    lanes[c.Result.Name] = [.. c.Parts];
                    break;
                case Extract e when lanes.TryGetValue(e.Vector.Name, out var known):
                    now[e.Result.Name] = known[e.Lane];
                    continue;
                case Loop l when Split(l, made, lanes):
                    continue;
            }
            made.Add(next);
        }
        return r with { Body = made.ToArray() };
    }

    /// <summary>
    /// Carries each qualifying slot of <paramref name="l"/> by lane: appends the initial lane extracts, the rewritten loop, and
    /// the reconstructed vector results to <paramref name="made"/>. Returns <see langword="true"/> if any slot qualified; otherwise emits nothing and returns <see langword="false"/>.
    /// </summary>
    bool Split(Loop l, List<Instr> made, Dictionary<string, Value[]> lanes) {
        var shift = l.Index ? 1 : 0;
        var next = (Next)l.Body.Body[^1];
        var defined = l.Body.Body.SelectMany(i => i.Defines.Select(d => (d.Name, i))).ToDictionary(x => x.Name, x => x.i, StringComparer.Ordinal);
        var all = Rewrite.All(l.Body).ToList();
        var split = new List<int>();
        for (var s = 0; s < l.Inits.Count; s++) {
            var p = l.Body.Params[s + shift];
            if (!Whole(p.Type)) {
                continue;
            }
            // Every reading takes one lane, and the next value is the same vector or one made from scalars in the body.
            var read = all.Where(i => i != next && i.Uses.Any(u => u.Name == p.Name)).ToList();
            var carried = next.Values[s];
            var taken = next.Values.Select((v, k) => (v, k)).Where(x => x.v.Name == p.Name).All(x => x.k == s);
            if (taken && read.All(i => i is Extract) && (carried.Name == p.Name || defined.GetValueOrDefault(carried.Name) is Construct c
                    && c.Parts.Count == p.Type.Lanes && c.Parts.All(x => !x.Type.IsVector))) {
                split.Add(s);
            }
        }
        if (split.Count == 0) {
            return false;
        }
        var suffix = $"^lane{++copies}";
        Value[] Lanes(Value v) => [.. Enumerable.Range(0, v.Type.Lanes).Select(k => new Value($"{v.Name}.{k}{suffix}", v.Type.Element))];
        var inits = new List<Value>();
        var parameters = new List<Value>(l.Body.Params.Take(shift));
        var results = new List<Value>();
        var after = new List<Instr>();
        var instead = new Dictionary<string, Value>(StringComparer.Ordinal);
        var nextValues = new List<Value>();
        Value Use(Value v) => instead.GetValueOrDefault(v.Name, v);
        for (var s = 0; s < l.Inits.Count; s++) {
            var p = l.Body.Params[s + shift];
            if (!split.Contains(s)) {
                inits.Add(l.Inits[s]);
                parameters.Add(p);
                results.Add(l.Results[s]);
                nextValues.Add(next.Values[s]);  // Mapped below, with the lanes' extracts known.
                continue;
            }
            var init = l.Inits[s];
            if (!lanes.TryGetValue(init.Name, out var given)) {
                given = Lanes(init);
                for (var k = 0; k < given.Length; k++) {
                    made.Add(new Extract(given[k], init, k) { Mark = l.Mark });
                }
                lanes[init.Name] = given;  // Another slot, or a later loop, that starts from the same vector takes the same lanes.
            }
            inits.AddRange(given);
            var mine = Lanes(p);
            parameters.AddRange(mine);
            foreach (var e in all.OfType<Extract>().Where(e => e.Vector.Name == p.Name)) {
                instead[e.Result.Name] = mine[e.Lane];
            }
            var carried = next.Values[s];
            nextValues.AddRange(carried.Name == p.Name ? mine : ((Construct)defined[carried.Name]).Parts);
            var outcome = Lanes(l.Results[s]);
            results.AddRange(outcome);
            after.Add(new Construct(l.Results[s], outcome) { Mark = l.Mark });
            lanes[l.Results[s].Name] = outcome;
        }
        // Drop the lanes' extracts; their uses read the carried lanes, through every region inside the body.
        Region Body(Region r) => r with { Body = r.Body.Where(i => !(i is Extract e && instead.ContainsKey(e.Result.Name))).Select(i => Rewrite.Map(i, Use, v => v, Body)).ToArray() };
        var body = Body(l.Body);
        var last = (Next)body.Body[^1];
        body = body with { Params = parameters.ToArray(), Body = body.Body.Take(body.Body.Count - 1).Append(last with { Values = nextValues.Select(Use).ToArray() }).ToArray() };
        made.Add(l with { Inits = inits.ToArray(), Results = results.ToArray(), Body = body });
        made.AddRange(after);
        return true;
    }
}
