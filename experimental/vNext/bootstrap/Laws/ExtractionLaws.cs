using System.Numerics;
using Puck.Compiler;

namespace Puck.Laws;

/// <summary>
/// Moving a part of a formula into a `let` before its statement either gives the same value on every case, or is refused; never another
/// answer. Parts are the whole-number operations, calls and choices inside each statement, moved one at a time. Functions: the 45 twins of
/// design/judges/twins (the Surface, e18dcba160), and the width law's random integer functions. Values come from native code.
/// </summary>
static class ExtractionLaws {
    const int Runs = 12;
    const string TwinHeader = "fn f{0}(n: u32 in 0..=9, big: u32, far: u64, s: i32 in -9..=9, p: fixed64 in -2..=2) -> {1} {{ {2} }}";
    const string TwinHelpers = "const table: [u8; 12] = [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11]\nstruct S { m: u32 }\nfn take(v: u32) -> u32 { return v }\nfn half(v: T) -> T where T in whole { return v / 2 }\n";

    /// <summary>The one-piece bodies of design/judges/twins/twins.txt: name, result type, body with `;` between statements.</summary>
    static readonly (string Name, string Type, string Body)[] Twins = [
        ("divide by a decimal", "fixed64", "return (n - 9) / 10.0"),
        ("times a decimal", "fixed64", "return (n - 9) * 0.5"),
        ("times a fixed-point name", "fixed64", "return (n - 9) * p"),
        ("added to a fixed-point name", "fixed64", "return p + (n - 9)"),
        ("sum past the type", "fixed64", "return (big + big) * 0.5"),
        ("product past 64 bits", "bool", "return far * far > 5"),
        ("product past 128 bits", "bool", "return far * far * far > 5"),
        ("quotient in a formula", "fixed64", "return ((n - 9) / 4) * 0.5"),
        ("quotient taken out of a formula", "fixed64", "return fixed64((n - 9) / 4) * 0.5"),
        ("rest in a formula", "fixed64", "return ((n - 9) % 4) * 0.5"),
        ("right shift in a formula", "fixed64", "return ((n - 9) >> 2) * 0.5"),
        ("low bits in a formula", "fixed64", "return ((n - 9) & 7) * 0.5"),
        ("quotient compared", "bool", "return (n - 9) / 4 == -1"),
        ("rest compared", "bool", "return (n - 9) % 4 == -2"),
        ("right shift compared", "bool", "return (n - 9) >> 2 == -2"),
        ("low bits compared", "bool", "return (n - 9) & 7 == 2"),
        ("compared", "bool", "return n - 9 < -5"),
        ("compared with fixed point", "bool", "return n - 9 < p"),
        ("absolute value", "u32", "return abs(n - 9)"),
        ("smaller of two", "bool", "return min(n - 9, 4) == -6"),
        ("clamped into its place", "u32 in 0..=5", "return clamp(n - 9)"),
        ("branch", "bool", "return (if n < 5 then n - 9 else 4) == -6"),
        ("left shift", "bool", "return (n - 9) << 1 == -12"),
        ("or", "bool", "return ((n - 9) | 1) == -5"),
        ("complement", "bool", "return ~(n - 9) == 5"),
        ("wrap", "u32", "return wrap(n - 9)"),
        ("wrap of a product", "u32", "return wrap((n - 9) * (n - 9))"),
        ("wrap of a quotient", "u32", "return wrap((n - 9) / 2)"),
        ("wrap of a right shift", "u32", "return wrap((n - 9) >> 1)"),
        ("sat", "u32", "return sat(n - 9)"),
        ("sat of a product", "u32", "return sat((n - 9) * 2)"),
        ("conversion that fits", "i32", "return i32(n - 9)"),
        ("conversion that does not", "u64", "return u64(n - 9)"),
        ("conversion of a sum", "u64", "return u64(big + big)"),
        ("into its own type", "u32", "return n - 9"),
        ("back into its own type", "u32", "return n - 9 + 9"),
        ("into another type", "i32", "return n - 9"),
        ("index", "u8", "return table[n - 9 + 9]"),
        ("argument", "u32", "return take(v = n - 9)"),
        ("argument of a function for several types", "u32", "return half(v = n - 9)"),
        ("member of a struct", "u32", "let x = S(m = n - 9);return x.m"),
        ("end of a for", "u32", "var c: u32 = 0;for i in 0..n - 9 { c += 1 };return c"),
        ("start of a var", "fixed64", "var v = n - 9;return v * 0.5"),
        ("two types", "fixed64", "return (n - s) * 0.5"),
        ("with an else", "u32", "let d: u32 = n - 9 else { return 7 };return d"),
        ("wrap through a choice", "u32", "return wrap(if n - 9 < 0 then 1u32 else 2u32)"),
        ("wrap through an index", "u8", "return wrap(table[n - 9 + 9] + 1)"),
        ("wrap through min", "u32", "return wrap(min(n - 9, 5) + 9)"),
        ("wrap of a quotient plus one", "u32", "return wrap((n - 9) / 2 + 1)"),
        ("wrap of a rest", "u32", "return wrap((n - 9) % 4 + 0)"),
        ("negative one under wrap", "u32", "return wrap(n + (-1))"),
        ("bit count of a sum", "u32", "return lzcnt(n + 1)"),
        ("left shift of a sum", "bool", "return (n + 1) << 31 == 0"),
        ("mixed widths", "bool", "return n + far < 5"),
        ("a name of a name", "bool", "let d = n - 9;let q = d;return q == -6"),
        ("a var that changes", "bool", "var m = n;let d = m - 9;m = 0;return d < 0"),
        ("a sum past its type, compared", "bool", "return big + big > 4294967295"),
    ];

