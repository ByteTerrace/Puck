# Reef (and Tide)

## The Idea

You steer a glowing skiff with one stick across a current-swept reef of drifting sparks, tethered comet chains, anchored lanterns, and prowling drifters—with zero text. Sweeping past wild sparks latches them onto an elastic spring chain behind you so you can herd them onto lanterns until a lantern blooms in a golden shockwave, or whip your tail fast through drifters to shatter them into fresh sparks before they snap your tether. A peer world (`Tide`, 30 Hz) drives the swirling current over a typed port into `Reef` (60 Hz), keeping 32 KiB of deterministic fixed-point state while two GPU passes draw ripples, flow, and additive sprites under 1 ms.

## State & Budget

Per `spec/layout.md` §2–3, `Reef` holds **29,648 B**: `cells` (12,288 B), `next_ripple` (4,096 B), `sparks` (`pool<Spark, 256>`, 11,296 B), `drifters` (`pool<Drifter, 32>`, 1,416 B), `lanterns` (`pool<Lantern, 16>`, 456 B), and scalars/`stream`/`census` (96 B). With `_world` and 64-byte alignment, the arena is **32 KiB** (8 × 4 KiB XXH3-128 blocks), fitting Steam Deck's 32 KiB L1D; `Tide` uses 48 B in one 4 KiB arena. Estimated Deck cost: **~45–80 µs/tick** (cap 200 µs), **~0.4 ms/frame** (cap 1 ms).

## What Each Part Stresses

| Part | Compiler | Language | Engine |
|---|---|---|---|
| `Tide`→`Reef` port & `Census` export | Multi-world interfaces | Typed struct `export`/`port`, mixed rates | Sampled ports, `LAY09` handle ban |
| 32×32 `cells`/`next_ripple` & `cell_index` | Nested loops, `floor`/`clamp` proofs | Arrays in `tick`, `&Cell` in `sim` | In-place arena writes, 8-block hash |
| `sparks` tether (`tail_head`, `Spark.link`) | `while bound`, null checks, `continue`/`break` | Pool handles, `if let` borrows | Lowest-slot alloc, no free list |
| `lanterns` bloom & stale `Spark.home` | Nested walks, enum `match`, gen checks | `remove`/`insert` in walks | Retire-on-wrap, stale→`wild` |
| `drifters` whip/cut & `rng: stream` | `sqrt` lowering, PCG32, `sat`/`wrap` | Exact fixed `sqrt`, `stream` | Seeded streams, bit-exact replay |
| `Types` (`qsin`, `enum`, `set`, `struct`) | Cross-module `const` table, enum/set | Shared lineage-ready types | Content interfaces, `sim_plan` |
| `water` & `sprites` passes, instancing | SPIR-V inlining, VS `match`, SSBO layout | Multi-pass `load`/`blend`, `read`, varyings | `color→color` barrier, gen-checked lerp |

## What the Language Lacks (in Build Order)

1. **Arrays in `tick` & `&T` in `sim`** (`world.puck` lines 48–49, 62, 76–77, 85, 92, 124, 143): `Lowering.Simulation` addresses `self` in place instead of eagerly loading state into SSA. `&T` points into `self`, cannot escape, and cannot alias another `&T` parameter in the same call.
2. **Exact `sqrt` on `fixed`** (line 57): requires operand proved `>= 0` (range diagnostic otherwise); returns unique nearest `raw` to `sqrt(raw(x) * 2^16)` via 128-bit `r = isqrt(N)`, rounded up iff `N > r * (r + 1)` (never a tie).
3. **`stream` & `next(rng)`** (lines 21, 41, 69–70, 125, 132, 145, 170, 179–180): 16-byte PCG32-XSH-RR seeded once per `spec/arithmetic.md` §4; `next(rng)` advances in place returning `u32`; `tick`-only; refused inside arrays/pools (`LAY14`).
4. **`pool<T, N>` & `handle<pool>`** (lines 36, 42, 45–47, 95, 97, 131): layout per `spec/layout.md` §3; `null` is `(0, 0)`; handles are pool-qualified and rejected on ports/exports (`LAY09`).
5. **Pool operations (`insert`, `if let`, `remove`, `for h in pool`)** (lines 68–70, 86–87, 99, 110, 113, 117–119, 123, 125, 128, 132, 139, 141, 143–145, 148, 150–151, 165, 177–180):
   - `insert(pool, val)` requires `if let h = insert(...) { ... } else { ... }`: allocates lowest clear bit with `generation != 0xFFFFFFFF`, increments generation, runs `then` with non-null `h`; when full (all slots live or retired), leaves pool unchanged and runs `else`.
   - `if let s = pool[h]` checks `h != null`, bit set, and matching generation, binding `s: &T` in `then`; `insert`/`remove` on that pool is forbidden while `s` is live.
   - `remove(pool, h)` clears the occupancy bit and zeroes slot bytes (keeping generation; retires at `0xFFFFFFFF`); null or stale `h` is a no-op.
   - `for h in pool` has static bound `N`, snapshots the `W`-word occupancy mask at entry, and walks live slots ascending via `tzcnt`. Inserts during the walk are skipped; `remove` clears the index from every enclosing walk's snapshot mask, so removed or reused slots are never visited.
