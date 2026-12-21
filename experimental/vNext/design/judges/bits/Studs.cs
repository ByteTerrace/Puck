using System.Numerics;
// The built-in steps and what each must give, by spec/arithmetic.md, in whole numbers.
public sealed record Arg(string Type, BigInteger Low, BigInteger High, string In = "") {
    public bool Signed => Type[0] is 'i' or 'f' || Type == "unit64";
    public int Width => Type is "fixed64" or "unit64" ? 64 : Type is "fixed32" ? 32 : int.Parse(Type[1..]);
    public static Arg Of(string type) { var a = new Arg(type, 0, 0); var m = BigInteger.One << a.Width - (a.Signed ? 1 : 0); return a with { Low = !a.Signed ? 0 : type[0] == 'f' ? 1 - m : -m, High = m - 1 }; }
    public static Arg Range(string type, string said, BigInteger low, BigInteger high) => new(type, low, high, " in " + said);
}
public sealed record Stud(string Name, Arg[] Args, string Result, string Code, Func<Whole[], Func<Whole, Whole, Whole>, Whole> Want, int Divisor = 0) {
    public string Source => $"export fn {Name}({string.Join(", ", Args.Select((a, i) => $"{"xyz"[i]}: {a.Type}{a.In}"))}) -> {Result} {{ {(Code.Contains("return") ? Code : $"return {Code}")} }}";
    public int Bits => Result == "bool" ? 8 : Arg.Of(Result.Split(' ')[0]).Width;
}
public static class Studs {
    static Whole Within(Whole w, string type) { var a = Arg.Of(type); return w.Within(a.Low, a.High); }
    static Whole Number(Bdd b, IEnumerable<int> bits) { var n = Whole.Of(b, 0); foreach (var k in bits) n += new Whole(b, [k, Bdd.False]); return new(b, n.Bits[..9]); }
    static Whole Truth(Bdd b, int c) => new(b, [c, Bdd.False]);
    static Whole Neg(Whole x) => Whole.Of(x.B, 0) - x;
    static Whole Abs(Whole x) => Neg(x).If(x.Negative, x);
    static Whole Max(Whole x, Whole y) => y.If(x.Less(y), x);
    static Whole Min(Whole x, Whole y) => x.If(x.Less(y), y);
    static Whole Count(Whole x, int n, bool low) { var r = Whole.Of(x.B, n); for (var i = n - 1; i >= 0; i--) r = Whole.Of(x.B, i).If(x[low ? i : n - 1 - i], r); return r; }
    static Whole By(Whole x, Whole y, int n, Func<Whole, int, Whole> move) { for (var k = 0; 1 << k < n; k++) x = move(x, 1 << k).If(y[k], x); return x; }
    static Whole Turn(Whole x, int by, int n) => new(x.B, [.. Enumerable.Range(0, n).Select(i => x[(i - by + n) % n]), Bdd.False]);
    static Whole Toward0(Whole x, int power) => Neg(Abs(x).Over(power)).If(x.Negative, x.Over(power));