    /// <summary>The planted mistake, for a law's test of itself: a split `let` widened as a type rule might, without the refusal under `wrap`.</summary>
    internal static bool Widened { get; set; }
    /// <summary>A mistake planted in the compiler's standing lets, by number (design/lets.md, "Plants"); 0 for none.</summary>
    internal static int Plant { get; set; }

    /// <summary>Programs whose answers the rule fixes (design/lets.md): values for n = 0 to 9, or null where it refuses them.</summary>
    static readonly (string Text, Func<long, long>? Value)[] Fixed = [
        ("fn f(n: u32 in 0..=9) -> u32 { let d = n - 9 return wrap(if d < 0 then 1u32 else 2u32) }", n => n < 9 ? 1 : 2),
        ("fn f(n: u32 in 0..=9) -> u32 { let d = n - 9 return wrap(d / 2) }", n => (long)((uint)(n - 9) / 2)),
        ("fn f(n: u32 in 0..=9) -> bool { let d = n - 9 let q = d return q < 0 }", n => n < 9 ? 1 : 0),
        ("fn f(n: u32 in 0..=9) -> u32 { let e = (n - 9) / 2 + 1 return wrap(e) }", null),
        ("fn f(n: u32 in 0..=9, w: u64) -> u64 { let e = n + w return wrap(e) }", null),
        ("fn f(n: u32 in 0..=9) -> bool { var m = n let d = m - 9 m = 0 return d < 0 }", n => n < 9 ? 1 : 0),
        ("fn f(n: u32 in 0..=9) -> u32 { let d = n - 9 else { return 7 } return wrap(d) }", null),
        // front/formulas seed 915604: a constant part that leaves the type, `32 - 72` in u32, stands, and the whole is proved to fit.
        ("fn f(n: u32 in 0..=9) -> u32 { let split = (n + 17) * (n - (32 - 72)) let t: u32 = split return t }", n => (n + 17) * (n + 40)),
        ("fn f(n: u32 in 0..=9) -> u32 { let d = n - (30 - 32) - 4 let t: u32 = d else { return 7 } return t }", n => n < 2 ? 7 : n - 2),
    ];

    /// <summary>Lets of lanes and the sum of lanes (front/formulas, seeds 113243 to 113245): the sum of one lane is that lane, so a version of
    /// one lane stands as a single number does and is accepted where the number is; past one lane, the comparison is refused as before.</summary>
    static readonly (string Text, bool Accepted)[] Lanes = [
        ("fn f(a: TxN, s: T) -> bool where T in i32, i64, N in 1..=1 { let q = (a + sum(a)) return all(q <= a) or s >= 0 }", true),
        ("fn f(a: TxN, b: TxN, s: T) -> bool where T in i32, i64, N in 1..=1 { let q = (a * sum(b)) return all(q <= a) or s >= 0 }", true),
        ("fn f(a: TxN, b: TxN, s: T) -> bool where T in i32, i64, N in 1..=1 { let q = (b - sum(a)) return all(q <= a) or s >= 0 }", true),
        ("fn f(a: T, b: T, s: T) -> bool where T in i32, i64 { let q = (a * b) return q <= a or s >= 0 }", true),
        ("fn f(a: TxN, s: T) -> bool where T in i32, i64, N in 2..=2 { let q = (a + sum(a)) return all(q <= a) or s >= 0 }", false),
        ("fn f(a: TxN, b: TxN, s: T) -> bool where T in i32, i64, N in 3..=3 { let q = (b - sum(a)) return all(q <= a) or s >= 0 }", false),
    ];