6. **Typed struct `export`/`port`** (lines 229, 233, 235): extends `lang.md` §3 beyond `Stick` to any handle-free `state` struct across rates (`spec/plan.md` §2–3).
7. **Multiple passes, `load`, `blend = add`** (lines 187, 202): lifts `N003`, emits `color→color` barrier (`spec/frame.md` §4.1), adds blend state to `PUCKFRM` and `gpu.puck`.
8. **Pass `read` buffers (`shown` arrays/pools)** (lines 189, 204, 208, 214, 219): packs into std430 buffers (`fixed`/`fixed32`→`f32`, enums/sets→`u32`, handles omitted per `LAY09`). Pool slots include `live: u32`; slots live in both present halves with equal generation interpolate by `alpha`, while new or replaced slots snap to `current`. Shaders check `live != 0` via `if let`.
9. **Instancing & varyings** (lines 205, 226): surfaces `PUCKFRM` §4 `instances` and `spec/pir.md` §5 `@instance_index` and `@location(n)`.

## Truths a Test Can Hold It To

Over 10,000 ticks of recorded input:
1. **Bounds:** all positions and `cells[i].ripple` stay in `[-1, 1]`; spark energy stays in `[0, 2]`.
2. **Tether integrity:** walking `tail_head` via `Spark.link` is acyclic, ends in `tail_len` steps, visits only live `tethered` sparks, and equals `census.tethered`.
3. **Lantern accounting:** every `orbiting` spark has a live `home` handle (bloomed lanterns' sparks revert to `wild` that tick), and `sum(l.charge) == census.orbiting`.
4. **Census exactness:** `wild + tethered + orbiting == popcount(sparks.occupancy)`, `drifters == popcount(drifters.occupancy)`, `lit_lanterns == count(charge >= 4)`.
5. **Rest stability:** with neutral stick and zero tide flow, `sum |cells[i].ripple|` and skiff speed decay monotonically to exact `0`.
6. **Liveness:** 8 lanterns stay live, sparks never die out, and full pools never corrupt handles or counts.

## Slowest Part & Expected Compiler Failures

**Slowest:** the 30×30 stencil (`world.puck` lines 72–80, 900 iterations) plus tether×drifter checks, since `puckc` lacks address CSE, LICM, and auto-vectorization (`clamp` ~1.7×, item loops ~2× clang in `Compiler/README.md`). L1D residency keeps ticks ~45–80 µs on Deck.

**Expected compiler failures:**
- `Lowering.Simulation` eager SSA load-all on ~30 KiB arrays and pools.
- `Checker` interval loss across `floor→clamp→u32→gy*32+gx`, `8 - r`, and `sqrt` non-negativity.
- Register allocation and `ParallelMove.Emit` under nested `for`/`while`/`if let`/`match`, `left`-flag exits, and `fixed` `mul`/`div`/`sqrt` spills.
- SPIR-V inlining and `FRM01`/`FRM02`: `quad_uv` inlined across branches, VS `match`, VGPR pressure in `pass sprites`, and `gpu.puck` ignoring buffers/blend.
- Multi-rate peer port composition and `LAY09` checks on exported structs.

## Two Ideas Weighed and Dropped

- **Falling-sand cellular automaton (128×128):** easy to fill state and fun to stir, but reduces to integer swaps—no pools, handles, generations, `sqrt`, or fixed-point physics, weak interpolation, and no natural peer-world split.
- **Pinball / arena bumper table:** fun with one stick and rich in `sqrt`/reflection math, but static geometry has no dynamic lifecycles (making pools contrived) and struggles to fill 16+ KiB honestly.
