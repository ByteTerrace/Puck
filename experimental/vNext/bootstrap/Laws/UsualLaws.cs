using Puck.Compiler;

namespace Puck.Laws;

// Verifies `workload` block timing (spec/lang.md, "Documentation"): constant call arguments are inlined,
// drawn parameters stay dynamic, and loop iterations follow sampled cases. Each of 8 injected faults must fail.
public static class UsualLaws {
    // `apart` divides by `to` unless a constant `to` folds to a mask. `near` pairs a sampled branch condition with a loop so it stays a jump.
    const string Text = """
        module U
        import Sorts

        fn apart(x: u64, to: u64 in 1..) -> u64 { return x - x % to }

        workload written(x: u64 in 0..1048576) { apart(x = x, to = 64) }

        workload drawn(x: u64 in 0..1048576, to: u64 in 64..=64) { apart(x = x, to = to) }

        fn near(x: u64) -> u64 {
          if x < 30 { return wrap(x * 3) }
          var s: u64 = 0
          for i in 0..8 { s = wrap(s * x + u64(i)) }
          return s
        }

        // Four draws in ten are returned from, and the cases kept lie below 60: the question holds in half of them.
        workload(x: u64 in 0..100) {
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

        workload one(x: u64) {
          let v = stack([u64; 16])
          v[0] = x
          total(v = v[0..1])
        }

        workload sixteen(x: u64) {
          let v = stack([u64; 16])
          for i in 0..16 { v[i] = wrap(x + u64(i)) }
          total(v = v)
        }

        // Sorts.sort_by_key on 25 keys already in order, one past its rank sort's few: its insertion sort leaves by its `return` in every case, and
        // its rank and radix sorts are never reached.
        fn sorted(keys: &[u64], ids: &[u32], room: &[u64], room_ids: &[u32]) -> bool {
          return Sorts.sort_by_key(keys = keys, ids = ids, room = room, room_ids = room_ids)
        }

        workload(x: u64 in 0..1000) {
          let keys = stack([u64; 25])
          for i in 0..25 { keys[i] = wrap(x + u64(i)) }
          sorted(keys = keys, ids = stack([u32; 25]), room = stack([u64; 25]), room_ids = stack([u32; 25]))
        }

        // `pick` is true in fifteen of its sixteen calls, so its usual way returns true. Its last call in `choose` is true once in a thousand cases:
        // the divisions after it are seldom taken, as the caller's own share says, whatever the usual way of `pick` gives.
        fn pick(x: u64, out: &[u64; 1]) -> bool {
          if x == 0 { return false }
          out[0] = wrap(out[0] * 3 + x)
          return true
        }

        fn choose(y: u64, z: u64) -> u64 {
          var s: u64 = 0
          let kept = stack([u64; 1])
          for i in 0..15 { if pick(x = u64(i) + 1, out = kept) { s = wrap(s + 1) } }
          if pick(x = z, out = kept) {
            for i in 0..12 { s = wrap(s + y / (s % 7 + 3)) }
          }
          return wrap(s + kept[0])
        }

        workload seldom(y: u64 in 0..1000) { choose(y = y, z = y / 999) }

        workload always(y: u64 in 0..1000) { choose(y = y, z = y / 999 + 1) }

        // Twelve divisions taken in 45 and in 55 of a hundred cases: the two cost a tenth of the divisions apart, not half of them, when the share passes
        // one half and the dear way becomes the usual one.
        fn split(x: u64, dear: bool) -> u64 {
          if dear {
            var s = x
            for i in 0..12 { s = wrap(s + x / (s % 7 + 3)) }
            return s
          }
          return wrap(x + 1)
        }

        workload under(x: u64 in 0..1000) { split(x = x, dear = x < 450) }

        workload over(x: u64 in 0..1000) { split(x = x, dear = x < 550) }

        workload cheap(x: u64 in 0..1000) { split(x = x, dear = x < 1) }

        workload dear(x: u64 in 0..1000) { split(x = x, dear = x < 999) }

        // Half the cases leave at the first test and a quarter at the second; the last quarter takes the divisions. What the first way saves is
        // not saved again by the second, which those runs never meet.
        fn exits(x: u64) -> u64 {
          if x % 2 == 0 { return x }
          if x % 4 == 1 { return wrap(x + 1) }
          var s = x
          for i in 0..12 { s = wrap(s + x / (s % 7 + 3)) }
          return s
        }

        workload(x: u64 in 0..1000) { exits(x = x) }

        // Sixteen turns, each with a jump that the cases take in half of them: guessed wrong eight times a call, whichever way the walk sends it.
        fn flips(x: u64, mask: u64) -> u64 {
          let kept = stack([u64; 1])
          var s = x
          for i in 0..16 {
            s = wrap(s * 6364136223846793005 + 1442695040888963407)
            if (s >> 40) & mask != 0 { kept[0] = wrap(kept[0] + s) }
          }
          return wrap(s + kept[0])
        }

        workload coin(x: u64 in 0..1000, mask: u64 in 1..=1) { flips(x = x, mask = mask) }

        workload never(x: u64 in 0..1000, mask: u64 in 0..=0) { flips(x = x, mask = mask) }
        """;

