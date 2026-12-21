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

## Estimates the Steam Machine must settle

| field | now | from |
|---|---|---|
| `Miss` (again, penalty) | 18, 21 | the Deck's 20, 23 less Agner's 2 (§3.13: 15–18 on Zen 4, about 18 on Zen 1–3) |
| `Miss` (share guessed wrong) | 30% | the Deck's |
| `Divide` | 10 + bits / 8, holding 3 less | uops.info's ranges (9–19 for 64 bits, 9–14 for 32) |
| `Forward` | split 24, plain 8, vector 9 | Agner §24.17; split as the Deck's 20 with Agner's 4 more |
| `Load.Vector` | 8 | uops.info, a cycle more than Zen 2's |

## The probes, on the Steam Machine

[probe.py](probe.py) runs on the Deck's clock (branch deck-clock, `experimental/vNext/design/clock`; python3, `as`, `objcopy`, `nm`, and
`rdpmc` from user mode as the Deck has them). Each line gives the model's figure beside the machine's.

```text
git fetch origin deck-clock desktop-2060-zen4
git worktree add --detach ../clock origin/deck-clock
git show origin/desktop-2060-zen4:experimental/vNext/design/zen4/probe.py > ../clock/experimental/vNext/design/clock/zen4.py
cd ../clock/experimental/vNext/design/clock
python3 zen4.py | tee zen4.txt
python3 jumps.py | tee jumps-zen4.txt
```

`zen4.py` times the widths (flood), the rows that moved, loads and stores, the divider by quotient bits, and a wrong guess (the same
sixteen jumps over learned and over fresh data). `jumps.py` gives each of the Deck's probes its share of jumps guessed wrong over fresh
cases, which sets the share; it writes `jumps.json` over the Deck's in that worktree, which is never to be committed. Send back
`zen4.txt` and `jumps-zen4.txt`.
