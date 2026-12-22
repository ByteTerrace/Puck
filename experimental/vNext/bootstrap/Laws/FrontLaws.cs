using Puck.Compiler;

namespace Puck.Laws;

public static partial class FrontLaws {
    // The world of the lift, whose pass reads elements of a sampled array.
    const string Lift = """
        module Lift
        struct Lever { dir: fixed64x2 in -1..=1 held: u16 }
        input lever: Lever
        state {
          height: fixed64 = 0
          offset: fixed64 = 0.1
          small: fixed32 = 0
          count: i32 = 0
          on: bool = false
          at: fixed64x2 = (0, 0)
        }
        const stride: fixed64 = 0.01
        const primes: [u32; 3] = [2, 3, 5]
        struct Pair { a: i32 b: i32 }
        fn twice(x: fixed64) -> fixed64 { return x * 2 }
        fn half(x: float32) -> float32 { return x * 0.5 }
        tick {
          let step = lever.dir.y * stride
          height = clamp(height + step, -1, 1)
        }
        pass paint: graphics(screen, clear = (0, 0, 0, 1)) {
          vertex(i: vertex_index) -> position {
            (corner(i) + (shown(offset), shown(height)), 0, 1)
          }
          fragment -> color0 { (0, 1, 1, 1) }
          draw 3
        }

        world Hall {
          rate 60
          seat pad
          Lift(lever = pad)
          budget { cpu 64 KiB, gpu 1 MiB }
        }

        """;

    // Try non-overlapping edits including suggestions and placeholders that puckc check --fix skips.
    internal static (string Text, Compiled Last, int Rounds) Fixed(string text) {
        var c = Compile(text);
        var rounds = 0;
        for (; rounds < 12 && c.All.Count > 0; rounds++) {
            var next = Diagnostics.Apply(c.All[0].Source, c.All);
            if (next == text) break;
            text = next;
            c = Compile(text);
        }
        return (text, c, rounds);
    }

