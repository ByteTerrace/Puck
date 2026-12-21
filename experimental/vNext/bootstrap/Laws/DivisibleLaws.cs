using System.Numerics;
using Puck.Compiler;
using Puck.Compiler.X64;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// x86/divisible: <c>x % c == 0</c> and <c>x % c != 0</c> for a constant c (Lower/Divisible.cs, design/divisors.md proposal 1) give what
/// BigInteger gives, at every integer width to 64 bits, signed and unsigned. Divisors: ±1, powers of two, odd and even ones, signed even
/// ones, 72, 65535, the extremes of the type, and random ones. Dividends: 0, ±1, the extremes, multiples of c and their neighbours, and
/// random ones. The code has no division left.
/// </summary>
static class DivisibleLaws {
    public static void Check() => Check(Random.Shared.Next(1_000_000));

    public static void Check(int seed) {
        var rng = new Random(seed);
        var (functions, answers) = (0, 0);
        foreach (var kind in new[] { Kind.I8, Kind.I16, Kind.I32, Kind.I64, Kind.U8, Kind.U16, Kind.U32, Kind.U64 }) {
            var t = PType.Of(kind);
            var (low, high) = (Puck.Compiler.Range.Of(t).Low, Puck.Compiler.Range.Of(t).High);
            BigInteger Any() => low + (BigInteger)(rng.NextDouble() * (double)(high - low));
            var divisors = new List<BigInteger> { 1, 2, 3, 4, 6, 7, 12, 72, 65535, high, (high + 1) / 2, high / 3 | 1, Any() | 1, Any() & ~(BigInteger)7 };
            if (t.IsSigned) divisors.AddRange([-1, -2, -3, -6, -72, low, low + 1, -(high / 3 | 1)]);
            divisors = [.. divisors.Where(d => !d.IsZero && d >= low && d <= high).Distinct()];
            var lines = divisors.SelectMany((d, i) => new[] {
                $"export fn f{i}(x: {kind.Name}) -> bool {{ return x % {Literal(d, kind)} == 0 }}",
                $"export fn g{i}(x: {kind.Name}) -> bool {{ return x % {Literal(d, kind)} != 0 }}" }).ToList();
            var made = new Session().Compile([new Source("divisible.puck", $"module D\n{string.Join('\n', lines)}\n")], false);
            Assert.True(made.Succeeded, $"{kind.Name}: {string.Join('\n', made.All.Take(3))}");
            string[] roots = [.. divisors.SelectMany((_, i) => new[] { $"f{i}", $"g{i}" })];
            using var native = Native.Load(Inliner.Run(made.Modules["D"].Pir!, roots), roots);
            for (var i = 0; i < divisors.Count; i++) {
                var d = divisors[i];
                foreach (var name in new[] { $"f{i}", $"g{i}" }) {
                    var at = native.Code.Function(name);
                    for (var p = at.Offset; p < at.Offset + at.Size;) {
                        var ins = Instruction.Read(native.Code.Text, p);
                        Assert.True(!(ins.Map == 0 && ins.Opcode is 0xF6 or 0xF7 && ins.Reg is 6 or 7), $"{kind.Name} % {d}: {name} still divides");
                        p = ins.Next;
                    }
                }
                var xs = new List<BigInteger> { 0, 1, low, high, low + 1, high - 1 };
                if (t.IsSigned) xs.Add(-1);
                foreach (var k in new BigInteger[] { 1, 2, 3, 7, high / BigInteger.Abs(d), high / BigInteger.Abs(d) - 1, low / BigInteger.Abs(d) })
                    foreach (var e in new BigInteger[] { -1, 0, 1 }) xs.Add(k * BigInteger.Abs(d) + e);
                for (var r = 0; r < 40; r++) xs.Add(Any());
                foreach (var x in xs.Where(x => x >= low && x <= high)) {
                    var divides = (x % d).IsZero;
                    var arg = (long)(ulong)(x & ulong.MaxValue);
                    Assert.True(native.Call($"f{i}", [arg]) == (divides ? 1 : 0), $"{kind.Name}: {x} % {d} == 0 gives {native.Call($"f{i}", [arg])}, BigInteger {divides}");
                    Assert.True(native.Call($"g{i}", [arg]) == (divides ? 0 : 1), $"{kind.Name}: {x} % {d} != 0 gives {native.Call($"g{i}", [arg])}, BigInteger {!divides}");
                    answers += 2;
                }
                functions += 2;
            }
        }
        Console.WriteLine($"x86/divisible: seed {seed}, {functions} tests at eight widths, {answers} answers matched BigInteger, none divides");
    }

    // A signed type's minimum is written as a difference, since its magnitude does not fit the type as a literal.
    static string Literal(BigInteger d, Kind k) => d == Puck.Compiler.Range.Of(PType.Of(k)).Low ? $"({d + 1}{k.Name} - 1)" : $"{d}{k.Name}";
}
