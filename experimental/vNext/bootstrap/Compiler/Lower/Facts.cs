using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// What the branches around a place say of the numbers there: a comparison they decide is not made again. Each fact is that one number and a gap
/// are at most another, and a comparison holds where a way through the facts leads from its one side to the other (Bodik, Gupta and Sarkar,
/// <i>ABCD: Eliminating Array Bounds Checks on Demand</i>, PLDI 2000). Numbers are what they are, not modulo 2^64: no sum that may wrap is a fact.
/// </summary>
public sealed partial class Values {
    /// <summary>A number: a value's, and a constant more. The constants have no value.</summary>
    readonly record struct Term(string Of, BigInteger Plus);

    /// <summary>How many facts a way may take.</summary>
    const int Ways = 12;

    /// <summary>What the branches around this place say: a value and the gap are at most the other.</summary>
    readonly List<(string Low, string High, BigInteger Gap)> facts = [];
    /// <summary>The conditions that the branches around this place have asked.</summary>
    readonly Dictionary<string, bool> truths = new(StringComparer.Ordinal);
    readonly Dictionary<string, Instr> tests = new(StringComparer.Ordinal);
    /// <summary>What a value never exceeds, wherever it is, and what it is the sum of.</summary>
    readonly Dictionary<string, Term[]> tops = new(StringComparer.Ordinal);
    readonly Dictionary<string, Term> sums = new(StringComparer.Ordinal);
    /// <summary>What a value is one of: what the arms of a choice give, or the last turn of a loop.</summary>
    readonly Dictionary<string, Term[]> joins = new(StringComparer.Ordinal);

    Term TermOf(Value v) => Constant(v) is { } c ? new("", c) : new(Class(v), 0);

    /// <summary>Remembers what an instruction says of its result.</summary>
    void Describe(Instr i) {
        switch (i) {
            case Compare { A.Type: var t } c when Word(t):
                tests[c.Result.Name] = c;
                break;
            case Binary { Result.Type.Kind: Kind.Bool } or Unary { Op: UnaryOp.Not, Result.Type.Kind: Kind.Bool }:
                tests[i.Defines.First().Name] = i;
                break;
            case Binary b when Word(b.Result.Type): {
                var (x, y) = (TermOf(b.A), TermOf(b.B));
                var plain = !b.Result.Type.IsSigned;
                if (b is { Op: Arith.Add, Mode: Mode.Proved } && (x.Of == "" || y.Of == "")) {
                    sums[b.Result.Name] = new(x.Of == "" ? y.Of : x.Of, x.Plus + y.Plus);
                } else if (b is { Op: Arith.Sub, Mode: Mode.Proved }) {
                    if (y.Of == "") {
                        sums[b.Result.Name] = new(x.Of, x.Plus - y.Plus);
                    } else if (plain) {
                        tops[b.Result.Name] = [x];
                    }
                } else if (b.Op == Arith.Min || plain && b.Op == Arith.And) {
                    tops[b.Result.Name] = [x, y];
                } else if (plain && b.Op is Arith.Shr or Arith.Div) {
                    tops[b.Result.Name] = [x];
                } else if (plain && b.Op == Arith.Rem) {
                    tops[b.Result.Name] = [x, y with { Plus = y.Plus - 1 }];
                }
                break;
            }
        }
    }

    void Join(Seq<Value> results, params Region[] from) {
        for (var k = 0; k < results.Count; k++) {
            if (Word(results[k].Type) && from.All(r => r.Body[^1] is Yield or Next)) {
                joins[results[k].Name] = [.. from.Select(r => TermOf(r.Body[^1].Uses.ElementAt(k)))];
            }
        }
    }

    /// <summary>Makes a region where a condition has been found to hold, or not to.</summary>
    Region Within(Value condition, bool held, Region r) {
        var (known, asked) = (facts.Count, truths.Keys.ToArray());
        Learn(condition, held);
        var made = Make(r, Here.Level);
        facts.RemoveRange(known, facts.Count - known);
        foreach (var name in truths.Keys.Except(asked).ToArray()) {
            truths.Remove(name);
        }
        return made;
    }

    void Learn(Value condition, bool held) {
        truths.TryAdd(condition.Name, held);
        switch (tests.GetValueOrDefault(condition.Name)) {
            case Compare c:
                Learn(held ? c.Op : X64.Selector.Inverse(c.Op), TermOf(c.A), TermOf(c.B));
                break;
            case Unary { Op: UnaryOp.Not } n:
                Learn(n.A, !held);
                break;
            case Binary { Op: Arith.And or Arith.Or } b when b.Op == Arith.And == held:
                Learn(b.A, held);
                Learn(b.B, held);
                break;
        }
    }

