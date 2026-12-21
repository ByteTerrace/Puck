using Puck.Compiler;

namespace Puck.Laws;

// `usual` blocks (spec/lang.md, "Documentation"): each block is priced alone, from the cases it keeps, with the numbers written in its call compiled in
// and its drawn values passed, and a loop's turns counted by the cases. Three faults are planted once each, and the law must notice every one.
public static class UsualLaws {
    // `apart` divides by `to`, unless `to` is a number written in the call that the compiler turns into a mask. `near` has a question whose share the cases set, and a loop in one arm, so that it stays a jump.
    const string Text = """
        module U
        import Sorts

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

        // A loop over a view, which the cases turn once or sixteen times, and divisions after it: the loop's exit is a question with a share
        // of its own, and the walk must still leave the loop for the divisions.
        fn total(v: [u64]) -> u64 {
          var s: u64 = 0
          for i in 0..length(v) { s = wrap(s * 3 + v[i]) }
          let a = s / (s % 11 + 3)
          let b = a / (a % 13 + 5)
          let c = b / (b % 17 + 7)
          let d = c / (c % 19 + 9)
          let e = d / (d % 23 + 11)
          let f = e / (e % 29 + 13)
          return f / (f % 31 + 15)
        }

        usual one(x: u64) {
          let v = stack([u64; 16])
          v[0] = x
          total(v = v[0..1])
        }

        usual sixteen(x: u64) {
          let v = stack([u64; 16])
          for i in 0..16 { v[i] = wrap(x + u64(i)) }
          total(v = v)
        }

        // Sorts.by_key on 25 keys already in order, one past its rank sort's few: its insertion sort leaves by its `return` in every case, and
        // its rank and radix sorts are never reached.
        fn sorted(keys: &[u64], ids: &[u32], room: &[u64], room_ids: &[u32]) -> bool {
          return Sorts.by_key(keys = keys, ids = ids, room = room, room_ids = room_ids)
        }

        usual(x: u64 in 0..1000) {
          let keys = stack([u64; 25])
          for i in 0..25 { keys[i] = wrap(x + u64(i)) }
          sorted(keys = keys, ids = stack([u32; 25]), room = stack([u64; 25]), room_ids = stack([u32; 25]))
        }
        """;

    static Dictionary<string, Usuals.Priced> Priced() {
        var made = new Session().Compile([new Source("U.puck", Text), Files.Read(Paths.Root, Path.Combine(Paths.Root, "src", "std", "sorts.puck"))], true);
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
        // The cases count the turns; the share of the loop's exit must not keep the walk inside it, or the divisions after it go unpriced.
        var (one, sixteen) = (all["total one"], all["total sixteen"]);
        if (sixteen.Usual <= one.Usual) return $"sixteen turns of `total` cost {sixteen.Usual} ps, no more than {one.Usual} ps for one";
        // Loops that the cases never reach do not turn to the limit of their views' length.
        if (all["sorted"].Usual > 100_000_000) return $"Sorts.by_key on 25 keys in order cost {all["sorted"].Usual} ps";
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
        Console.WriteLine($"front/usual: 6 blocks priced alone, and the 3 planted faults noticed");
    }
}
