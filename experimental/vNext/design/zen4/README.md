# The Zen 4 core, and how the Steam Machine settles it

`Zen4.Core` ([Zen4.cs](../../bootstrap/Compiler/X64/Zen4.cs)) is the upper end's value of the price model's
[Core](../../bootstrap/Compiler/X64/Core.cs), beside the Deck's [Zen2.Core](../../bootstrap/Compiler/X64/Zen2.cs). Nothing prices with it
yet: the board, the plan and the code verb ask for Zen 2. It waits for the tier (desktop-2060-deposit) and `puckc ask ... --code --upper`.

## Where its numbers come from

- **Rows.** Each row is Zen 2's, whose numbers the Deck measured where it could, moved by what uops.info measured apart between the two
  cores (instructions.xml of 2026-03-29, the ZEN2 and ZEN4 measurements of each form, AMD's documented ports where the measurement has
  none). Where both cores measure alike the row is Zen 2's. A row's comment names what moved it.
- **Widths and buffers** from Agner Fog's microarchitecture manual (§22–24): six a cycle, a reorder buffer of 320, 224 integer registers
  (so 44 more renames than Zen 2's 108), three loads and two stores a cycle, two branch units, and fusion of add, or, and, sub and xor with
  a jump as well as cmp and test. The ALU queues are 4 of 24: Zen 3's 96 shared entries, a layout Zen 4 keeps.
- **Clock**: 4.8 GHz, the Steam Machine's highest.

The core has 17 units, so a pipeline now keeps 24 (`Pipeline.Units`); Zen 2's board is unchanged by it (prices/board).

## How far it is from the machine already

Each standard function that both `best.txt` and the board time, the model's usual cycles against the machine's own cycles for ours:

| | mean error | within 15% |
|---|---:|---:|
| Zen 2 against the Deck | 16.3% | 25 of 42 |
| Zen 4 against the Steam Machine | 12.6% | 27 of 42 |

A first look, not a verdict: the Steam Machine's column learned its cases by heart, so jumps cost it nothing, and the board charges each
guessed jump 30% of a wrong guess. Behind on both machines are the divisions (`Wholes.align_down`, `floor_divide`, `floor_modulo`), whose
usual quotients are narrower than the machines' cases, and `Zorder.next2` and `cell2`.

## What the Steam Machine settled

[zen4.txt](zen4.txt) is `probe.py` on the Steam Machine (core 2, 20 quiet rounds a row); [jumps.txt](jumps.txt) is `jumps.py`.

| field | was | now | measured |
|---|---|---|---|
| `Divide` | 10 + bits / 8, holding 3 less | 9 + bits / 8, holding 5 less | r64: 9 for a 1-bit quotient, 12 for 32, 15 for 62, 17 for 64 from rdx:rax; r32: 12 for 31. One starts every 7 (rdx zero, up to 32 bits) to 12 (128/64) cycles, r32 every 6 |
| `Forward` | split 24, plain 8, vector 9; a covering store with the same address registers forwards for nothing 8 back | split 19, plain 9, vector 9; a mov reload for nothing 13 back, a folded one 6 cycles at every distance | 19.0, 8.8, and 16 for movq in, vector store and load, movq out; a reload chain (`x86/reloads`): mov free 12 stores or 66 instructions back, `and [m]` 7 a copy (8 at none), `mul [m]` 9 |
| `Load.Vector` | 8 | 6 | a vector load and movq out take 9 |
| `Miss` (penalty) | 21 | 19 | 18.5 to 18.8 a wrong guess in all |
| `Miss` (share guessed wrong) | 30% | 30% | fresh cases guess wrong as often as on the Deck, probe by probe (`udivu` 0.30 against 0.28, `gcd` 0.99 against 0.96) |
| rows | movq out 4, ptest 6, pextrq 5, sha256msg2 5 | 3, 5, 4, 4 | movq in and out 7, with ptest and cmovz 10, pinsrq and pextrq 8, sha256msg2 4.13 |

`Miss.Again` is still Agner's: no probe separates it from the penalty. The chains fix the sum of movq in and out (7), not the split;
the two µops in take the 4.

The first run of `probe.py` read the divider at 5 to 7 cycles: its `xor eax,eax` cut the chain from one case to the next, so cases
overlapped. A plant found it (an imul in the divider's place read 0.57, not 3); every chain now enters through rax.

## Open

- **A whole product beside adds: settled, one case left.** `mulx` or `mul` starts every cycle alone, but every 1.7 cycles beside one add
  that nothing waits for and every 2 beside three; `imul` (the low half) keeps every cycle beside three. The ALUs it meets say why:
  beside k cmovs (ALU0 and ALU3) a group takes (k + 2) / 2 cycles from k = 2 to 6 and 2 at k = 1, beside one shl (ALU1 and ALU2) 1.08. So
  the high half holds ALU0 or ALU3 two cycles, where on Zen 2 it takes any ALU one; `Core.High` says so for each core, and the law
  `x86/products` holds Zen 4 to the machine within 0.3 cycles (mulx alone, beside three adds, two cmovs or two shl; mul beside three adds;
  imul beside three adds). Zen 4 with Zen 2's rule fails it in three cases. Beside a single add the model gives 1.38 and the machine 1.72:
  which queue the add joins decides that, and the model's least-loaded choice is not the core's. The law prints it and does not judge it.
  The 256-bit multiply shows the cost: [wide.txt](wide.txt) holds 14 cycles a pass from one chain to eight, where the Deck falls from
  13.7 to 11.1.
- **How far the model is.** The table above that compares the model with the machine predates these numbers.
- **Zen 2 dispatches 5 a cycle, or 6.** On their probes' cases the model prices `Rotations.turn` and three of the `Places` functions 12%
  to 13% over the Deck, which timed them at 23d3ca67b2, and both joins under it. The table is of the tree at ed66fe7c04; `vary` prices it,
  one part of the core changed at a time (`dotnet run --project design/zen4/vary -c Release -- . [best.txt]`, 40 s):

  | Zen 2 | turn | point_out | point_in | inverse | `Rotations.join` | `Places.join` | all 81: mean, within 15% |
  |---|---:|---:|---:|---:|---:|---:|---:|
  | the Deck, cycles | 75.0 | 76.3 | 78.9 | 79.7 | 88.9 | 162 | |
  | as it is | +12% | +13% | +13% | +13% | −7% | −7% | 10.77%, 64 |
  | dispatches 6 | 0% | +3% | +2% | +2% | −9% | −12% | 9.95%, 64 |
  | the high half takes no ALU | +9% | +8% | +8% | +8% | −14% | −10% | 10.25%, 66 |
  | a constant takes no ALU | +11% | +11% | +11% | +11% | −10% | −6% | 10.74%, 64 |
  | dispatches 6, products hold 2 | +23% | +25% | +22% | +22% | +7% | +10% | 11.49%, 59 |

  Six a cycle is the one change that brings the four home, and it takes the joins further off, so nothing is changed yet. The Deck's probe
  P1 decides `Core.Dispatch`: groups of independent adds and eliminated movs, 4 and 2, 4 and 1, 0 and 6, 3 and 3. At 5 a cycle a group of
  six takes 1.2 cycles, at 6 it takes 1.
- **The model overlaps the two calls of `Places.join`, and the Deck hardly does.** The Deck timed all three on the same code at each step of
  the allocator (branch deck-clock, a14aa5b5df, `design/clock/kword/time-*.txt`). At the last, 67e00abe1f, `Rotations.turn` takes 74.0
  cycles, `Rotations.join` 85.9 and `Places.join` 158.7, 1.2 less than the two together; over the seven steps it is from 5.1 less to 0.7
  more. The model at ed66fe7c04 gives 83.8, 82.4 and 151.2 (`vary`), 15 less than the two together. So `Places.join` is priced under
  because its calls run into each other, not because its parts are cheap, and that overlap is what is open: what keeps the Deck from
  starting the second call's work while the first's is still under way. The table's 88.9 for `Rotations.join` is of older code.

## The 256-bit harness (the Deck's `wide.py` and `sign.py`), on the Steam Machine

Both checks hold, and a planted `sub` for `sbb` (wide) and `add` for `adc` (sign) fails them. Cycles a pass, each chain:

```text
                         1 chain   2 chains (each)   4 (each)   8 (each)      the Deck: 1, 2, 4, 8
add, in registers           3.97       2.30            1.51       1.50          4.00 2.33 1.76 1.81
sub, in registers           3.97       2.30            1.51       1.50          4.00 2.33 1.76 1.83
compare, in registers       5.01       2.50            1.34       1.28          5.00 2.85 1.80 1.62
add, limbs in memory        3.99       2.85            2.83       2.81          4.05 3.50 3.50 3.50
mul128 (128x128->256)       9.79       6.46            6.95       6.96          8.77 5.06 4.66 4.16
mul256 (low 256, ADX)      13.49      13.98           13.99      14.00         13.71 11.12 11.46 11.92
vpmadd52luq/huq (zmm)       4.00       2.00            1.00       1.00          (none)
```

[sign.txt](sign.txt), the sign of a degree-4 polynomial (the Deck's in brackets):

```text
                 chained          independent
exact            33.50 (33.42)    20.22 (21.29)
filter, shrd     36.61 (46.02)    25.02 (34.69)
whole limbs      28.98 (29.30)    15.61 (16.02)
```

Additions gain more from chains here than on the Deck (1.5 a chain against 1.8): six wide dispatch and three loads a cycle. Multiplies
gain less, for the reason under Open. IFMA starts one zmm a cycle (eight 52-bit products) at 4 cycles' latency, so four chains fill it.

## The probes, on the Steam Machine

[probe.py](probe.py) runs on the Deck's clock (branch deck-clock, `experimental/vNext/design/clock`; python3, `as`, `objcopy`, `nm`, and
`rdpmc` from user mode as the Deck has them). Each line gives the model's figure beside the machine's.

```text
git fetch origin deck-clock pair-desktop-4070
git worktree add --detach ../clock origin/deck-clock
git show origin/pair-desktop-4070:experimental/vNext/design/zen4/probe.py > ../clock/experimental/vNext/design/clock/zen4.py
cd ../clock/experimental/vNext/design/clock
python3 zen4.py | tee zen4.txt
python3 jumps.py | tee jumps-zen4.txt
```

`zen4.py` times the widths (flood), the rows that moved, loads and stores, the divider by quotient bits, and a wrong guess (the same
sixteen jumps over learned and over fresh data). `jumps.py` gives each of the Deck's probes its share of jumps guessed wrong over fresh
cases, which sets the share; it writes `jumps.json` over the Deck's in that worktree, which is never to be committed. Send back
`zen4.txt` and `jumps-zen4.txt`.