    /// <summary>
    /// front/refused: what a case cannot say. A program refused only when composed, the offsets that a pass reads from a sampled
    /// array, R013 that only code generation finds, and the rewrites that the help of R001 before `else` offers, each compiled.
    /// The refusals that a check finds are files in cases/refused and cases/shown, run by front/cases.
    /// </summary>
    public static void Refused() {
        // Comparisons that cannot hold together are told where they stand, each by its place; two that say the same thing twice are fine.
        const string apart = "module M\nfn two(x: i32 in 0..=9, y: i32 in 0..=9) -> i32 where x < y and y < x { return x }\n"
            + "fn three(a: i32 in 0..=9, b: i32 in 0..=9, c: i32 in 0..=9) -> i32 where a < b and b < c and c < a { return a }\n"
            + "fn far(x: i32 in 0..=9, y: i32 in 0..=9) -> i32 where y <= x and x > 20 { return x }\n"
            + "fn same(x: i32 in 0..=9, y: i32 in 0..=9) -> i32 where x <= y and y <= x and x + y <= 18 { return x }\n";
        var never = Compile(apart).All;
        Diagnostic? Of(string name) => never.FirstOrDefault(d => d.Code == "T047" && d.Problem.Contains($"`{name}`"));
        Assert.True(never.Count(d => d.Code == "T047") == 3 && Of("two") is { Message: { Note: { } both, Places.Count: 1 } } && both.Contains("`x < y` and `y < x` cannot both hold")
            && Of("three") is { Message: { Note: { } all, Places.Count: 2 } } && all.Contains("`a < b`, `b < c` and `c < a` cannot all hold")
            && Of("far") is { Message: { Note: { } one, Places.Count: 0 } } && one.StartsWith("`x > 20` cannot hold", StringComparison.Ordinal),
            $"Each comparison that takes part is named.\n{string.Join('\n', never)}");
        Plants.Now = Plants.OppositeUnasked;
        try {
            Assert.True(Compile(apart).All.Where(d => d.Code == "T047").ToList() is [var only] && only.Problem.Contains("`far`"), "opposite unasked: a function whose comparisons contradict each other within the ranges is refused all the same");
        } finally {
            Plants.Now = null;
        }
        // A world whose port reads an export that has an error is not composed.
        var worlds = new Session().Compile([
            new Source("reader.puck", "module Reader\nimport Sender\ninput level: u32?\nworld reader { rate 60 port level from sender.level Reader(level = level) budget { cpu 64 KiB, gpu 1 MiB } }\n"),
            new Source("sender.puck", "module Sender\nstate { level: u32 = 1 }\nworld sender { rate 60 Sender() export level = Sender.level budget { cpu 64 KiB, gpu 1 MiB } }\n"),
        ], true);
        Assert.True(worlds.All.Any(e => e.Code == "N010") && worlds.Worlds.Count == 0, $"A module that does not export its state needs N010, and no world:\n{string.Join('\n', worlds.All)}");
        var kernels = Compile(GpuLaws.Kernels);
        Assert.True(kernels.Succeeded, string.Join('\n', kernels.Diagnostics));
        foreach (var (access, code) in new[] { ("series[777]", "R005"), ("following[i]", "E003") }) {
            var bad = Compile(GpuLaws.Kernels.Replace("series[i]", access, StringComparison.Ordinal));
            Assert.True(bad.Diagnostics.Any(d => d.Code == code), $"{access} should produce {code}: {string.Join('\n', bad.Diagnostics)}");
        }
        var sampled = Lift.Replace("state {", "struct Dot { pos: fixed64x2 mark: u8 }\nstate { dots: [Dot; 3]", StringComparison.Ordinal)
            .Replace("(corner(i) + (shown(offset), shown(height))", "let mark = shown(dots[i].mark)\n    (corner(i) + shown(dots[i].pos)", StringComparison.Ordinal);
        var read = Compile(sampled);
        Assert.True(read.Succeeded, $"vertex index should be proved in bounds of sampled array:\n{string.Join('\n', read.Diagnostics)}");
        var d = new Diagnostics();
        var tree = Front.Parse(new Source("dots.puck", sampled), d);
        var pass = Checker.Check(tree.Root.All(SyntaxKind.Module).Single(), d, new Dictionary<string, ModuleInterface>()).Passes.Single();
        var mark = pass.Samples.Single(s => s.Stored.Width == 8);
        Assert.Equal((16, 24, Ty.U32), (mark.Offset, mark.Indices.Single().Stride, mark.Type), "sampled byte offset, stride, and type before extraction");
        Assert.True(Compile(sampled.Replace("draw 3", "draw 4", StringComparison.Ordinal)).Diagnostics.Any(d => d.Code == "R005"), "draw 4 must report R005 for reading past sampled array");
        // Expect no diagnostics for the nested u64x4 calls, or R013 for a stack allocation or the inlining limit.
        const string Through = "raw module Four\nfn mixed(v: u64x4) -> u64x4 { WORK return v ^ (v >> 7) }\nfn twice(v: u64x4) -> u64x4 { return mixed(v = mixed(v = v)) }\nexport fn f(p: [u8; 32]) -> u64 { return twice(v = load(u64x4, p)).x }\n";
        foreach (var (work, says) in new[] { ("", null), ("let room = stack(16) store(u64, room, v.x)", "`f` calls `mixed`, which passes or returns `u64x4` and must be inlined. Move `stack(...)`"), (string.Concat(Enumerable.Range(0, 1200).Select(i => $"store(u64, address(far), {i}) ")), "below 2048 operations") }) {
            var late = new Session().Compile([new Source("four.puck", Through.Replace("WORK", work) + "cell far\n")], true).Diagnostics.ToList();
            Assert.True(says is null ? late.Count == 0 : late is [{ Code: "R013" } only] && only.Problem.Contains(says), $"unexpected R013 result for {work.Length}-char body in mixed:\n{string.Join('\n', late)}");
        }
        // Verify code snippets in the `else` overflow help compile when substituted in place.
        // Operands of `|` must fit their type, so `a * b` beside it is refused (unlike in `max(a * b, c)` or as an argument).
        const string Inside = "raw module Inside\nexport fn f(a: i32, b: i32, c: i32) -> i32 { let t: i32 = ((a * b) | 1) + c else { return 0 } return t }\n";
        var before = Compile(Inside);
        Assert.True(before.All is [{ Code: "R001" } refused] && refused.Message.Help!.Contains("else", StringComparison.Ordinal), $"subexpression overflowing its type before `else` must report R001: {string.Join('\n', before.All)}");
        // Extract code snippets containing `(` or `*`, excluding bare keywords such as `else`.
        var offered = System.Text.RegularExpressions.Regex.Matches(before.All[0].Message.Help!, "`([^`]*[(*][^`]*)`").Select(m => m.Groups[1].Value).ToList();
        Assert.True(offered.Count >= 3 && offered.Any(w => w.StartsWith("let ", StringComparison.Ordinal)), $"help must list valid rewrites including a separate `let` binding: {before.All[0].Message.Help}");
        foreach (var way in offered) {
            // Insert a separate `let` with a returning `else` before the statement and substitute its name.
            var after = Compile(way.StartsWith("let ", StringComparison.Ordinal) && System.Text.RegularExpressions.Regex.Match(way, @"^let (\w+)") is { Success: true } named
                ? Inside.Replace("{ let t", $"{{ {way.Replace("{ ... }", "{ return 7 }", StringComparison.Ordinal)} let t", StringComparison.Ordinal).Replace("(a * b)", $"({named.Groups[1].Value})", StringComparison.Ordinal)
                : Inside.Replace("(a * b)", $"({way})", StringComparison.Ordinal));
            Assert.True(after.All is [], $"help suggests `{way}`, which fails to compile: {string.Join('\n', after.All)}");
        }
        Console.WriteLine("front/refused: a world composed, a sampled array, R013 and the help of R001 before `else` say what they should");
    }
}
