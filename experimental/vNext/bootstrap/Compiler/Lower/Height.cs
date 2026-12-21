using Puck.Formats;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Regroups chains of one associative and commutative operation so that the operand that arrives last joins last: tree-height
/// reduction by operand depth (Baer and Bovet, "Compilation of arithmetic expressions for parallel computations", IFIP 1968).
/// </summary>
/// <remarks>
/// <c>(p ^ a) ^ b</c> with <c>p</c> a product waits on two operations after the product; <c>p ^ (a ^ b)</c> waits on one, since
/// <c>a ^ b</c> is ready before it. Only bitwise <c>and</c>, <c>or</c> and <c>xor</c> on whole numbers regroup, so every value
/// is the same. Booleans are left to the selector, which combines their tests in flags; wrapping sums are left alone, since
/// regrouping SHA-256's raised its estimated time on short messages. The inner link must have this one use, so nothing is
/// computed twice. Depths are estimated in cycles from the start of each region; a value from outside the region counts as ready.
/// </remarks>
public sealed class Height {
    int copies;

    public static Function Run(Function f) => f with { Body = new Height().Of(f.Body, Uses(f.Body)) };

    static Dictionary<string, int> Uses(Region r) {
        var uses = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var i in Rewrite.All(r)) {
            foreach (var u in i.Uses) {
                uses[u.Name] = uses.GetValueOrDefault(u.Name) + 1;
            }
        }
        return uses;
    }

    // Booleans keep their shape: the selector combines their tests in flags.
    /// <summary>The cycles by which the deepest operand must trail the others, as after a product or a load. A nearer one gains a cycle at most and costs moves.</summary>
    const int Gap = 2;

    static bool Regroups(Binary b) => b.Result.Type is { IsInt: true, Kind: not Kind.Bool } && b.Op is Arith.Xor or Arith.Or or Arith.And;

    /// <summary>Cycles from the start of a region until an instruction's result is ready, on the order of Zen 2 latencies.</summary>
    static int Latency(Instr i) => i switch {
        Binary { Op: Arith.Mul } => 3,
        Binary { Op: Arith.Div or Arith.Rem } => 20,
        MultiplyWide => 4,
        // A load counts as ready: the selector folds it into the operation that takes it, which a regrouping would undo.
        Conversion or Construct or Extract or Const or Load => 0,
        _ => 1,
    };

    Region Of(Region r, Dictionary<string, int> uses) {
        var made = new List<Instr?>();
        var depth = new Dictionary<string, int>(StringComparer.Ordinal);
        var at = new Dictionary<string, int>(StringComparer.Ordinal);
        int Depth(Value v) => depth.GetValueOrDefault(v.Name);
        foreach (var i in r.Body) {
            var next = Rewrite.Map(i, v => v, v => v, inner => Of(inner, uses));
            if (next is Binary b && Regroups(b) && Regrouped(b) is { } regrouped) {
                next = regrouped;
            }
            foreach (var d in next.Defines) {
                depth[d.Name] = Latency(next) + next.Uses.Select(Depth).DefaultIfEmpty(0).Max();
                at[d.Name] = made.Count;
            }
            made.Add(next);
        }
        return r with { Body = made.OfType<Instr>().ToArray() };

        // Returns b regrouped as op(deepest, op(other, another)) where one operand is a single-use link of the same operation; else null.
        Binary? Regrouped(Binary b) {
            foreach (var (link, z) in new[] { (b.A, b.B), (b.B, b.A) }) {
                if (uses.GetValueOrDefault(link.Name) != 1 || !at.TryGetValue(link.Name, out var place) || made[place] is not Binary a
                        || a.Op != b.Op || a.Mode != b.Mode || a.Result.Type != b.Result.Type) {
                    continue;
                }
                var (deep, other) = Depth(a.A) >= Depth(a.B) ? (a.A, a.B) : (a.B, a.A);
                if (Depth(deep) < Math.Max(Depth(other), Depth(z)) + Gap || new[] { deep, other, z }.Any(v => v.Type != b.Result.Type)) {
                    continue;
                }
                // The link's own position may precede z, so the new inner operation stands here, just before b.
                made[place] = null;
                var inner = new Binary(new Value($"{a.Result.Name}^h{++copies}", a.Result.Type), b.Op, b.Mode, other, z) { Mark = b.Mark };
                depth[inner.Result.Name] = Latency(inner) + Math.Max(Depth(other), Depth(z));
                at[inner.Result.Name] = made.Count;
                uses[inner.Result.Name] = 1;
                made.Add(inner);
                return b with { A = deep, B = inner.Result };
            }
            return null;
        }
    }
}
