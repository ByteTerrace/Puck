# Calls with short numbers, on the Steam Deck

Measured on 2027-01-02 on a Steam Deck OLED (Zen 2, ISA 1). BASE is 4e50a47290. The prototype is b0c571c1ff of
`narrow-calls`. This goes on from [the measurements of 0.0.1](../deck-2027-01-02/README.md).

1. **Does it win the lost cycles back? A small part in wolf, nothing in millipede.** Wolf runs 1,051 instructions a tick
   less, of some 8,600 that the sweep had added. Its cycles lean the same way by 0.2 %, which 10 runs a side do not
   settle. Millipede runs the same instructions as before. All `holds` agree.
2. **8, 16 or 32? 8 loses the gain in wolf. Between 16 and 32 no difference can be told.** So 16 can stay.
3. **Did something get slower? Nothing that can be told**, so no function is named.

## 1. and 2. The numbers

User code of the whole process a tick, without what a run of one tick takes. 10 runs a side in turns, each round begun by
another side, after one round that was declared a warm-up. Least, median and greatest. The last column says in how many of
100 pairs a run of that side took fewer cycles than one of BASE: 50 is no difference, and about 77 or 23 is where chance
alone gets in 5 of 100 comparisons.

| wolf, 60,000 ticks | Cycles | Median | Instructions | Fewer cycles |
|---|---|---|---|---|
| BASE | 160,907, 161,318, 161,958 | | 454,507 | |
| prototype, 16 | 160,493, 160,993, 161,502 | -0.20 % | 453,456 | 75 |
| with 8 | 160,916, 161,390, 161,756 | +0.05 % | 454,501 | 47 |
| with 32 | 160,415, 160,915, 161,483 | -0.25 % | 453,465 | 76 |

| millipede, `coupling.replay` | Cycles | Median | Instructions | Fewer cycles |
|---|---|---|---|---|
| BASE | 802,903, 806,297, 810,987 | | 2,148,631 | |
| prototype, 16 | 805,604, 808,720, 810,697 | +0.30 % | 2,148,629 | 28 |
| with 8 | 805,370, 806,825, 812,357 | +0.07 % | 2,148,677 | 37 |
| with 32 | 803,317, 805,755, 811,926 | -0.07 % | 2,148,525 | 53 |

- Instructions repeat to within some ten a tick, so their differences are real. In millipede they are at most 0.005 %.
- For scale: 38e288afaf, from before the sweep, took 158,331 cycles and 445,881 instructions in wolf, and 801,682 and
  2,133,141 in millipede. Those are of an earlier round of the same day.
- With 16 against 8, wolf took fewer cycles in 77 of 100 pairs, with 32 against 8 in 80, and with 16 against 32 in 41.
- Jumps guessed wrong in millipede fall into two groups, about 310 and 436 a tick. BASE was in the lower one in 8 runs of
  10, 16 and 8 always in the higher one, 32 always in the lower one. The instructions are nearly the same, so where the
  code lies is the likely cause, and the limit is not shown to be. It may be all of the +0.30 %.

**The limit moves two rules.** `common` was there before the prototype, for functions whose usual way is short
(`Scouting`). The sides with 8 and 32 change that one too. In these two worlds both together move next to nothing but
`Vectors.magnitude`, so the two were not taken apart. Other worlds can differ.

## What is still lost, and why

Profiles of BASE and of the prototype with 16 and 32, of 9,000 to 12,000 samples of the ticks each:

| Function | BASE | 16 | 32 | |
|---|---|---|---|---|
| `Vectors.magnitude` in wolf | 1.0 % | gone | gone | It goes in now. This is what the change wins. |
| `Wolf.mixed` in wolf | 1.4 % | 1.4 % | 1.5 % | Nine instructions on 32 bits. Nothing in it is wide, so the rule does not ask about it. |
| `Vectors.lerp` of two `fixed64` in millipede | 1.5 % | 1.7 % | 1.6 % | `Convoy.spot` still calls it twice. |

`Convoy.spot` takes its points from `path: [fixed64x2; points]`, whose type gives no range. So `has_few_bits` cannot hold
for them, and no limit changes that. Only `t` is short there, in 0..=1. This is read from the code and not traced in the
compiler.

Two leads, neither tried:

1. `Wolf.mixed` is small enough to go in by its size alone, and before the sweep the same steps were inside `Wolf.luck`.
   Why it stays a call in the long tick of wolf is the larger question of the two for that world.
2. `lerp` with a short `t` and wide points: the product of 65 by 17 bits needs less than a full one. Written out, where
   the compiler knows `t`, it took 24 cycles in place of 37.

## How

Each side has a worktree of its own, and the compiler that `bootstrap/seed/puckc seed --make out/gen1` makes there. For 8
and 32 only line 50 of `src/compiler/passes/polishing.puck` was changed, and that was not committed. The process was pinned
to thread 2, with thread 3 idle, and read with `perf stat -e cycles:u,instructions:u,branch-misses:u`.

**The file indexer was not running**, and is still disabled since the round before. On power, 98 % idle before the start,
63 °C after the counts. Governor `powersave` with `balance_performance`, as before. No setting was changed.

Raw: [counts](raw/cycles.tsv), [the warm-up](raw/warm-up.tsv), [the commands](raw/cycles-calls.sh.txt),
[the sums](raw/sum.py.txt), and the profiles of wolf ([BASE](raw/profile-wolf-n-base.txt), [16](raw/profile-wolf-n-16.txt),
[32](raw/profile-wolf-n-32.txt)) and millipede ([BASE](raw/profile-millipede-n-base.txt),
[16](raw/profile-millipede-n-16.txt), [32](raw/profile-millipede-n-32.txt)).

## Not run

Other worlds, timings of checks, cases, states, whether the compiler makes itself, a profile of the side with 8, and BASE
with another limit. The time of a tick was not judged, only cycles.
