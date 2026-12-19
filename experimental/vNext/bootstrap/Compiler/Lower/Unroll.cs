using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Writes out loops whose turns are few, and takes two turns at once where a turn is short (loop unrolling, Dongarra and Hinds,
/// <i>Unrolling Loops in FORTRAN</i>, SP&amp;E 1979). Only a loop that runs to its bound has a known number of turns. Written out, an index
/// is a constant in every address, and a carry goes from one word to the next in the flag; taken two at once, a loop pays half as
/// often for counting and for the jump back, which a processor takes once a cycle at most. It comes before the other passes, which
/// then have constants to work with.
/// </summary>
public sealed class Unroll {
    /// <summary>The turns that are written out, and the operations they may come to together.</summary>
    const int Turns = 8, Written = 96;
    /// <summary>The operations of a turn that is taken twice, and the turns from which that is worth a second copy.</summary>
    const int Short = 16, Many = 16;

    int copies;

    public static Function Run(Function f) => Rewrite.All(f.Body).Any(i => i is Loop) ? f with { Body = new Unroll().Of(f.Body, new(StringComparer.Ordinal)) } : f;

    /// <summary>A region with its loops unrolled, the innermost first, over values that stand for those <paramref name="now"/> names.</summary>
    Region Of(Region r, Dictionary<string, Value> now) {
        var made = new List<Instr>();
        Value Use(Value v) => now.GetValueOrDefault(v.Name, v);
        foreach (var i in r.Body) {
            var next = Rewrite.Map(i, Use, v => v, inner => Of(inner, now));
            if (next is not Loop l || l.Bound < 2 || ((Next)l.Body.Body[^1]).While is not null || Size(l.Body) is not { } size) {
                made.Add(next);
            } else if (l.Bound <= Turns && size * l.Bound <= Written) {
                var given = l.Inits.ToArray();
                for (var turn = 0; turn < l.Bound; turn++) {
                    var index = new Value($"turn^{++copies}", PType.U32);
                    if (l.Index) {
                        made.Add(new Const(index, new[] { (UInt128)turn }));
                    }
                    given = Turn(l, index, given, made);
                }
                foreach (var (result, value) in l.Results.Zip(given)) {
                    now[result.Name] = value;
                }
            } else if (l.Bound >= Many && l.Bound % 2 == 0 && size <= Short) {
                Twice(l, made);
            } else {
                made.Add(next);
            }
        }
        return r with { Body = made.ToArray() };
    }

    /// <summary>One turn's instructions under names of their own, and the values it gives the next.</summary>
    Value[] Turn(Loop l, Value index, Value[] given, List<Instr> made) {
        var suffix = $"^{++copies}";
        var now = new Dictionary<string, Value>(StringComparer.Ordinal);
        foreach (var (p, v) in l.Body.Params.Zip(l.Index ? given.Prepend(index) : given)) {
            now[p.Name] = v;
        }
        Value Use(Value v) => now.GetValueOrDefault(v.Name, v);
        Value Define(Value v) => now[v.Name] = v with { Name = v.Name + suffix };
        Region Copy(Region r) => new(r.Params.Select(Define).ToArray(), r.Body.Select(i => Rewrite.Map(i, Use, Define, Copy)).ToArray());
        foreach (var i in l.Body.Body.Take(l.Body.Body.Count - 1)) {
            made.Add(Rewrite.Map(i, Use, Define, Copy));
        }
        return [.. ((Next)l.Body.Body[^1]).Values.Select(Use)];
    }

    /// <summary>The loop with half the turns, each two of its own: an index is then carried, and steps by two.</summary>
    void Twice(Loop l, List<Instr> made) {
        var body = new List<Instr>();
        Value Named(string name) => new($"{name}^{++copies}", PType.U32);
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
        made.Add(new Loop(l.Results.Prepend(Named("turn")).ToArray(), false, l.Bound / 2, l.Inits.Prepend(Constant(0, made)).ToArray(), new Region(ps.Prepend(index).ToArray(), body.ToArray())));
    }

    /// <summary>The operations of a turn, or null where it holds a loop, a call or a buffer, whose cost is not its length.</summary>
    static int? Size(Region r) => Rewrite.All(r).Any(i => i is Loop or Call or CallPointer or Stack) ? null : Rewrite.All(r).Sum(i => i switch {
        If => 1,
        Conversion { Op: ConvertOp.Convert, A.Type.IsInt: true, Result.Type.IsInt: true } or Offset or Indexed => 0,  // a wider word is the same register, and an address an operand
        _ => (int)Cost.Own(i),
    });
}
