using System.Numerics;
using Puck.Compiler;
using Puck.Formats;
using Puck.Pir;

namespace Puck.Laws;

/// <summary>
/// Checks that the rule on exact width gives every program that the narrower rule of before accepted its value of before.
/// </summary>
/// <remarks>
/// Before, <c>+ - * / % &amp; &gt;&gt;</c> and <c>sum</c> carried exact width to their operands (<see cref="Session.Older"/>). The rule
/// (<c>spec/lang.md §4</c>, "Exact width") adds <c>min</c>, <c>max</c>, <c>clamp</c>, <c>abs</c> and <c>if</c>. Generator: integer expressions before an <c>else</c>
/// and in comparisons, with parameters of small, large and full ranges. A program that both accept must give one value or take the <c>else</c> in both.
/// Programs that only the rule accepts are counted and not compared. Values come from native code on 24 inputs, many of them at the ends.
/// </remarks>
static class WidthLaws {
    const int Functions = 40, Runs = 24;

    internal sealed class Maker(Random rng) {
        T One<T>(params T[] of) => of[rng.Next(of.Length)];
        string type = "i32";

        /// <summary>An expression in a, b and c of <paramref name="of"/>.</summary>
        public string Expression(int size, string of) {
            type = of;
            return Make(size);
        }

        string Make(int size) {
            if (size <= 0) {
                return rng.Next(6) == 0 ? $"{rng.Next(1, 100)}" : One("a", "a", "b", "b", "c");
            }
            string X() => Make(rng.Next(size));
            return rng.Next(16) switch {
                0 or 1 => $"({X()} + {X()})", 2 => $"({X()} - {X()})", 3 or 4 or 5 => $"({X()} * {X()})", 6 => $"({X()} / {rng.Next(2, 9)})", 7 => $"({X()} % {rng.Next(2, 9)})",
                8 or 9 => $"min({X()}, {X()})", 10 or 11 => $"max({X()}, {X()})", 12 => $"clamp({X()}, {rng.Next(0, 9)}, {rng.Next(9, 120)})", 13 => type[0] == 'i' ? $"abs({X()})" : $"({X()} >> {rng.Next(1, 5)})",
                14 => $"(if {X()} {One("<", ">=")} {One("a", "b", "7")} then {X()} else {X()})", _ => $"({X()} {One("|", "^", "&")} {X()})",
            };
        }

        /// <summary>Returns one function on one line, its parameters' ends and their type.</summary>
        public (string Text, Kind Type, (BigInteger Low, BigInteger High)[] Ends) Function(int n) {
            var kind = One(Kind.I32, Kind.I32, Kind.I64, Kind.I16, Kind.U32, Kind.I8);
            type = kind.Name;
            var full = Puck.Compiler.Range.Of(PType.Of(kind));
            (BigInteger Low, BigInteger High)[] ends = [.. Enumerable.Range(0, 3).Select(_ => {
                var most = BigInteger.One << rng.Next(1, PType.Of(kind).Width - 1);
                return rng.Next(3) == 0 ? (full.Low, full.High) : (BigInteger.Max(full.Low, rng.Next(2) == 0 ? -most : 0), BigInteger.Min(full.High, most));
            })];
            var takes = string.Join(", ", "abc".Zip(ends, (name, e) => $"{name}: {type}{(e == (full.Low, full.High) ? "" : $" in {e.Low}..={e.High}")}"));
            var of = Make(rng.Next(2, 6));
            var body = rng.Next(4) == 0 ? $"return if {of} {One("<", ">", "==")} {Make(1)} then 1 else 0" : $"let t: {type} = {of} else {{ return 77 }} return t";
            return ($"export fn f{n}({takes}) -> {type} {{ {body} }}", kind, ends);
        }
    }

