using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Puts what follows an <c>if</c> into its arms where the arms decide it. PIR has no early exit, so leaving a block sets a number that
/// guards what is left of it (<see cref="Lowering"/>); the arm that sets the number knows the guard's answer, and needs neither the
/// number nor the test. This is jump threading (Mueller and Whalley, <i>Avoiding Conditional Branches by Code Replication</i>, PLDI
/// 1995) on structured code: <c>r = if c { .. yield 1 } else { .. yield 0 }; if r == 0 { rest }</c> is <c>if c { .. } else { ..; rest }</c>.
/// Two that ask the very same condition are one in the same way, and what stands between them, which may read and write, goes into both
/// arms where it was. What both arms would need is copied only where it is next to nothing.
/// </summary>
public sealed class Exits {
    /// <summary>The operations a thread may add to the function, and how many may stand between the two.</summary>
    const int Copied = 4, Between = 8;

    readonly Dictionary<string, BigInteger[]> constants = new(StringComparer.Ordinal);
    int copies;

    public static Function Run(Function f) {
        var e = new Exits();
        var branches = 0;
        foreach (var i in Rewrite.All(f.Body)) {
            if (i is Const c && !c.Result.Type.IsFloat) {
                e.constants[c.Result.Name] = [.. c.Lanes.Select(l => Literals.Value(c.Result.Type.Element, l))];
            }
            branches += i is If ? 1 : 0;
        }
        return branches < 2 ? f : f with { Body = e.Of(f.Body) };
    }

    /// <summary>What an expression gives when all it uses is known, or null: a fact these constants break is one no run comes to.</summary>
    public static BigInteger[][]? Folded(Instr i, Func<Value, BigInteger[]?> known) {
        if (i is not (Binary or MultiplyWide or Checksum or Carry or Unary or Compare or Select or Clamp or Conversion or Prove or Construct or Extract or Insert) || i.Uses.Any(u => known(u) is null) || i.Defines.Any(d => d.Type.IsFloat || d.Type.Kind is Kind.Ptr or Kind.Snorm16)) {
            return null;
        }
        try {
            return Interpreter.Evaluate(i, v => known(v)!);
        } catch (Refusal) {
            return null;
        }
    }

    Region Of(Region r) {
        var made = new List<Instr>();
        var rest = r.Body.ToList();
        for (var at = 0; at < rest.Count; at++) {
            while (rest[at] is If first && Thread(rest, at, first)) { }
            made.Add(rest[at] switch {
                If x => x with { Then = Of(x.Then), Else = x.Else is null ? null : Of(x.Else) },
                Loop l => l with { Body = Of(l.Body) },
                var i => i,
            });
        }
        return r with { Body = made.ToArray() };
    }

    /// <summary>Makes the <c>if</c> at a place and the one it decides into one, and says whether there was such a one.</summary>
    bool Thread(List<Instr> all, int at, If first) {
        // An expression between them that does not come from the first's results goes before both; the rest goes with the second.
        var (before, between) = (new List<Instr>(), new List<Instr>());
        var from = first.Results.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        for (var next = at + 1; next - at <= Between; next++) {
            switch (all[next]) {
                case If second:
                    // A read or a write between them is copied only for a second that asks the same.
                    var same = second.Cond == first.Cond;
                    return (same ? between.Sum(i => (int)Cost.Own(i)) <= Copied : from.Contains(second.Cond.Name) && between.All(Values.IsExpression))
                        && Join(all, at, next, first with { Else = first.Else ?? new Region(Seq<Value>.Empty, new Instr[] { new Yield(Seq<Value>.Empty) }) }, second, before, between);
                case Pir.Store or Load:
                    break;
                case var i when !Values.IsExpression(i):
                    return false;
                case var i when !i.Uses.Any(u => from.Contains(u.Name)):
                    before.Add(i);
                    continue;
            }
            from.UnionWith(all[next].Defines.Select(d => d.Name));
            between.Add(all[next]);
        }
        return false;
    }

