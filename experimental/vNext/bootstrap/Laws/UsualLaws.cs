using Puck.Compiler;

namespace Puck.Laws;

// `usual` blocks (spec/lang.md, "Documentation"): each block is priced alone, from the cases it keeps, with the numbers written in its call compiled in
// and its drawn values passed. Three faults are planted once each, and the law must notice every one.
public static class UsualLaws {
    // `apart` divides by `to`, unless `to` is a number written in the call that the compiler turns into a mask. `near` has a question whose share the cases set, and a loop in one arm, so that it stays a jump.
    const string Text = """
        module U

        fn apart(x: u64, to: u64 in 1..) -> u64 { return x - x % to }

        usual written(x: u64 in 0..1048576) { apart(x = x, to = 64) }

        usual drawn(x: u64 in 0..1048576, to: u64 in 64..=64) { apart(x = x, to = to) }

        fn near(x: u64) -> u64 {
          if x < 30 { return wrap(x * 3) }
          var s: u64 = 0
          for i in 0..8 { s = wrap(s * x + u64(i)) }
          return s
        }

        // Four draws in ten are returned from, and the cases kept lie below 60: the question holds in half of them.
        usual(x: u64 in 0..100) {
          x < 60
          near(x = x)
        }
        """;

    static Dictionary<string, Usuals.Priced> Priced() {
        var made = new Session().Compile([new Source("U.puck", Text)], true);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics));
        return Usuals.Price(made.Modules, made.Modules["U"], Compiler.X64.Zen2.Core, Compiler.X64.Tier.Low).ToDictionary(p => p.Name is null ? p.Function : $"{p.Function} {p.Name}");
    }

    static string Wrong() {
        var all = Priced();
        var (written, drawn, near) = (all["apart written"], all["apart drawn"], all["near"]);
        // A drawn value is passed, so `apart drawn` divides. One range that leaves a single value does not make it written.
        if (drawn.Usual < 3 * written.Usual) return $"a drawn `to` was compiled in: {drawn.Usual} ps against {written.Usual} ps for the written one";
        if (near.Refused is { } why) return $"the block of `near` was refused: {why}";
        if (Math.Abs(near.Redraws - 0.4) > 0.05) return $"four draws in ten are returned from, and {near.Redraws:P0} were said";
        // Lowering may ask the question twice, once the other way round: each answer holds in half.
        if (near.Jumps.Count == 0 || near.Jumps.Any(holds => Math.Abs(holds - 0.5) > 0.05)) return $"the question of `near` holds in half of the cases kept, and {string.Join(", ", near.Jumps)} was said";
        return "";
    }

    public static void Usual() {
        Assert.Equal("", Wrong(), "usual blocks");
        foreach (var plant in new[] { Plants.DrawnAsWritten, Plants.RedrawAsCase, Plants.Blended }) {
            Plants.Now = plant;
            try {
                Assert.True(Wrong() != "", $"the law did not notice the planted fault: {plant}");
            } finally {
                Plants.Now = null;
            }
        }
        Console.WriteLine($"front/usual: 3 blocks priced alone, and the 3 planted faults noticed");
    }
}
