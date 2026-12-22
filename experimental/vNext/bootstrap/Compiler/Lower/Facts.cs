using System.Numerics;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Tracks difference constraints and range facts established by enclosing branches and monotonic loops to fold redundant comparisons.
/// </summary>
/// <remarks>
/// Each fact encodes <c>low + gap &lt;= high</c> over mathematical integers (Bodik, Gupta, and Sarkar,
/// <i>ABCD: Eliminating Array Bounds Checks on Demand</i>, PLDI 2000). Only non-wrapping sums establish affine equalities. A wrapped sum may still establish a one-sided bound.
/// </remarks>
public sealed partial class Values {
    /// <summary>An affine term representing <c>Of + Plus</c>, or a constant when <see cref="Of"/> is empty.</summary>
    readonly record struct Term(string Of, BigInteger Plus);

    /// <summary>Search depth from the lower term. The upper term expands separately to at most this many terms.</summary>
    const int Ways = 12;
    /// <summary>Maximum recursion steps when analyzing a loop's next-iteration expression across branches; exceeding this yields no fact.</summary>
    const int Steps = 500;

    /// <summary>Active branch constraints of the form <c>Low + Gap &lt;= High</c>.</summary>
    readonly List<(string Low, string High, BigInteger Gap)> facts = [];
    readonly Dictionary<string, Instr> tests = new(StringComparer.Ordinal);
    /// <summary>Global upper bounds for values. The separate sums table records exact affine offsets.</summary>
    readonly Dictionary<string, Term> tops = new(StringComparer.Ordinal);
    readonly Dictionary<string, Term> sums = new(StringComparer.Ordinal);

    Term TermOf(Value v) => Constant(v) is { } c ? new("", c) : new(Class(v), 0);

    /// <summary>Records the comparison, boolean connective, or non-wrapping affine relation defined by <paramref name="i"/>.</summary>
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
                        tops[b.Result.Name] = x;
                    }
                }
                break;
            }
        }
    }

    void Learn(Value condition, bool held) {
        switch (tests.GetValueOrDefault(condition.Name)) {
            case Compare c:
                Learn(held ? c.Op : c.Op.Inverse, TermOf(c.A), TermOf(c.B));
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

    bool? Decided(Compare c) => !Word(c.A.Type) ? null : Decided(c.Op, TermOf(c.A), TermOf(c.B), !c.A.Type.IsSigned);

    bool? Decided(Cmp op, Term a, Term b, bool plain) {
        if (a.Of != b.Of && facts.Count == 0 && tops.Count == 0) {
            return null;
        }
        bool Below(int gap) => Reaches(a, b, gap, plain);
        bool Above(int gap) => Reaches(b, a, gap, plain);
        return op switch {
            Cmp.Lt => Below(1) ? true : Above(0) ? false : null,
            Cmp.Le => Below(0) ? true : Above(1) ? false : null,
            Cmp.Gt => Above(1) ? true : Below(0) ? false : null,
            Cmp.Ge => Above(0) ? true : Below(1) ? false : null,
            Cmp.Eq => Below(1) || Above(1) ? false : Below(0) && Above(0) ? true : null,
            Cmp.Ne => Below(1) || Above(1) ? true : Below(0) && Above(0) ? false : null,
        };
    }

    /// <summary>Returns whether active facts imply <c>from + gap &lt;= to</c>; when <paramref name="plain"/> is true, unsigned values are also bounded below by zero.</summary>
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

        // The whole term `from.Of + from.Plus` is at most `at - less`.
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
            if (tops.TryGetValue(at, out var top) && Go(top.Of, less - top.Plus, left - 1)) {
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
    /// Infers loop-invariant bounds for carried values: monotonically decreasing values never exceed their initial value,
    /// monotonically increasing values stay at or above it, and inductive <c>while</c> guards hold on entry if true initially.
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
        var left = 0;
        for (var k = 0; k < inits.Length; k++) {
            var p = ps[first + k];
            if (!Word(p.Type) || next.Values[k] == p) {
                continue;
            }
            left = Steps;
            if (By(next.Values[k], p, false) is { Sign: >= 0 }) {
                tops[p.Name] = TermOf(inits[k]);
            }
            left = Steps;
            if (By(next.Values[k], p, true) is { Sign: >= 0 }) {
                Learn(Cmp.Le, TermOf(inits[k]), new(p.Name, 0));
            }
        }
        if (next.While is { } goes) {
            for (var k = l.Index ? -1 : 0; k < inits.Length; k++) {
                var p = ps[first + k];
                left = Steps;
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
            && WorkedOut.Folded(test, v => Number(v) is { } n ? [n] : null) is [[var whole]] ? whole : null)) is { IsZero: true };

        // Evaluate `says` with `x`'s result values bound to `r`'s yielded values.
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

        // Find a comparison on the next `value` (or `index + 1` for null) required to continue on every path.
        // A null `Limit` marks a path that exits immediately and imposes no constraint.
        (Cmp Op, Value? Limit)? Asked(Value goes, Value? value) {
            if (left-- <= 0) {
                return null;
            }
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

        // Return a lower bound on the per-iteration delta from `p` (toward `up`), or null if unknown.
        BigInteger? By(Value value, Value p, bool up) {
            if (left-- <= 0) {
                return null;
            }
            if (Stops()) {
                return uint.MaxValue;  // An exiting path never carries a value into the next iteration.
            }
            value = In(value);
            if (value == p) {
                return 0;
            }
            switch (given.GetValueOrDefault(value.Name)) {
                // Adding a nonnegative constant that wraps can only produce a result <= the mathematical sum.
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
