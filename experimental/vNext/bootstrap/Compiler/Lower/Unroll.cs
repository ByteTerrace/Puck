using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Fully unrolls small fixed-trip loops and unrolls short even-trip loops by a factor of two (Dongarra and Hinds,
/// <i>Unrolling Loops in FORTRAN</i>, SP&amp;E 1979).
/// </summary>
/// <remarks>
/// This pass requires a loop without a <c>while</c> guard. Full unrolling makes indices constant and can keep carries in flags.
/// Unrolling by two halves the number of back-edge tests (the Zen 2 model allows one taken branch per cycle).
/// Running before value numbering exposes constant operands to subsequent passes. <see cref="Abreast"/> runs between the two: it wants short loops gone from a step, and
/// the loop itself still one step at a time.
/// </remarks>
public sealed class Unroll(bool twice) {
    /// <summary>Maximum trip count and total operation cost for full unrolling, with a higher cost limit when the loop contains a table lookup.</summary>
    const int Turns = 12, Written = 96, WithLookup = 384;
    /// <summary>Maximum per-iteration operation cost and minimum trip count for 2x unrolling.</summary>
    const int Short = 16, Many = 16;

    int copies;
    /// <summary>The end of the next new name. The two passes of one function never make the same.</summary>
    string Copy() => $"{++copies}{(twice ? "t" : "")}";

    /// <summary>Unrolls the short loops of <paramref name="f"/> fully.</summary>
    public static Function Fully(Function f) => Run(f, false);
    /// <summary>Unrolls what loops are left by a factor of two, where their steps are short.</summary>
    public static Function ByTwo(Function f) => Run(f, true);

    static Function Run(Function f, bool twice) => Rewrite.All(f.Body).Any(i => i is Loop) ? f with { Body = new Unroll(twice).Of(f.Body, new(StringComparer.Ordinal)) } : f;

    /// <summary>Returns <paramref name="r"/> with loops unrolled innermost-first, substituting values from <paramref name="now"/>.</summary>
    Region Of(Region r, Dictionary<string, Value> now) {
        var made = new List<Instr>();
        Value Use(Value v) => now.GetValueOrDefault(v.Name, v);
        foreach (var i in r.Body) {
            var next = Rewrite.Map(i, Use, v => v, inner => Of(inner, now));
            if (next is not Loop l || l.Bound < 2 || ((Next)l.Body.Body[^1]).While is not null || Size(l.Body) is not { } size) {
                made.Add(next);
            } else if (!twice && l.Bound <= Turns && (size * l.Bound <= Written ||
                    size * l.Bound <= WithLookup && Rewrite.All(l.Body).Any(i => i is Lookup))) {
                var given = l.Inits.ToArray();
                for (var turn = 0; turn < l.Bound; turn++) {
                    var index = new Value($"turn^{Copy()}", PType.U32);
                    if (l.Index) {
                        made.Add(new Const(index, new[] { (UInt128)turn }));
                    }
                    given = Turn(l, index, given, made);
                }
                foreach (var (result, value) in l.Results.Zip(given)) {
                    now[result.Name] = value;
                }
            } else if (twice && l.Bound >= Many && l.Bound % 2 == 0 && size <= Short) {
                Twice(l, made);
            } else {
                made.Add(next);
            }
        }
        return r with { Body = made.ToArray() };
    }

    /// <summary>Appends one unrolled iteration of <paramref name="l"/> with fresh value names and returns the carried values for the next iteration.</summary>
    Value[] Turn(Loop l, Value index, Value[] given, List<Instr> made) {
        var suffix = $"^{Copy()}";
        var now = new Dictionary<string, Value>(StringComparer.Ordinal);
        foreach (var (p, v) in l.Body.Params.Zip(l.Index ? given.Prepend(index) : given)) {
            now[p.Name] = v;
        }
        made.AddRange(l.Body.Body.Take(l.Body.Body.Count - 1).Select(i => Rewrite.Renamed(i, now, suffix)));
        return [.. ((Next)l.Body.Body[^1]).Values.Select(v => now.GetValueOrDefault(v.Name, v))];
    }

    /// <summary>Emits <paramref name="l"/> unrolled 2x with half the trip count, carrying an explicit index incremented by 2 when indexed.</summary>
    void Twice(Loop l, List<Instr> made) {
        var body = new List<Instr>();
        Value Named(string name) => new($"{name}^{Copy()}", PType.U32);
        Value Constant(int v, List<Instr> where) {
            var c = Named("c");
            where.Add(new Const(c, new[] { (UInt128)v }));
            return c;
        }
        Value Plus(Value v, int by) {
            var (c, sum) = (Constant(by, body), Named("turn"));
            body.Add(new Binary(sum, Arith.Add, Mode.Proved, v, c));
            return sum;
        }
        var index = Named("turn");
        var ps = l.Body.Params.Skip(l.Index ? 1 : 0).ToArray();
        var between = Turn(l, index, ps, body);
        var last = Turn(l, l.Index ? Plus(index, 1) : index, between, body);
        if (!l.Index) {
            body.Add(new Next(last, null));
            made.Add(l with { Bound = l.Bound / 2, Body = new Region(ps, body.ToArray()) });
            return;
        }
        var next = Plus(index, 2);
        body.Add(new Next(last.Prepend(next).ToArray(), null));
        made.Add(new Loop(l.Results.Prepend(Named("turn")).ToArray(), false, l.Bound / 2, l.Inits.Prepend(Constant(0, made)).ToArray(), new Region(ps.Prepend(index).ToArray(), body.ToArray())) { Usual = l.Usual / 2 });
    }

    /// <summary>Returns the operation cost of one iteration, or <see langword="null"/> if it contains a nested loop, call, or stack buffer.</summary>
    static int? Size(Region r) => Rewrite.All(r).Any(i => i is Loop or Call or CallPointer or Pir.Split or Stack) ? null : Rewrite.All(r).Sum(i => i switch {
        If => 1,
        Conversion { Op: ConvertOp.Convert, A.Type.IsInt: true, Result.Type.IsInt: true } or Offset or Indexed => 0,  // Assume a free widening and foldable addressing for this estimate.
        _ => (int)Cost.Own(i),
    });
}