    public static void Check(Random rng, int seed, int modules) {
        foreach (var (text, accepted) in Lanes) {
            var made = new Session { LetsPlant = Plant }.Compile([new Source("lanes.puck", $"raw module X\n{text}\n")], false);
            Assert.True(made.Succeeded == accepted, $"seed {seed}: the rule {(accepted ? "accepts" : "refuses")} it, and the checker {(made.Succeeded ? "accepts" : "refuses")} it:\n{text}\n{string.Join('\n', made.All.Take(2))}");
        }
        foreach (var (text, value) in Fixed) {
            var made = new Session { LetsPlant = Plant }.Compile([new Source("fixed.puck", $"raw module X\n{text}\n")], false);
            Assert.True(made.Succeeded == value is not null, $"seed {seed}: the rule {(value is null ? "refuses" : "accepts")} it, and the checker {(made.Succeeded ? "accepts" : "refuses")} it:\n{text}\n{string.Join('\n', made.All.Take(2))}");
            if (value is null) continue;
            using var native = Native.Load(Inliner.Run(made.Modules["X"].Pir!, ["f"]), ["f"]);
            for (long n = 0; n <= 9; n++) {
                Assert.True(native.Call("f", [n]) == value(n), $"seed {seed}: at n = {n} it gives {native.Call("f", [n])}, the rule {value(n)}:\n{text}");
            }
        }
        var (splits, same, refused, grown, whole, parted) = (0, 0, 0, 0, 0, 0);
        // The twins, once a seed, with cases over n's whole range.
        var twins = Twins.Select((t, i) => (Text: string.Format(TwinHeader, i, t.Type, t.Body.Replace(";", " ")), Cases: (Func<int, long[]>)(run => [run % 10, rng.NextInt64(0, 1L << 32), rng.NextInt64() ^ ((long)rng.Next(2) << 63), rng.Next(-9, 10), rng.NextInt64(-2L << 16, (2L << 16) + 1)]))).ToList();
        Judge(twins, TwinHelpers, "twins");
        for (var m = 0; m < modules; m++) {
            var maker = new WidthLaws.Maker(rng);
            var made = Enumerable.Range(0, 20).Select(maker.Function).ToList();
            Judge([.. made.Select((f, i) => (System.Text.RegularExpressions.Regex.Replace(f.Text, @"^export fn f\d+\(", $"fn f{i}("), (Func<int, long[]>)(run => [.. f.Ends.Select(e => (long)Any(rng, e, run))])))], "", "width");
        }
        Assert.True(parted <= whole * (1 + Dearer), $"seed {seed}: functions whose ring parts stand in a `let` take {parted} instructions, and {whole} in one piece");
        Assert.True(modules < 10 || splits > modules * 10 && same > modules, $"seed {seed}: {splits} splits and {same} accepted alike: too few to judge");
        Console.WriteLine($"front/formulas: {splits} parts moved into a `let`, {same} gave the same values on every case and {refused} were refused; standing parts take {parted} instructions against {whole} in one piece, one of them {grown} more");

        void Judge(List<(string Text, Func<int, long[]> Cases)> functions, string helpers, string from) {
            var all = new List<(string Text, int Of, string Moved)>();
            foreach (var (text, _) in functions) {
                var of = all.Count;
                all.Add((text, -1, ""));
                foreach (var (split, moved) in Splits(text, of)) all.Add((split, of, moved));
            }
            // Name each function by its line, so that a refused one can be left out by its line.
            string[] lines = [.. all.Select((f, i) => System.Text.RegularExpressions.Regex.Replace(f.Text, @"^fn f\d+\(", $"fn g{i}("))];
            var fit = Enumerable.Range(0, lines.Length).ToHashSet();
            var why = new Dictionary<int, string>();
            Compiled c;
            Compiled Made(HashSet<int> of, bool unstood = false) {
                try {
                    return new Session { Unstood = unstood, LetsPlant = Plant }.Compile([new Source("split.puck", $"raw module X\n{string.Join('\n', lines.Select((l, i) => of.Contains(i) ? l : ""))}\n{helpers}")], false);
                } catch (Exception e) when (e is not LawFailure) {
                    // Name the program: compile each line alone until one throws.
                    var bad = of.Order().FirstOrDefault(i => { try { new Session().Compile([new Source("one.puck", $"raw module X\n{lines[i]}\n{helpers}")], false); return false; } catch (Exception) { return true; } });
                    throw new LawFailure($"seed {seed}: the compiler throws ({e.Message}) on:\n{lines[bad]}");
                }
            }
            // Which lines today's rule refuses (design/lets.md): a split accepted now and refused then stands for its expression.
            var today = Enumerable.Range(0, lines.Length).ToHashSet();
            Compiled t;
            while (!(t = Made(today, true)).Succeeded) {
                foreach (var d in t.All) today.Remove(d.Source.Position(d.Span.Start).Line - 2);
            }
            while (!(c = Made(fit)).Succeeded) {
                foreach (var d in c.All) {
                    var line = d.Source.Position(d.Span.Start).Line - 2;
                    Assert.True(line >= 0 && line < lines.Length, $"seed {seed}: a problem outside the {from} functions: {d}");
                    fit.Remove(line);
                    why.TryAdd(line, d.Code);
                }
            }
            string[] roots = [.. fit.Order().Select(i => $"g{i}")];
            if (roots.Length == 0) return;
            using var native = Native.Load(Inliner.Run(c.Modules["X"].Pir!, roots), roots);
            var cases = new Dictionary<int, long[][]>();
            for (var i = 0; i < all.Count; i++) {
                if (all[i].Of < 0) continue;
                splits++;
                var of = all[i].Of;
                // A ring part (+ - * over names and numbers) stands for itself in a `let`: where the one piece is accepted, so is the split.
                var ring = Ring(all[i].Moved);
                // Moving the only part that could fail out of a value before `else` leaves the `else` idle (T032): that refusal is the split's own.
                Assert.True(fit.Contains(i) || !fit.Contains(of) || !ring || why.GetValueOrDefault(i) == "T032", $"seed {seed}: moved into a `let`, a ring part the one piece accepts is refused ({why.GetValueOrDefault(i)}):\n{lines[of]}\n{lines[i]}");
                if (!fit.Contains(i)) { refused++; continue; }
                if (!fit.Contains(of)) continue;  // A split may answer where the one piece is refused: it adds an answer and changes none.
                if (ring && !today.Contains(i) && native.Code is { } code && code.Functions.Any(f => f.Name == $"g{of}") && code.Functions.Any(f => f.Name == $"g{i}")) {
                    var (a, b) = (Size(code, $"g{of}"), Size(code, $"g{i}"));
                    Assert.True(b.Spills <= a.Spills, $"seed {seed}: moved into a `let`, a ring part costs more: {b.Count} instructions and {b.Spills} stack accesses split, {a.Count} and {a.Spills} in one piece:\n{lines[of]}\n{lines[i]}");
                    (whole, parted, grown) = (whole + a.Count, parted + b.Count, Math.Max(grown, b.Count - a.Count));
                }
                var function = functions[all.Take(of + 1).Count(f => f.Of < 0) - 1];
                var runs = cases.TryGetValue(of, out var known) ? known : cases[of] = [.. Enumerable.Range(0, Runs).Select(function.Cases)];
                foreach (var args in runs) {
                    var (one, two) = (native.Call($"g{of}", args), native.Call($"g{i}", args));
                    Assert.True(one == two, $"seed {seed}: moved into a `let`, a part gives another answer for ({string.Join(", ", args)}): {one} in one piece, {two} split:\n{lines[of]}\n{lines[i]}");
                }
                same++;
            }
        }
    }