    public static IEnumerable<Stud> All() {
        foreach (var t in new[] { "u64", "i64", "u32", "i32" }) {
            var (a, n, s) = (Arg.Of(t), Arg.Of(t).Width, Arg.Of(t).Signed); Arg[] one = [a], two = [a, a];
            yield return new($"{t}_up_sat", one, t, "sat(x + 1)", (v, _) => Within(v[0] + 1, t));
            yield return new($"{t}_down_sat", one, t, "sat(x - 1)", (v, _) => Within(v[0] - 1, t));
            yield return new($"{t}_up_wrap", one, t, "wrap(x + 1)", (v, _) => v[0] + 1);
            yield return new($"{t}_down_wrap", one, t, "wrap(x - 1)", (v, _) => v[0] - 1);
            yield return new($"{t}_add_sat", two, t, "sat(x + y)", (v, _) => Within(v[0] + v[1], t));
            yield return new($"{t}_sub_sat", two, t, "sat(x - y)", (v, _) => Within(v[0] - v[1], t));
            yield return new($"{t}_add_wrap", two, t, "wrap(x + y)", (v, _) => v[0] + v[1]);
            yield return new($"{t}_sub_wrap", two, t, "wrap(x - y)", (v, _) => v[0] - v[1]);
            yield return new($"{t}_add_5_sat", one, t, "sat(x + 5)", (v, _) => Within(v[0] + 5, t));
            yield return new($"{t}_sub_5_sat", one, t, "sat(x - 5)", (v, _) => Within(v[0] - 5, t));
            yield return new($"{t}_neg_wrap", one, t, "wrap(-x)", (v, _) => Neg(v[0]));
            yield return new($"{t}_not", one, t, "~x", (v, _) => Neg(v[0]) - 1);
            yield return new($"{t}_and", two, t, "x & y", (v, _) => new(v[0].B, [.. Enumerable.Range(0, n + 1).Select(i => v[0].B.And(v[0][i], v[1][i]))]));
            yield return new($"{t}_min", two, t, "min(x, y)", (v, _) => Min(v[0], v[1]));
            yield return new($"{t}_max", two, t, "max(x, y)", (v, _) => Max(v[0], v[1]));
            yield return new($"{t}_clamp", one, t, "clamp(x, 3, 1000)", (v, _) => v[0].Within(3, 1000));
            yield return new($"{t}_diff", two, t, "if x > y then wrap(x - y) else wrap(y - x)", (v, _) => Abs(v[0] - v[1]));
            yield return new($"{t}_halve", one, t, "x / 2", (v, _) => Toward0(v[0], 1));
            yield return new($"{t}_by_64", one, t, "x / 64", (v, _) => Toward0(v[0], 6));
            yield return new($"{t}_rest_64", one, t, "x % 64", (v, _) => v[0] - Toward0(v[0], 6).Times(6));
            yield return new($"{t}_times_3", one, t, "wrap(x * 3)", (v, _) => v[0] + v[0].Times(1));
            yield return new($"{t}_times_10", one, t, "wrap(x * 10)", (v, _) => v[0].Times(1) + v[0].Times(3));
            yield return new($"{t}_times_8_sat", one, t, "sat(x * 8)", (v, _) => Within(v[0].Times(3), t));
            yield return new($"{t}_shr_7", one, t, "x >> 7", (v, _) => v[0].Over(7));
            yield return new($"{t}_shl_7", one, t, "x << 7", (v, _) => v[0].Times(7));
            yield return new($"{t}_shr", two, t, $"x >> (y & {n - 1})", (v, _) => By(v[0], v[1], n, (x, k) => x.Over(k)));
            yield return new($"{t}_shl", two, t, $"x << (y & {n - 1})", (v, _) => By(v[0], v[1], n, (x, k) => x.Times(k)));
            foreach (var (name, op) in new[] { ("lt", "<"), ("le", "<="), ("gt", ">"), ("ge", ">="), ("eq", "=="), ("ne", "!=") }) {
                int Says(Whole x, Whole y) => op switch { "<" => x.Less(y), "<=" => y.Less(x) ^ 1, ">" => y.Less(x), ">=" => x.Less(y) ^ 1, "==" => x.Same(y), _ => x.Same(y) ^ 1 };
                yield return new($"{t}_{name}", two, "bool", $"x {op} y", (v, _) => Truth(v[0].B, Says(v[0], v[1])));
            }
            foreach (var to in new[] { "u8", "i8", "u16", "i16", "u32", "i32", "u64", "i64" }.Where(k => k != t)) {
                yield return new($"{t}_to_{to}_sat", one, to, $"sat({to}(x))", (v, _) => Within(v[0], to));
                yield return new($"{t}_to_{to}_wrap", one, to, $"wrap({to}(x))", (v, _) => v[0]);
            }
            if (s) {
                yield return new($"{t}_neg_sat", one, t, "sat(-x)", (v, _) => Within(Neg(v[0]), t));
                yield return new($"{t}_abs_sat", one, t, "sat(abs(x))", (v, _) => Within(Abs(v[0]), t));
            } else {
                yield return new($"{t}_popcount", one, t, "popcount(x)", (v, _) => Number(v[0].B, v[0].Bits[..n]));
                yield return new($"{t}_lzcnt", one, t, "lzcnt(x)", (v, _) => Count(v[0], n, false));
                yield return new($"{t}_tzcnt", one, t, "tzcnt(x)", (v, _) => Count(v[0], n, true));
                yield return new($"{t}_bswap", one, t, "bswap(x)", (v, _) => new(v[0].B, [.. Enumerable.Range(0, n).Select(i => v[0][n - 8 - i / 8 * 8 + i % 8]), Bdd.False]));
                yield return new($"{t}_rotl", two, t, "rotl(x, y)", (v, _) => By(v[0], v[1], n, (x, k) => Turn(x, k, n)));
                yield return new($"{t}_rotr", two, t, "rotr(x, y)", (v, _) => By(v[0], v[1], n, (x, k) => Turn(x, n - k, n)));
                yield return new($"{t}_rotl_13", one, t, "rotl(x, 13)", (v, _) => Turn(v[0], 13, n));
            }
            foreach (var d in new[] { 3, 5, 7, 10, 60, 641, 1000, 1000000007 }) {
                yield return new($"{t}_over_{d}", one, t, $"x / {d}", (v, _) => v[1], d);
                yield return new($"{t}_rest_{d}", one, t, $"x % {d}", (v, _) => v[2], d);
            }
            yield return new($"{t}_to_fixed", one, "fixed64", "fixed64(x)", (v, _) => Within(v[0].Times(16), "fixed64"));
        }
        foreach (var (t, scale) in new[] { ("fixed64", 16), ("unit64", 62) }) {
            Arg[] one = [Arg.Of(t)], two = [Arg.Of(t), Arg.Of(t)]; BigInteger unit = BigInteger.One << scale;
            yield return new($"{t}_add", two, t, "x + y", (v, _) => Within(v[0] + v[1], t));
            yield return new($"{t}_sub", two, t, "x - y", (v, _) => Within(v[0] - v[1], t));
            yield return new($"{t}_mul", two, t, "x * y", (v, times) => Within(times(v[0], v[1]).Nearest(scale), t));
            yield return new($"{t}_square", one, t, "x * x", (v, times) => Within(times(v[0], v[0]).Nearest(scale), t));
            yield return new($"{t}_neg", one, t, "-x", (v, _) => Within(Neg(v[0]), t));
            yield return new($"{t}_abs", one, t, "abs(x)", (v, _) => Within(Abs(v[0]), t));
            yield return new($"{t}_min", two, t, "min(x, y)", (v, _) => Min(v[0], v[1]));
            yield return new($"{t}_max", two, t, "max(x, y)", (v, _) => Max(v[0], v[1]));
            yield return new($"{t}_clamp", one, t, "clamp(x, -0.5, 1)", (v, _) => v[0].Within(-unit / 2, unit));
            yield return new($"{t}_half", one, t, "x * 0.5", (v, _) => v[0].Nearest(1));
            yield return new($"{t}_by_2", one, t, "x / 2", (v, _) => v[0].Nearest(1));
            yield return new($"{t}_by_8", one, t, "x / 8", (v, _) => v[0].Nearest(3));
            yield return new($"{t}_twice", one, t, "x * 2", (v, _) => Within(v[0].Times(1), t));
            yield return new($"{t}_times_3", one, t, "x * 3", (v, _) => Within(v[0] + v[0].Times(1), t));
            yield return new($"{t}_times_0_75", one, t, "x * 0.75", (v, _) => (v[0] + v[0].Times(1)).Nearest(2));
            yield return new($"{t}_add_1", one, t, "x + 1", (v, _) => Within(v[0] + Whole.Of(v[0].B, unit), t));
            yield return new($"{t}_floor", one, "i64", "floor(x)", (v, _) => v[0].Over(scale));
            yield return new($"{t}_round", one, "i64", "round(x)", (v, _) => v[0].Nearest(scale));
            yield return new($"{t}_floored", one, t, $"{t}(floor(x))", (v, _) => Within(v[0].Over(scale).Times(scale), t));
            yield return new($"{t}_lt", two, "bool", "x < y", (v, _) => Truth(v[0].B, v[0].Less(v[1])));
            yield return new($"{t}_eq", two, "bool", "x == y", (v, _) => Truth(v[0].B, v[0].Same(v[1])));
            yield return new($"{t}_raw", one, "i64", "raw(x)", (v, _) => v[0]);
            foreach (var d in new[] { 3, 10, 60 }) yield return new($"{t}_over_{d}", one, t, $"x / {d}", (v, _) => {
                // q and r have the sign of x. Past the half goes away from 0, and a half only comes up for an even divisor.
                var (q, twice, whole) = (v[1], Abs(v[2]).Times(1), Whole.Of(v[0].B, d)); var b = v[0].B; var up = b.Or(whole.Less(twice), b.And(whole.Same(twice), q[0]));
                return (q - 1).If(v[0].Negative, q + 1).If(up, q);
            }, d);
            yield return new($"{t}_mean", two, t, "(x + y) / 2", (v, _) => Within((v[0] + v[1]).Nearest(1), t));
        }
        var f = Arg.Of("fixed64"); var u = Arg.Of("unit64"); BigInteger m = 65536;
        yield return new("of_raw", [Arg.Of("i64")], "fixed64", "from_raw(x)", (v, _) => Within(v[0], "fixed64"));
        yield return new("unit_wrap_add", [u, u], "unit64", "wrap(x + y)", (v, _) => v[0] + v[1]);
        yield return new("unit_wrap_sub", [u, u], "unit64", "wrap(x - y)", (v, _) => v[0] - v[1]);
        yield return new("unit_to_fixed", [u], "fixed64", "fixed64(x)", (v, _) => v[0].Nearest(46));
        yield return new("unit_times_fixed", [u, f], "fixed64", "x * y", (v, times) => Within(times(v[0], v[1]).Nearest(62), "fixed64"));
        yield return new("fixed_to_unit", [Arg.Range("fixed64", "-2..2", -2 * m, 2 * m - 1)], "unit64", "unit64(x)", (v, _) => v[0].Times(46));
        // The shorter forms that a range allows.
        foreach (var (name, said, low, high) in new[] { ("unit", "-1..=1", -m, m), ("small", "-1000..=1000", -1000 * m, 1000 * m), ("part", "0..1", (BigInteger)0, m - 1), ("wide", "-1000000000..=1000000000", -1000000000 * m, 1000000000 * m) }) {
            var r = Arg.Range("fixed64", said, low, high);
            yield return new($"{name}_mul", [r, r], "fixed64", "x * y", (v, times) => Within(times(v[0], v[1]).Nearest(16), "fixed64"));
            yield return new($"{name}_mul_any", [r, f], "fixed64", "x * y", (v, times) => Within(times(v[0], v[1]).Nearest(16), "fixed64"));
            yield return new($"{name}_add", [r, r], "fixed64", "x + y", (v, _) => v[0] + v[1]);
            yield return new($"{name}_add_any", [r, f], "fixed64", "x + y", (v, _) => Within(v[0] + v[1], "fixed64"));
            yield return new($"{name}_floor", [r], "i32", "floor(x)", (v, _) => v[0].Over(16));
            yield return new($"{name}_round", [r], "i32", "round(x)", (v, _) => v[0].Nearest(16));
            yield return new($"{name}_sub_1", [r], "fixed64", "1 - x", (v, _) => Whole.Of(v[0].B, 65536) - v[0]);
            yield return new($"{name}_times_3", [r], "fixed64", "x * 3", (v, _) => v[0] + v[0].Times(1));
        }
    }
}
