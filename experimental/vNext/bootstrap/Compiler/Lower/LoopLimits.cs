using System.Numerics;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Lowers the limit of a loop that goes on while a counter is below an end to the turns that the ranges of its start and end allow. The front end takes the limit from
/// the type of the end, so <c>for f in faces</c> of a view parameter may turn as often as a view can be long, though its only caller gives <c>faces[0..count]</c>.
/// </summary>
static class LoopLimits {
    /// <param name="given">What the callers give, by the names of the parameters.</param>
    public static Function Run(Module m, Function f, IReadOnlyDictionary<string, Range>? given) {
        if (!Rewrite.All(f.Body).Any(i => i is Loop)) return f;
        var makers = new Dictionary<string, Instr>(StringComparer.Ordinal);
        foreach (var i in Rewrite.All(f.Body)) {
            foreach (var d in i.Defines) makers[d.Name] = i;
        }
        Func<Value, Range>? bounds = null;
        Range Of(Value v) => (bounds ??= Selector.Bounds(m, f, given))(v);

        // The turns after which `more` is false, or null if it says nothing of a counter of `l`. Where it is true, the next turn gets `next`.
        BigInteger? Turns(Loop l, IReadOnlyList<Value> next, Value more) {
            switch (makers.GetValueOrDefault(more.Name)) {
                case Binary { Op: Arith.And } both when both.Result.Type.Kind == Kind.Bool:
                    return Least(Turns(l, next, both.A), Turns(l, next, both.B));
                // Where the body can leave, the question is asked in the arm that stays, and the other one says no.
                case If { Else: { } other } one when one.Then.Body[^1] is Yield yes && other.Body[^1] is Yield no:
                    Value In(Yield arm, Value v) => one.Results.Zip(arm.Values, (result, value) => result.Name == v.Name ? value : null).FirstOrDefault(value => value is not null) ?? v;
                    var goes = No(In(yes, more)) ? no : No(In(no, more)) ? yes : null;
                    return goes is null ? null : Turns(l, [.. next.Select(v => In(goes, v))], In(goes, more));
                case Compare { Op: Cmp.Lt or Cmp.Le } c when c.A.Type.IsInt && !c.A.Type.IsVector:
                    var skipped = l.Index ? 1 : 0;
                    for (var k = 0; k < next.Count; k++) {
                        var counter = l.Body.Params[k + skipped];
                        if (makers.GetValueOrDefault(next[k].Name) is not Binary { Op: Arith.Add } step || step.A.Name != counter.Name
                            || makers.GetValueOrDefault(step.B.Name) is not Const || Of(step.B) is not { Low.Sign: > 0 } by || by.Low != by.High) continue;
                        // The counter is compared after its step, or before it as in `for i in a..=b`.
                        if (c.A.Name != next[k].Name && c.A.Name != counter.Name) continue;
                        var (start, end) = (Of(l.Inits[k]), Of(c.B));
                        if (start.IsEmpty || end.IsEmpty) return null;
                        var past = end.High + (c.Op == Cmp.Le ? 1 : 0) + (c.A.Name == counter.Name ? by.Low : 0);
                        // A counter that wraps would begin again below the end, also from a start that lies above it.
                        if (BigInteger.Max(past - 1, start.High) + by.Low > Range.Of(counter.Type).High && step.Mode != Mode.Proved) return null;
                        return BigInteger.Max(1, (past - start.Low + by.Low - 1) / by.Low);
                    }
                    return null;
                default:
                    return null;
            }
        }
        bool No(Value v) => makers.GetValueOrDefault(v.Name) is Const c && c.Lanes.All(x => x == 0);
        static BigInteger? Least(BigInteger? a, BigInteger? b) => a is null ? b : b is null ? a : BigInteger.Min(a.Value, b.Value);

        var lowered = new Dictionary<Instr, long>(ReferenceEqualityComparer.Instance);
        foreach (var l in Rewrite.All(f.Body).OfType<Loop>()) {
            if (l.Body.Body[^1] is Next { While: { } more } next && Turns(l, next.Values, more) is { } turns && turns < (l.Bound == 0 ? uint.MaxValue : l.Bound)) lowered.Add(l, (long)turns);
        }
        Instr Lowered(Instr i) {
            var made = Rewrite.Map(i, v => v, v => v, Region);
            return lowered.TryGetValue(i, out var turns) ? (Loop)made with { Bound = turns } : made;
        }
        Region Region(Region r) => r with { Body = r.Body.Select(i => i.Regions.Any() ? Lowered(i) : i).ToArray() };
        return lowered.Count == 0 ? f : f with { Body = Region(f.Body) };
    }
}