    /// <summary>The share by which functions with a standing `let` may be longer in all. One alone may be: a `let` names a value, which is worked out where
    /// it stands, before a branch that may not need it, and lives in a register until it is read, as a typed `let` does. 1,099 splits of
    /// seeds 1 to 3 took 0.1% more.</summary>
    const double Dearer = 0.02;

    /// <summary>Whether the part a split moved is a ring tree: <c>+ - *</c> and parentheses over names and numbers, no call.</summary>
    static bool Ring(string moved) => System.Text.RegularExpressions.Regex.IsMatch(moved, @"^[\sA-Za-z0-9_()+\-*]+$")
        && !System.Text.RegularExpressions.Regex.IsMatch(moved, @"[A-Za-z0-9_]\s*\(") && System.Text.RegularExpressions.Regex.IsMatch(moved, @"[+\-*]")
        && System.Text.RegularExpressions.Regex.IsMatch(moved, @"\b[A-Za-z_]\w*\b")
        // Of one type (design/lets.md): the twins' parameters by name; the width law's functions take a, b and c of one type.
        && System.Text.RegularExpressions.Regex.Matches(moved, @"\b[A-Za-z_]\w*\b").Select(m => TwinTypes.GetValueOrDefault(m.Value, "one")).Distinct().Count() <= 1;