    static Dictionary<string, Usuals.Priced> Priced() {
        var made = new Session().Compile([new Source("U.puck", Text), Files.Read(Paths.Root, Path.Combine(Paths.Root, "src", "std", "sorts.puck"))], true);
        Assert.True(made.Succeeded, string.Join('\n', made.Diagnostics));
        return Usuals.Price(made.Modules, made.Modules["U"], Compiler.X64.Zen2.Core, Compiler.X64.Tier.Low).ToDictionary(p => p.Name is null ? p.Function : $"{p.Function} {p.Name}");
    }

    /// <summary>The blocks with every call kept out of line, so that `pick` is walked as a call of its own.</summary>
    static Dictionary<string, Usuals.Priced> Apart() {
        var made = new Session().Compile([new Source("U.puck", Text), Files.Read(Paths.Root, Path.Combine(Paths.Root, "src", "std", "sorts.puck"))], true);
        return Usuals.Price(made.Modules, made.Modules["U"], Compiler.X64.Zen2.Core, Compiler.X64.Tier.Low, woven: false).ToDictionary(p => p.Name is null ? p.Function : $"{p.Function} {p.Name}");
    }

    static string Wrong() {
        var all = Priced();
        var (written, drawn, near) = (all["apart written"], all["apart drawn"], all["near"]);
        // Drawn parameters remain dynamic even for a single-value range, so `apart drawn` must still divide.
        if (drawn.Usual < 3 * written.Usual) return $"a drawn `to` was compiled in: {drawn.Usual} ps against {written.Usual} ps for the written one";
        if (near.Refused is { } why) return $"the block of `near` was refused: {why}";
        if (Math.Abs(near.Redraws - 0.4) > 0.05) return $"four draws in ten are returned from, and {near.Redraws:P0} were said";
        // Lowering may invert and emit the branch condition twice; each branch must still hold in half of kept cases.
        if (near.Jumps.Count == 0 || near.Jumps.Any(holds => Math.Abs(holds - 0.5) > 0.05)) return $"the question of `near` holds in half of the cases kept, and {string.Join(", ", near.Jumps)} was said";
        // Loop exit probabilities must not trap the walk inside the loop and skip estimating the trailing divisions.
        var (one, sixteen) = (all["total one"], all["total sixteen"]);
        if (sixteen.Usual <= one.Usual) return $"sixteen turns of `total` cost {sixteen.Usual} ps, no more than {one.Usual} ps for one";
        // Unreached loops must not be estimated using their view-length upper bound.
        if (all["sorted"].Usual > 100_000_000) return $"Sorts.sort_by_key on 25 keys in order cost {all["sorted"].Usual} ps";
        // A jump on what a walked call returned goes by the caller's share.
        var apart = Apart();
        var (seldom, always) = (apart["choose seldom"], apart["choose always"]);
        if (seldom.Usual * 3 > always.Usual * 2) return $"divisions taken once in a thousand cases cost `choose` {seldom.Usual} ps, against {always.Usual} ps when they are always taken";
        // The estimate is the mean over the ways: it moves with the share, and does not jump where the usual way changes.
        var (under, over, cheap, dear) = (all["split under"].Usual, all["split over"].Usual, all["split cheap"].Usual, all["split dear"].Usual);
        // A quarter of the divisions, near enough.
        var exits = all["exits"].Usual;
        if (exits < 0.15 * dear || exits > 0.4 * dear) return $"`exits` costs {exits} ps, with the divisions in a quarter of its cases; `split` with them always costs {dear} ps";
        // Eight wrong guesses of a call, on either way that the walk sends the jump, each at the core's Penalty from when the jump is judged; less
        // what dispatch, run ahead of the chain, hides of it (153 of 184 cycles).
        var core = Compiler.X64.Zen2.Core;
        double Cycles(string block) => all[block].Usual * core.Gigahertz / 1000;
        var flipped = Cycles("flips coin") - Cycles("flips never");
        if (flipped < 0.8 * 8 * core.Miss.Penalty) return $"eight wrong guesses cost `flips` {flipped:0} cycles, against {8 * core.Miss.Penalty} at the Penalty";
        if (dear <= cheap || (double)over - under > 0.3 * (dear - cheap)) return $"`split` costs {under} ps with the divisions in 45 cases of a hundred and {over} ps with them in 55, and {cheap} to {dear} ps from none to all";
        return "";
    }

    public static void Usual() {
        Assert.Equal("", Wrong(), "usual blocks");
        foreach (var plant in new[] { Plants.DrawnAsWritten, Plants.RedrawAsCase, Plants.Blended, Plants.WalkedKnown, Plants.Clamped, Plants.EveryJumpMet, Plants.MissedUsualOnly, Plants.ExpectedFromDispatch }) {
            Plants.Now = plant;
            try {
                Assert.True(Wrong() != "", $"test did not catch injected fault: {plant}");
            } finally {
                Plants.Now = null;
            }
        }
        Console.WriteLine($"front/usual: 15 blocks estimated independently; 8 injected faults caught");
    }
}