    bool Join(List<Instr> all, int at, int next, If first, If second, List<Instr> before, List<Instr> between) {
        var other = first.Else!;
        var (then, otherwise) = (Decided(first.Then, true), Decided(other, false));
        if (then is null && otherwise is null) {
            return false;
        }
        var added = then is null || otherwise is null ? Size((then ?? otherwise)!.Value ? second.Then : second.Else) : then == otherwise ? Size(then.Value ? second.Then : second.Else) : 0;
        if (added > Copied) {
            return false;
        }
        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in all.Skip(next + 1).SelectMany(i => i.Regions.SelectMany(Rewrite.All).Prepend(i)).SelectMany(i => i.Uses)) {
            wanted.Add(u.Name);
        }
        Value[] results = [.. first.Results.Concat(between.SelectMany(i => i.Defines)).Concat(second.Results).Where(v => wanted.Contains(v.Name))];
        var joined = new If(results, first.Cond, Joined(first.Then, then), Joined(other, otherwise));
        all.RemoveRange(at, next - at + 1);
        all.InsertRange(at, [.. before, joined]);
        return true;

        // The second's answer when the first ends in this arm. Two arms may read the same, so the arm says which it is.
        bool? Decided(Region arm, bool held) {
            if (second.Cond == first.Cond) {
                return held;
            }
            var known = new Dictionary<string, BigInteger[]>(StringComparer.Ordinal);
            foreach (var (r, v) in first.Results.Zip(arm.Body[^1].Uses)) {
                if (constants.TryGetValue(v.Name, out var c)) {
                    known[r.Name] = c;
                }
            }
            foreach (var i in between) {
                if (Folded(i, v => known.GetValueOrDefault(v.Name) ?? constants.GetValueOrDefault(v.Name)) is { } values) {
                    foreach (var (d, v) in i.Defines.Zip(values)) {
                        known[d.Name] = v;
                    }
                }
            }
            return known.TryGetValue(second.Cond.Name, out var truth) ? truth[0] != 0 : null;
        }

        // An arm with what lies between and then the second, or the arm of it that is decided, each under names of its own.
        Region Joined(Region arm, bool? decided) {
            var suffix = $"~{++copies}";
            var now = new Dictionary<string, Value>(StringComparer.Ordinal);
            foreach (var (r, v) in first.Results.Zip(arm.Body[^1].Uses)) {
                now[r.Name] = v;
            }
            Value Use(Value v) => now.GetValueOrDefault(v.Name, v);
            Value Define(Value v) {
                var own = v with { Name = v.Name + suffix };
                if (constants.TryGetValue(v.Name, out var c)) {
                    constants[own.Name] = c;
                }
                return now[v.Name] = own;
            }
            Region Copy(Region r) {
                var ps = r.Params.Select(Define).ToArray();
                return new Region(ps, r.Body.Select(One).ToArray());
            }
            // Defined after its uses are read, as it is written.
            Instr One(Instr i) => Rewrite.Map(i, Use, Define, Copy);
            var body = arm.Body.Take(arm.Body.Count - 1).ToList();
            body.AddRange(between.Select(One));
            if (decided is not { } truth) {
                body.Add(One(second));
            } else if ((truth ? second.Then : second.Else) is { } chosen) {
                body.AddRange(chosen.Body.Take(chosen.Body.Count - 1).Select(One));
                foreach (var (q, v) in second.Results.Zip(chosen.Body[^1].Uses)) {
                    now[q.Name] = Use(v);
                }
            }
            body.Add(new Yield(results.Select(Use).ToArray()));
            return new Region(Seq<Value>.Empty, body.ToArray());
        }
    }

    static int Size(Region? r) => r is null ? 0 : Rewrite.All(r).Sum(i => i is If or Loop or Call or CallPointer ? Copied + 1 : (int)Cost.Own(i));
}