    void Learn(Cmp op, Term a, Term b) {
        void AtMost(Term x, Term y, int gap) => facts.Add((x.Of, y.Of, x.Plus - y.Plus + gap));
        if (op is Cmp.Lt or Cmp.Le or Cmp.Eq) {
            AtMost(a, b, op == Cmp.Lt ? 1 : 0);
        }
        if (op is Cmp.Gt or Cmp.Ge or Cmp.Eq) {
            AtMost(b, a, op == Cmp.Gt ? 1 : 0);
        }
    }

    bool? Truth(Value condition) => Constant(condition) is { } c ? !c.IsZero : truths.TryGetValue(condition.Name, out var held) ? held : null;

    bool? Decided(Compare c) => !Word(c.A.Type) ? null : Decided(c.Op, TermOf(c.A), TermOf(c.B), !c.A.Type.IsSigned);

    bool? Decided(Cmp op, Term a, Term b, bool plain) {
        if (a.Of != b.Of && facts.Count == 0 && tops.Count == 0 && joins.Count == 0) {
            return null;
        }
        bool Below(int gap) => Reaches(a, b, gap, plain);
        bool Above(int gap) => Reaches(b, a, gap, plain);
        return op switch {
            Cmp.Lt => Below(1) ? true : Above(0) ? false : null,
            Cmp.Le => Below(0) ? true : Above(1) ? false : null,
            Cmp.Gt => Above(1) ? true : Below(0) ? false : null,
            Cmp.Ge => Above(0) ? true : Below(1) ? false : null,
            _ => Below(1) || Above(1) ? op == Cmp.Ne : Below(0) && Above(0) ? op == Cmp.Eq : null,
        };
    }

    /// <summary>Whether the facts say that one number and a gap are at most another. Numbers without a sign are at least zero.</summary>
    bool Reaches(Term from, Term to, BigInteger gap, bool plain) {
        var ends = new List<(string Of, BigInteger Less)> { (to.Of, gap - to.Plus) };
        while (sums.TryGetValue(ends[^1].Of, out var sum) && ends.Count < Ways) {
            ends.Add((sum.Of, ends[^1].Less - sum.Plus));
        }
        if (plain) {
            ends.Add(("", gap - to.Plus));
        }
        var (seen, found) = (new Dictionary<string, BigInteger>(StringComparer.Ordinal), new Dictionary<string, BigInteger>(StringComparer.Ordinal));
        return Go(from.Of, -from.Plus, Ways);

        // The first number is at most this one less so much.
        bool Go(string at, BigInteger less, int left) {
            if (!On(at, less, left)) {
                return false;
            }
            found[at] = less;
            return true;
        }

        bool On(string at, BigInteger less, int left) {
            foreach (var end in ends) {
                if (end.Of == at && less >= end.Less) {
                    return true;
                }
            }
            if (found.TryGetValue(at, out var enough) && less >= enough) {
                return true;
            }
            if (left == 0 || seen.TryGetValue(at, out var before) && before >= less) {
                return false;
            }
            seen[at] = less;
            if (sums.TryGetValue(at, out var sum) && Go(sum.Of, less - sum.Plus, left - 1)) {
                return true;
            }
            foreach (var top in tops.GetValueOrDefault(at, [])) {
                if (Go(top.Of, less - top.Plus, left - 1)) {
                    return true;
                }
            }
            if (joins.TryGetValue(at, out var all) && all.All(one => Go(one.Of, less - one.Plus, left - 1))) {
                return true;
            }
            foreach (var (low, high, more) in facts) {
                if (low == at && Go(high, less + more, left - 1)) {
                    return true;
                }
            }
            return false;
        }
    }

    // ---- loops

