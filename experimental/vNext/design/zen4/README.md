# Zen 4 and timing model gaps

**This page ends when** the Zen 4 single-`add` queue placement gap and the Zen 2 `Transforms.compose` overlap gap are closed or accepted in `bootstrap/Laws/ModelLaws.cs`, and upper-target (Zen 4) timing baselines and call records are either added or dropped.

## Open

1. **Zen 4 `mulx`/`mul` beside a single `add`.** `x86/products` in `bootstrap/Laws/ModelLaws.cs` matches Steam Machine measurements within 0.3 cycles except for `mulx + 1 add` (model 1.38 cycles vs Steam Machine 1.72 cycles in [`zen4.txt`](zen4.txt), produced by [`probe.py`](probe.py)), because the model's least-loaded ALU queue choice differs from Zen 4's. `ModelLaws.cs` also notes a minor `mulx` reload 9-cycle split, and `Zen4.Core.Miss.Again = 18` remains from Agner Fog because no probe separates it from `Penalty = 19`.
2. **Zen 2 `Transforms.compose` call overlap.** On Steam Deck, `Transforms.compose` overlaps `Rotations.compose` and `Rotations.rotate_vector` by 1.2 cycles (158.7 vs 74.0 + 85.9 at `67e00abe1f`), while the model overlaps them by about 15 cycles (151.2 vs 83.8 + 82.4 at `ed66fe7c04`). What stops Zen 2 from overlapping the two calls is open; probes P2 and P3 in [`../allocator/README.md`](../allocator/README.md) investigate it.
3. **Zen 4 timing baseline and per-feature-class call records.** `spec/prices.txt` (`puckc prices`) still tracks Zen 2 only, and `bootstrap/Compiler/Products/CallRecords.cs` still requires a single feature target (`Zen 2: sha, no avx512`). Adding a Zen 4 column to `spec/prices.txt` and separate call records per feature class is open. The images for it are made ([plan](../../spec/plan.md#pieces-of-a-function)).

## Tools and data

- [`probe.py`](probe.py) and [`zen4.txt`](zen4.txt) back `ModelLaws.cs` and `bootstrap/Compiler/X64/Zen4.cs`.
- [`pipes.py`](pipes.py) and [`pipes.txt`](pipes.txt) say which vector instructions share pipes on the Steam Machine. `Zen4.cs` follows them.
- [`divide.py`](divide.py), [`divide.txt`](divide.txt), [`invariant.py`](invariant.py), and [`invariant-zen4.txt`](invariant-zen4.txt) back [`../divisors.md`](../divisors.md).
- [`evex/`](evex/Program.cs) measures each EVEX form that the assembler writes, in cycles. On this PC (7800X3D), twice alike to 0.03:

  | Form | A chain, through any input | Apart | Third input in memory, apart |
  |---|---|---|---|
  | `vpternlogd`, `vpternlogq`, 128 and 256 bits | 1 | 0.25 | 0.5 |
  | the same, 512 bits | 1 | 0.5 | 1 |
  | load of 512 bits (256 bits) | 7 (6) | 1 (0.5) | |
  | store of 512 bits (256 bits) | | 2 (1) | |
  | move of 512 bits between registers | 0 | 0.16 | |

  The model lets two stores of 256 bits go each cycle, and this measures one.
- [`vary/`](vary/) compares Zen 2 model variations against `spec/best.txt`. It currently needs `Core.Operations` initialized in `With()` after commit `a55eb787d0`.