    static readonly Dictionary<string, string> TwinTypes = new() { ["n"] = "u32", ["big"] = "u32", ["far"] = "u64", ["s"] = "i32", ["p"] = "fixed64" };

    /// <summary>The instruction count of a function's code and its accesses to the stack (spills and reloads).</summary>
    static (int Count, int Spills) Size(Puck.Compiler.X64.MachineCode code, string name) {
        var at = code.Function(name);
        var (count, spills) = (0, 0);
        for (var p = at.Offset; p < at.Offset + at.Size;) {
            var i = Puck.Compiler.X64.Instruction.Read(code.Text, p);
            count++;
            spills += i.Memory && i.Base is 4 or 5 ? 1 : 0;
            p = i.Next;
        }
        return (count, spills);
    }

    /// <summary>Each whole-number part of each statement of <paramref name="text"/>, moved into a `let` of its own just before the statement.</summary>
    static IEnumerable<(string Text, string Moved)> Splits(string text, int n) {
        var tree = Parser.Parse(new Source("one.puck", text), new Diagnostics());
        var block = Descendants(tree.Root).FirstOrDefault(s => s.Kind == SyntaxKind.Block);
        if (block.Tree is null) yield break;
        foreach (var statement in block.Nodes) {
            foreach (var part in Descendants(statement).Where(Movable)) {
                if (part.Span == statement.Span || Within(part, statement)) continue;
                var (at, from, to) = (statement.Span.Start, part.Span.Start, part.Span.End);
                var moved = text[from..to];
                // Fixed point rounds at a `let` by design; only whole numbers are held to one answer.
                if (moved.Contains('.') || System.Text.RegularExpressions.Regex.IsMatch(moved, @"\bp\b")) continue;
                var let = Widened && System.Text.RegularExpressions.Regex.IsMatch(moved, @"\bn\b") ? $"let split: i64 = {System.Text.RegularExpressions.Regex.Replace(moved, @"\bn\b", "i64(n)")} " : $"let split = {moved} ";
                var use = Widened ? "u32(split)" : "split";
                yield return (text[..at] + let + text[at..from] + use + text[to..], moved);
            }
        }
    }

    static bool Movable(Syntax s) => s.Kind is SyntaxKind.Binary or SyntaxKind.Unary or SyntaxKind.Invoke or SyntaxKind.Conditional;
    // A part inside an `else` block, or in a type, stays where it is.
    static bool Within(Syntax part, Syntax statement) => Descendants(statement).Any(b => b.Kind is SyntaxKind.Block or SyntaxKind.NamedType or SyntaxKind.RangedType && b.Span.Start <= part.Span.Start && part.Span.End <= b.Span.End);
    static IEnumerable<Syntax> Descendants(Syntax s) => s.Nodes.SelectMany(n => (IEnumerable<Syntax>)[n, .. Descendants(n)]);
    static BigInteger Any(Random rng, (BigInteger Low, BigInteger High) e, int run) => run switch {
        0 => e.Low, 1 => e.High,
        _ => rng.Next(3) == 0 ? BigInteger.Min(BigInteger.Max(rng.Next(-9, 10), e.Low), e.High) : e.Low + ((e.High - e.Low) * rng.Next() / int.MaxValue),
    };
}