    /// <summary>
    /// Learns what holds in each turn of a loop: a value that only falls is at most what it began as, and one that only rises at least that; one
    /// that rises by one while another falls has risen by no more than the other had; and what the loop asks of a next value before it goes on
    /// holds of the value, if it held of the first.
    /// </summary>
    void Turning(Loop l, Value[] inits) {
        var given = new Dictionary<string, Instr>(StringComparer.Ordinal);
        foreach (var i in Rewrite.All(l.Body)) {
            foreach (var d in i.Defines) {
                given[d.Name] = i;
            }
        }
        var ps = l.Body.Params;
        var first = l.Index ? 1 : 0;
        var next = (Next)l.Body.Body[^1];
        var arm = new Dictionary<string, Value>(StringComparer.Ordinal);
        Term? most = null;
        var rising = new List<int>();
        for (var k = 0; k < inits.Length; k++) {
            var p = ps[first + k];
            if (!Word(p.Type) || next.Values[k] == p) {
                continue;
            }
            if (By(next.Values[k], p, false) is { } falls) {
                if (falls >= 0) {
                    tops[p.Name] = [TermOf(inits[k])];
                } else if (falls == -1 && Constant(inits[k]) is not null) {
                    rising.Add(k);
                }
                if (falls > 0 && !p.Type.IsSigned) {
                    most ??= TermOf(inits[k]);
                }
            }
            if (By(next.Values[k], p, true) is { Sign: >= 0 }) {
                Learn(Cmp.Le, TermOf(inits[k]), new(p.Name, 0));
            }
        }
        if (most is { } turns) {
            foreach (var k in rising) {
                tops[ps[first + k].Name] = [turns with { Plus = turns.Plus + Constant(inits[k])!.Value }];
            }
        }
        if (next.While is { } goes) {
            for (var k = l.Index ? -1 : 0; k < inits.Length; k++) {
                var p = ps[first + k];
                if (Word(p.Type) && Asked(goes, k < 0 ? null : next.Values[k]) is (var op, { } b) && TermOf(Of(b)) is var limit
                    && Decided(op, k < 0 ? new("", 0) : TermOf(inits[k]), limit, !p.Type.IsSigned) == true) {
                    Learn(op, new(p.Name, 0), limit);
                }
            }
        }

        Value In(Value v) {
            while (arm.TryGetValue(v.Name, out var chosen)) {
                v = chosen;
            }
            return v;
        }
        BigInteger? Number(Value v) => In(v) is var x && given.GetValueOrDefault(x.Name) is Const own ? own.Result.Type.IsVector || own.Result.Type.IsFloat ? null : Literals.Value(own.Result.Type, own.Lanes[0]) : Constant(Of(x));
        bool Stops() => next.While is { } w && (Number(w) ?? (given.GetValueOrDefault(In(w).Name) is { } test
            && Exits.Folded(test, v => Number(v) is { } n ? [n] : null) is [[var whole]] ? whole : null)) is { IsZero: true };

        // What one arm of a choice in the loop says, with its values for the choice's.
        T Along<T>(If x, Region r, Func<T> says) {
            foreach (var (result, v) in x.Results.Zip(r.Body[^1].Uses)) {
                arm[result.Name] = v;
            }
            var said = says();
            foreach (var result in x.Results) {
                arm.Remove(result.Name);
            }
            return said;
        }

        // What every way that goes on has asked of the next value, or of the next index: with no limit where no way goes on.
        (Cmp Op, Value? Limit)? Asked(Value goes, Value? value) {
            if (Number(goes) is { } known) {
                return known.IsZero ? (default, null) : null;
            }
            switch (given.GetValueOrDefault(In(goes).Name)) {
                case Compare c when Word(c.A.Type) && !given.ContainsKey(c.B.Name) && !ps.Contains(c.B)
                        && (value is { } v ? In(v) == In(c.A) : given.GetValueOrDefault(In(c.A).Name) is Binary { Op: Arith.Add } step && step.A == ps[0] && Number(step.B) == 1):
                    return (c.Op, c.B);
                case If { Else: { } other } x: {
                    var (a, b) = (Along(x, x.Then, () => Asked(goes, value)), Along(x, other, () => Asked(goes, value)));
                    return a is null || b is null ? null : a.Value.Limit is null ? b : b.Value.Limit is null || a == b ? a : null;
                }
                default:
                    return null;
            }
        }

        // By how much at least a value is below the parameter, or above it, on each way that goes on: null where nothing says so.
        BigInteger? By(Value value, Value p, bool up) {
            if (Stops()) {
                return uint.MaxValue;  // what ends the loop is no next value, whatever it is
            }
            value = In(value);
            if (value == p) {
                return 0;
            }
            switch (given.GetValueOrDefault(value.Name)) {
                // A sum that wraps is below what it would be.
                case Binary { Op: Arith.Add } b when (b.Mode == Mode.Proved || !up && b.Mode == Mode.Wrap) && Number(b.B) is { Sign: >= 0 } by:
                    return By(b.A, p, up) + (up ? by : -by);
                case Binary { Op: Arith.Sub, Mode: Mode.Proved } b when Number(b.B) is { Sign: >= 0 } by:
                    return By(b.A, p, up) + (up ? -by : by);
                case Binary { Op: Arith.Sub, Mode: Mode.Proved } b when !up && !p.Type.IsSigned:
                    return By(b.A, p, up);
                case Binary { Op: Arith.Shr or Arith.Div } b when !up && !p.Type.IsSigned:
                    return By(b.A, p, up);
                case Prove v:
                    return By(v.A, p, up);
                case Select s:
                    return Least(By(s.A, p, up), By(s.B, p, up));
                case If { Else: { } other } x:
                    return Least(Along(x, x.Then, () => By(value, p, up)), Along(x, other, () => By(value, p, up)));
                default:
                    return null;
            }
        }
        static BigInteger? Least(BigInteger? a, BigInteger? b) => a is { } x && b is { } y ? BigInteger.Min(x, y) : null;
    }
}