    /// <summary>Returns the functions that the compiler accepts under one rule.</summary>
    static HashSet<int> Accepted(string[] all, bool older) {
        var fit = Enumerable.Range(0, all.Length).ToHashSet();
        while (true) {
            // A line for each function keeps its number. One that is refused leaves an empty line.
            var made = Compile(all, fit, older);
            if (made.Succeeded) {
                return fit;
            }
            foreach (var d in made.All) {
                var line = d.Source.Position(d.Span.Start).Line - 2;
                Assert.True(line >= 0 && line < all.Length && fit.Contains(line) | made.All.Count > 1, $"a problem outside the functions: {d}");
                Assert.True(d.Code[0] is 'R' or 'T', $"expected a refusal of a range or a type:\n{d}\n{all[line]}");
                fit.Remove(line);
            }
        }
    }

    static Compiled Compile(string[] all, HashSet<int> of, bool older) =>
        new Session { Older = older }.Compile([new Source("width.puck", $"module W\n{string.Join('\n', all.Select((f, i) => of.Contains(i) ? f : ""))}\n")], false);

    public static void Check(Random rng, int seed, int modules) {
        var (both, widerOnly, differing, taken, values) = (0, 0, 0, 0, 0);
        for (var m = 0; m < modules; m++) {
            var maker = new Maker(rng);
            var made = Enumerable.Range(0, Functions).Select(maker.Function).ToArray();
            string[] all = [.. made.Select(f => f.Text)];
            var (today, planned) = (Accepted(all, true), Accepted(all, false));
            Assert.True(today.IsSubsetOf(planned), $"seed {seed}: the rule refuses what the narrower one of before accepts:\n{string.Join('\n', today.Except(planned).Take(3).Select(i => all[i]))}");
            widerOnly += planned.Count - today.Count;
            if (today.Count == 0) {
                continue;
            }
            string[] roots = [.. today.Order().Select(i => $"f{i}")];
            Native Load(bool older) => Native.Load(Inliner.Run(Compile(all, today, older).Modules["W"].Pir!, roots), roots);
            using var pair = new Two(Load(true), Load(false));
            var (one, two) = pair;
            foreach (var i in today.Order()) {
                both++;
                var uses = all[i].Contains("min(", StringComparison.Ordinal) || all[i].Contains("max(", StringComparison.Ordinal) || all[i].Contains("clamp(", StringComparison.Ordinal) || all[i].Contains("abs(", StringComparison.Ordinal) || all[i].Contains("(if ", StringComparison.Ordinal);
                differing += uses ? 1 : 0;
                for (var run = 0; run < Runs; run++) {
                    long[] args = [.. made[i].Ends.Select(e => (long)Any(rng, e, run))];
                    var (a, b) = (one.Call($"f{i}", args), two.Call($"f{i}", args));
                    Assert.True(a == b, $"seed {seed}: both rules accept it, and for a, b, c = {string.Join(", ", args)} the rule of before gives {a}, the rule {b}:\n{all[i]}");
                    taken += a == 77 ? 1 : 0;
                    values++;
                }
            }
        }
        // One module alone can hold few of a kind.
        Assert.True(both > 0 && modules < 10 || both > modules * Functions / 8 && differing > modules * Functions / 16 && taken > both && widerOnly > modules, $"seed {seed}: {both} accepted by both, {differing} with a wider carrier, {taken} times the `else`, {widerOnly} by the rule alone: too few to compare");
        Console.WriteLine($"front/formulas: {both} programs accepted under the rule on exact width and the narrower one of before, {differing} with min, max, clamp, abs or if, gave {values} equal values ({taken} times the `else`); {widerOnly} more pass the rule alone");
    }

