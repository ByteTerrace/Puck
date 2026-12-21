using Puck.Formats;
using System.Numerics;
using Puck.Pir;

namespace Puck.Compiler;

/// <summary>
/// Tests <c>x % c == 0</c> and <c>x % c != 0</c> for a constant <c>c</c> without the remainder, where the remainder is used by that
/// comparison alone (design/divisors.md, proposal 1).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>|c| = 1 always divides: a constant.</description></item>
/// <item><description>|c| = 2^k divides when the low k bits are zero: an <c>and</c>.</description></item>
/// <item><description>An odd |c| uses its inverse mod 2^W, with W = 32 below 64 bits and 64 at 64 (Granlund and Montgomery, 1994, §9;
/// Lemire, Kaser and Kurz, 2019). Unsigned: <c>x c⁻¹ ≤ ⌊(2^W − 1) / c⌋</c>. Signed: <c>x c⁻¹ + q ≤ 2q</c> with
/// <c>q = ⌊(2^(W−1) − 1) / c⌋</c> (Warren, <i>Hacker's Delight</i>, §10-17).</description></item>
/// <item><description>An even |c| = 2^k o needs the low k bits zero and <c>x &gt;&gt; k</c> divisible by o: a rotate is not enough for a
/// negative x.</description></item>
/// </list>
/// 128-bit remainders keep their path until the test is measured there.
/// </remarks>
public static class Divisible {
    public static Function Run(Function f) {
        var all = Rewrite.All(f.Body).ToList();
        var constants = new Dictionary<string, BigInteger>(StringComparer.Ordinal);
        foreach (var c in all.OfType<Const>().Where(c => c.Result.Type is { IsInt: true, IsVector: false } || c.Result.Type.Kind == Kind.Bool)) {
            constants[c.Result.Name] = Literals.Value(c.Result.Type, c.Lanes[0]);
        }
        var uses = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var u in all.SelectMany(i => i.Uses)) {
            uses[u.Name] = uses.GetValueOrDefault(u.Name) + 1;
        }
        var rems = all.OfType<Binary>().Where(b => b.Op == Arith.Rem && b.A.Type is { IsInt: true, IsVector: false, Width: <= 64 }
            && constants.ContainsKey(b.B.Name) && uses.GetValueOrDefault(b.Result.Name) == 1).ToDictionary(b => b.Result.Name, StringComparer.Ordinal);
        var tests = all.OfType<Compare>().Where(c => c.Op is Cmp.Eq or Cmp.Ne && Tested(c) is not null).ToList();
        if (tests.Count == 0) {
            return f;
        }
        var gone = tests.Select(c => Tested(c)!.Result.Name).ToHashSet(StringComparer.Ordinal);
        var made = 0;
        return f with { Body = Of(f.Body) };

        // The remainder a comparison with zero reads, if that is all it is used for.
        Binary? Tested(Compare c) {
            foreach (var (x, y) in new[] { (c.A, c.B), (c.B, c.A) }) {
                if (rems.TryGetValue(x.Name, out var r) && constants.TryGetValue(y.Name, out var z) && z.IsZero) return r;
            }
            return null;
        }

        Region Of(Region r) {
            var body = new List<Instr>();
            foreach (var i in r.Body) {
                if (i is Binary b && gone.Contains(b.Result.Name)) continue;
                if (i is Compare c && c.Op is Cmp.Eq or Cmp.Ne && Tested(c) is { } rem && gone.Contains(rem.Result.Name)) {
                    body.AddRange(Test(c, rem));
                    continue;
                }
                body.Add(i.Regions.Any() ? Rewrite.Map(i, v => v, v => v, Of) : i);
            }
            return r with { Body = body.ToArray() };
        }

        Value Fresh(PType t) => new($"{f.Name}.divisible{made++}", t);

        IEnumerable<Instr> Test(Compare c, Binary rem) {
            var (x, divisor, equal) = (rem.A, BigInteger.Abs(constants[rem.B.Name]), c.Op == Cmp.Eq);
            var t = x.Type;
            var list = new List<Instr>();
            Value Const(PType type, BigInteger n) {
                var v = Fresh(type);
                list.Add(new Pir.Const(v, new[] { Literals.Bits(type, n) }));
                return v;
            }
            Value Op(Arith op, Value a, Value b) {
                var v = Fresh(a.Type);
                list.Add(new Binary(v, op, op is Arith.Add or Arith.Mul ? Mode.Wrap : Mode.Proved, a, b));
                return v;
            }
            if (divisor.IsOne) {
                list.Add(new Pir.Const(c.Result, new[] { equal ? UInt128.One : UInt128.Zero }));
                return list;
            }
            var k = 0;
            while (((divisor >> k) & 1) == 0) k++;
            var odd = divisor >> k;
            Value? low = null;
            if (k > 0) {
                var bits = Op(Arith.And, x, Const(t, (BigInteger.One << k) - 1));
                low = Fresh(PType.Bool);
                list.Add(new Compare(low, Cmp.Eq, bits, Const(t, 0)));
            }
            Value? rest = null;
            if (!odd.IsOne) {
                var y = k > 0 ? Op(Arith.Shr, x, Const(t, k)) : x;
                rest = OddTest(y, odd);
            }
            var both = low is null ? rest! : rest is null ? low : Op(Arith.And, low, rest);
            if (equal) {
                list.Add(new Binary(c.Result, Arith.Or, Mode.Proved, both, Const(PType.Bool, 0)));
            } else {
                list.Add(new Binary(c.Result, Arith.Xor, Mode.Proved, both, Const(PType.Bool, 1)));
            }
            return list;

            // y divisible by odd o, at width W, through o's inverse.
            Value OddTest(Value y, BigInteger o) {
                var w = y.Type.Width <= 32 ? 32 : 64;
                var (u, s) = (PType.Of(w == 32 ? Kind.U32 : Kind.U64), PType.Of(w == 32 ? Kind.I32 : Kind.I64));
                var signed = y.Type.IsSigned;
                var held = y;
                if (y.Type.Width < w) {
                    var wide = Fresh(signed ? s : u);
                    list.Add(new Conversion(wide, ConvertOp.Convert, y));
                    held = wide;
                }
                if (held.Type != u) {
                    var bitsOf = Fresh(u);
                    list.Add(new Conversion(bitsOf, ConvertOp.Wrap, held));
                    held = bitsOf;
                }
                var modulus = BigInteger.One << w;
                var inverse = BigInteger.ModPow(o, (BigInteger.One << (w - 1)) - 1, modulus);  // o^(2^(w−1) − 1) = o⁻¹ mod 2^w for odd o.
                var product = Op(Arith.Mul, held, Const(u, inverse));
                var ok = Fresh(PType.Bool);
                if (signed) {
                    var q = ((BigInteger.One << (w - 1)) - 1) / o;
                    list.Add(new Compare(ok, Cmp.Le, Op(Arith.Add, product, Const(u, q)), Const(u, 2 * q)));
                } else {
                    list.Add(new Compare(ok, Cmp.Le, product, Const(u, (modulus - 1) / o)));
                }
                return ok;
            }
        }
    }
}
