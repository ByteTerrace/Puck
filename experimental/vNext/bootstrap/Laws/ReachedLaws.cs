using System.Numerics;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// Checks that a range the checker proves holds over the values that reach it, where a comparison of lanes mixes types: a `fixed64` vector
/// beside an integer of another width under `all` or `any`. Each function promises a random result range; those accepted run natively on
/// cases at the ends and in between, and what they return must lie in it.
/// </summary>
static class ReachedLaws {
    const int Functions = 40, Runs = 16;
    static readonly string[] Wholes = ["i8", "i16", "i32", "i64", "u8", "u16", "u32"];

    public static void Check(Random rng, int seed, int modules) {
        var (accepted, values) = (0, 0);
        for (var m = 0; m < modules; m++) {
            var made = new List<(string Text, int Lanes, (int Low, int High) V, (int Low, int High) N, (int Low, int High) R)>();
            for (var i = 0; i < Functions; i++) {
                var lanes = rng.Next(2, 5);
                var whole = Wholes[rng.Next(Wholes.Length)];
                var v = rng.Next(-100, 50) is var vl ? (vl, vl + rng.Next(0, 200)) : default;
                var n = rng.Next(whole[0] == 'u' ? 0 : -50, 50) is var nl ? (nl, nl + rng.Next(0, 100)) : default;
                var r = rng.Next(-100, 50) is var rl ? (rl, rl + rng.Next(0, 150)) : default;
                var (ask, cmp) = (rng.Next(2) == 0 ? "all" : "any", new[] { "<=", "<", ">=", ">" }[rng.Next(4)]);
                var (left, right) = rng.Next(2) == 0 ? ("v", "n") : ("n", "v");
                // Native code takes single numbers, so the lanes come one by one and stand together inside.
                var each = string.Join(", ", Enumerable.Range(0, lanes).Select(k => $"v{k}: fixed64 in {v.Item1}..={v.Item2}"));
                var together = string.Join(", ", Enumerable.Range(0, lanes).Select(k => $"v{k}"));
                made.Add(($"export fn f{i}({each}, n: {whole} in {n.Item1}..={n.Item2}) -> fixed64 in {r.Item1}..={r.Item2} {{ let v = ({together}) if {ask}({left} {cmp} {right}) {{ return v.{"xyzw"[rng.Next(lanes)]} }} return {r.Item1} }}",
                    lanes, v, n, r));
            }
            string[] all = [.. made.Select(f => f.Text)];
            var fit = Enumerable.Range(0, all.Length).ToHashSet();
            Compiled c;
            while (!(c = new Session().Compile([new Source("reached.puck", $"module R\n{string.Join('\n', all.Select((f, i) => fit.Contains(i) ? f : ""))}\n")], false)).Succeeded) {
                foreach (var d in c.All) {
                    var line = d.Source.Position(d.Span.Start).Line - 2;
                    Assert.True(fit.Remove(line), $"seed {seed}: a problem outside the functions: {d}");
                }
            }
            if (fit.Count == 0) {
                continue;
            }
            string[] roots = [.. fit.Order().Select(i => $"f{i}")];
            using var native = Native.Load(Inliner.Run(c.Modules["R"].Pir!, roots), roots);
            foreach (var i in fit.Order()) {
                accepted++;
                var (text, lanes, vr, nr, rr) = made[i];
                for (var run = 0; run < Runs; run++) {
                    long Pick((int Low, int High) e, long scale) => run switch {
                        0 => e.Low * scale, 1 => e.High * scale,
                        _ => e.Low * scale + (long)((e.High - e.Low) * scale * rng.NextDouble()),
                    };
                    long[] args = [.. Enumerable.Range(0, lanes).Select(_ => Pick(vr, 65536)), Pick(nr, 1)];
                    var got = native.Call($"f{i}", args);
                    Assert.True(got >= rr.Low * 65536L && got <= rr.High * 65536L,
                        $"seed {seed}: proved in {rr.Low}..={rr.High}, and it returns {got / 65536.0} for v = ({string.Join(", ", args[..^1].Select(a => a / 65536.0))}), n = {args[^1]}:\n{text}");
                    values++;
                }
            }
        }
        Assert.True(modules < 10 || accepted > modules * Functions / 8, $"seed {seed}: only {accepted} functions accepted, too few to judge");
        Console.WriteLine($"front/formulas: {accepted} ranges proved over lanes of mixed types held for {values} values that reached them");
    }
}