    /// <summary>
    /// Where a widened exact result meets its type (spec/lang.md §4, "Exact width"): `min`, `max`, `clamp`, `abs` and `if` carry it, on single
    /// numbers and over lanes alike, and a function's argument is a place that needs its type. So a built-in and the same `if` are accepted
    /// alike and give one value, and where a generic function that does the same is accepted, the built-in is too, with that value.
    /// </summary>
    public static void Meets(Random rng, int seed, int modules) {
        var (alike, narrowed, ran) = (0, 0, 0);
        // Helpers stand after the functions, so that a function's line is its number.
        const string Helpers = "fn big(p: T, q: T) -> T where T in whole { return max(p, q) }\nfn big_lanes(p: Tx3, q: Tx3) -> Tx3 where T in whole { return max(p, q) }\n"
            + "fn small(p: T, q: T) -> T where T in whole { return min(p, q) }\nfn small_lanes(p: Tx3, q: Tx3) -> Tx3 where T in whole { return min(p, q) }\n"
            + "fn size(p: T in -127..=127) -> T where T in signed { return abs(p) }\nfn size_lanes(p: Tx3 in -127..=127) -> Tx3 where T in signed { return abs(p) }\n"
            + "fn held(p: T) -> T where T in whole { return clamp(p, 3, 90) }\nfn held_lanes(p: Tx3) -> Tx3 where T in whole { return clamp(p, 3, 90) }\n";
        for (var m = 0; m < modules; m++) {
            var maker = new Maker(rng);
            var cases = new List<(string[] Forms, (BigInteger, BigInteger)[] Ends, bool Else)>();
            for (var n = 0; n < Functions / 2; n++) {
                var (_, kind, ends) = maker.Function(n);
                var type = kind.Name;
                var signed = PType.Of(kind).IsSigned;
                var lanes = rng.Next(3) == 0;
                string V(string x) => lanes ? System.Text.RegularExpressions.Regex.Replace(x, @"\b([abc])\b", "v$1") : x;
                // A part that reads no parameter has nothing to take an `else`, so it says nothing of where an exact result meets its type.
                string Reads(int size) {
                    while (true) {
                        var made = maker.Expression(size, type);
                        if (System.Text.RegularExpressions.Regex.IsMatch(made, @"\b[abc]\b")) return made;
                    }
                }
                var (x, y) = (V(Reads(rng.Next(2, 4))), V(maker.Expression(1, type)));
                var carrier = rng.Next(signed ? 4 : 3);
                var tail = lanes ? "_lanes" : "";
                string[] forms = carrier switch {
                    0 => [$"max({x}, {y})", $"(if {x} >= {y} then {x} else {y})", $"big{tail}(p = {x}, q = {y})"],
                    1 => [$"min({x}, {y})", $"(if {x} <= {y} then {x} else {y})", $"small{tail}(p = {x}, q = {y})"],
                    2 => [$"clamp({x}, 3, 90)", $"(if {x} < 3 then {(lanes ? $"{type}x3(3)" : "3")} else (if {x} > 90 then {(lanes ? $"{type}x3(90)" : "90")} else {x}))", $"held{tail}(p = {x})"],
                    _ => [$"abs({x})", $"(if {x} < 0 then -{x} else {x})", $"size{tail}(p = {x})"],
                };
                var vectors = lanes ? "let va = (a, b, c) let vb = (b, c, a) let vc = (c, a, b) " : "";
                var takes = string.Join(", ", "abc".Zip(ends, (name, e) => $"{name}: {type} in {e.Low}..={e.High}"));
                var before = rng.Next(2) == 0;  // One context for all three forms.
                string Body(string form) => lanes ? $"{vectors}return if all({form} < {V("b")} + 1) then 1 else 0"
                    : before ? $"let t: {type} = {form} else {{ return 77 }} return t" : $"return if {form} < {y} + 1 then 1 else 0";
                // An `if` takes one condition, so over lanes it has no form of its own: there the built-in stands twice.
                if (lanes) forms[1] = forms[0];
                var bodies = forms.Select(Body).ToArray();
                cases.Add(([.. bodies.Select((b, k) => $"export fn f{3 * n + k}({takes}) -> {type} {{ {b} }}")], ends, !lanes && before));
            }
            string[] all = [.. cases.SelectMany(c => c.Forms)];
            var made = new Session().Compile([new Source("meet.puck", $"module W\n{string.Join('\n', all)}\n{Helpers}")], false);
            var refused = made.All.Select(d => d.Source.Position(d.Span.Start).Line - 2).ToHashSet();
            Assert.True(refused.All(line => line >= 0 && line < all.Length), $"seed {seed}: a helper was refused:\n{string.Join("\n", made.All.Where(d => d.Source.Position(d.Span.Start).Line - 2 >= all.Length))}");
            var fit = Enumerable.Range(0, all.Length).Where(i => !refused.Contains(i)).ToHashSet();
            var accepted = new Session().Compile([new Source("meet.puck", $"module W\n{string.Join('\n', all.Select((f, i) => fit.Contains(i) ? f : ""))}\n{Helpers}")], false);
            Assert.True(accepted.Succeeded, $"seed {seed}: what was accepted alone is refused together:\n{string.Join('\n', accepted.All)}");
            string[] roots = [.. fit.Order().Select(i => $"f{i}")];
            using var native = roots.Length == 0 ? null : Native.Load(Inliner.Run(accepted.Modules["W"].Pir!, roots), roots);
            for (var n = 0; n < cases.Count; n++) {
                var (built, chosen, called) = (fit.Contains(3 * n), fit.Contains(3 * n + 1), fit.Contains(3 * n + 2));
                Assert.True(built == chosen, $"seed {seed}: the built-in is {(built ? "accepted" : "refused")} and the same `if` {(chosen ? "accepted" : "refused")}:\n{all[3 * n]}\n{all[3 * n + 1]}");
                Assert.True(!called || built, $"seed {seed}: a generic function is accepted where the built-in that it calls is refused:\n{all[3 * n + 2]}\n{all[3 * n]}");
                alike += built ? 1 : 0;
                narrowed += built && !called ? 1 : 0;
                for (var run = 0; run < Runs && built; run++) {
                    long[] args = [.. cases[n].Ends.Select(e => (long)Any(rng, e, run))];
                    var value = native!.Call($"f{3 * n}", args);
                    Assert.True(native.Call($"f{3 * n + 1}", args) == value, $"seed {seed}: for a, b, c = {string.Join(", ", args)} the built-in and the same `if` differ:\n{all[3 * n]}\n{all[3 * n + 1]}");
                    // Before an `else`, an argument that does not fit its parameter takes the branch: the function is a place.
                    Assert.True(!called || native.Call($"f{3 * n + 2}", args) is var through && (through == value || cases[n].Else && through == 77), $"seed {seed}: for a, b, c = {string.Join(", ", args)} the generic function and the built-in differ:\n{all[3 * n + 2]}");
                    ran++;
                }
            }
        }
        Assert.True(modules < 10 || alike > modules * Functions / 8 && narrowed > modules, $"seed {seed}: {alike} accepted alike, {narrowed} narrowed by a function: too few to judge");
        Console.WriteLine($"front/formulas: {alike} built-ins and the same `if` accepted alike over single numbers and lanes, {ran} values equal; a function's argument narrowed {narrowed} of them");
    }

    static BigInteger Any(Random rng, (BigInteger Low, BigInteger High) e, int run) => run switch {
        0 => e.Low, 1 => e.High,
        _ => rng.Next(4) switch { 0 => rng.Next(2) == 0 ? e.Low : e.High, 1 => BigInteger.Min(BigInteger.Max(rng.Next(-9, 10), e.Low), e.High), _ => e.Low + ((e.High - e.Low) * rng.Next() / int.MaxValue) },
    };

    sealed class Two(Native one, Native two) : IDisposable {
        public void Deconstruct(out Native a, out Native b) => (a, b) = (one, two);
        public void Dispose() {
            one.Dispose();
            two.Dispose();
        }
    }
}
