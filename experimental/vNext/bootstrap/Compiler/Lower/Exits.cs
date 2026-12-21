using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Performs jump threading on structured PIR by sinking code after an <c>if</c> into its branches when the branch result determines a later branch.
/// </summary>
/// <remarks>
/// Because PIR lacks early exits, leaving a block sets a flag that guards subsequent code (<see cref="Lowering"/>). When a branch sets that flag,
/// threading can eliminate the guard and any unused flag (Mueller and Whalley, <i>Avoiding Conditional Branches by Code Replication</i>, PLDI 1995).
/// <c>r = if c { .. yield 1 } else { .. yield 0 }; if r == 0 { rest }</c> becomes <c>if c { .. } else { ..; rest }</c>.
/// Two <c>if</c> instructions testing the same condition merge the same way, duplicating intervening loads or stores into both branches
/// when the added cost stays within <see cref="Copied"/>.
/// </remarks>
public sealed class Exits {
    /// <summary>Cost limit for a duplicated arm or same-condition intervening code, and maximum instruction distance between the two tests.</summary>
    const int Copied = 4, Between = 8;

    readonly Dictionary<string, BigInteger[]> constants = new(StringComparer.Ordinal);
    int copies;

    public static Function Run(Function f) {
        var e = new Exits();
        e.Learn(f.Body);
        return Rewrite.All(f.Body).Count(i => i is If) < 2 ? f : f with { Body = e.Of(f.Body) };
    }

    void Learn(Region r) {
        foreach (var c in Rewrite.All(r).OfType<Const>().Where(c => !c.Result.Type.IsFloat)) {
            constants[c.Result.Name] = [.. c.Lanes.Select(l => Literals.Value(c.Result.Type.Element, l))];
        }
    }

    /// <summary>
    /// Evaluates a pure instruction with the reference interpreter when all operands are constant, returning <see langword="null"/> otherwise.
    /// </summary>
    /// <remarks>
    /// Returns <see langword="null"/> for floating-point, <see cref="Kind.Ptr"/>, and <see cref="Kind.Snorm16"/> results, for side-effecting
    /// instructions, or when the interpreter raises a <see cref="Refusal"/> (which marks a dead path whose constants violate a proof).
    /// </remarks>
    public static BigInteger[][]? Folded(Instr i, Func<Value, BigInteger[]?> known) {
        if (i is not (Binary or MultiplyWide or Checksum or Deposit or Carry or Unary or Compare or Select or Clamp or Conversion or Prove or Construct or Extract or Insert) || i.Uses.Any(u => known(u) is null) || i.Defines.Any(d => d.Type.IsFloat || d.Type.Kind is Kind.Ptr or Kind.Snorm16)) {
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

    /// <summary>Merges a later <c>if</c> into the one at <paramref name="at"/> if at least one arm decides the later test. Returns whether they merged.</summary>
    bool Thread(List<Instr> all, int at, If first) {
        // Pure instructions independent of the first `if` hoist ahead of both; the rest travel with the second `if`.
        var (before, between) = (new List<Instr>(), new List<Instr>());
        var from = first.Results.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        for (var next = at + 1; next - at <= Between; next++) {
            switch (all[next]) {
                case If second:
                    // Intervening loads or stores are duplicated only when both `if`s test the same condition.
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
        var joined = new If(results, first.Cond, Joined(first.Then, then), Joined(other, otherwise)) { Answers = first.Answers, Holds = first.Holds };
        all.RemoveRange(at, next - at + 1);
        all.InsertRange(at, [.. before, joined]);
        return true;

        // Return the second condition's constant value after `arm`. Passing `held` distinguishes structurally equal branch regions.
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

        // Build a branch containing `between` followed by the second `if` (or its chosen branch), renaming locally defined values.
        Region Joined(Region arm, bool? decided) {
            var suffix = $"~{++copies}";
            var now = new Dictionary<string, Value>(StringComparer.Ordinal);
            foreach (var (r, v) in first.Results.Zip(arm.Body[^1].Uses)) {
                now[r.Name] = v;
            }
            Value Use(Value v) => now.GetValueOrDefault(v.Name, v);
            Instr One(Instr i) => Rewrite.Renamed(i, now, suffix);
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
            var made = new Region(Seq<Value>.Empty, body.ToArray());
            Learn(made);
            return made;
        }
    }

    static int Size(Region? r) => r is null ? 0 : Rewrite.All(r).Sum(i => i is If or Loop or Call or CallPointer or Pir.Split ? Copied + 1 : (int)Cost.Own(i));
}
