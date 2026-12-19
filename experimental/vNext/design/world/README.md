# Drawstring

Your skiff trails two seconds of turquoise wake, closed by a gold thread.
Fish swell inside the loop and fly to the lamps when you let go.
Each lit lamp pulls the tide harder until you fill the string or haul a thorn.

## How to play

Steer with one stick. Hunt bright seagrass where feeding fish turn mint and slow.
Catch a leader and its follower swims free. Red stars never graze.
Red thread means danger: sail until the star slips out or loop it twice.
Release on red to lose every lamp; release on gold to bank the last preview even if tide turns.
Each fish earns one pearl; sixteen add a thorn, four up to twelve.

## What [the source](world.puck) asks of Puck

| Lines | Play | Compiler/language | Engine |
|---|---|---|---|
| 1–19, 314–329 | Lamps drive current | Shared records, multi-input | 30/60 Hz feedback |
| 39–49, 96–108, 184–193 | Tow, close, preview | Vector round, early return, parity | 128-point ring, even–odd |
| 73–94, 120–159 | Haul, restock | Short circuit, shifts to 31, nested lookup | Reuse, stale links, replay |
| 62–71, 110–118, 160–181 | Ripples, feeding | Stencil, byte sat, enum match | Snapshot isolation, sparse writes |
| 197–312 | Water then light | Inlining, `sat(u32(f32))`, masked shifts | Two draws, buffer lifetime |

## What to build and when to play

Required [language](../../spec/lang.md) extensions in build order, with first-use lines.
`enum` (20) and `match` (171) already have §10 semantics; unnamed moods take `else`.

**First play needs no extensions.** Sample the skiff every 30 ticks into three named vectors,
push those corners and one stationary fish, draw a monochrome triangle and dot,
call `crosses` three times, swell the dot inside and score on release.

1. **Tick arrays (29, store 69).** Extend §6 to tick modules; zero bytes, prove indices, load/store in place.
2. **Fixed square root (39).** Scalar `fixed -> fixed` (widen `fixed32`), proved nonnegative: `r = isqrt(raw(x)×65536)`, +1 iff `raw(x)×65536 > r×(r+1)` (no half tie). Propagate monotone bounds (`>= 1` here).
3. **Pass `read` (200, vectors 220).** Bind whole arrays via `shown` from the pinned slot's `current` half (matching raw pushes), visible to vertex and fragment stages, never interpolated. Zero-extend bytes to `u32` (no `VK_KHR_8bit_storage`) and fixed lanes to `f32`. Pack under [GPU layout](../../spec/layout.md#2-sizes-and-alignment) (~179 KiB/frame). Ban handles, pools and streams (`LAY09`, `LAY14`). Emit copy/host-write→storage-read barrier before reads, index directly with proved bounds, retain until GPU completion, lift `gpu.puck`'s buffer ignore.
4. **Varyings (201, 206), `discard` (307), masked shifts (260).** Bind float outputs after `position` to fragment params in order from location 0, perspective-correct. Fragment-only `discard` skips `color0` write. Relax `SpirV/Lower.cs` (`PIR11`) to accept shifts proved in `[0, 31]` (`& 31`, lines 260, 286, 287; [frame §2](../../spec/frame.md#2-the-gpu-subset)).

**Play the sliding net** with stationary targets, thorns and lamps; clear in lagoon pass.

5. **Streams (23, 127).** Zero default, seed once per [arithmetic §4](../../spec/arithmetic.md#4-streams). Tick-only `next(sea)` returns old PCG32 output and advances once. Keep outside collections; restore/migrate with pools (`NOD02`).
6. **Handles (21), pools (24).** Follow [layout §3](../../spec/layout.md#3-pools-handles-generations); resolve by field path inside element types. Module-private, no order/arithmetic, `0` is null. Live means non-null, in bounds, occupied, matching generation. Both `if let` forms require `else`, bind only on success and never escape their arm.
   - **Insert (126).** Evaluate once; claim lowest empty slot below `0xffffffff`, bump generation, zero-pad store, mark occupied, bind handle; else unchanged.
   - **Lookup (131).** Test liveness once; bind writable slot on success (nested aliases see writes immediately); forbid insert/remove on that pool inside the arm.
   - **Remove (90).** Dead is no-op; clear occupancy, zero slot, keep generation, retire at `0xffffffff`. Clear slot from enclosing walk snapshots so replacements skip in O(1).
   - **Walk (85), `slot` (86).** Visit entry-live handles ascending once; skip removals/additions. Bound by capacity; allow removing current item. `slot(h)` yields `u32` `< capacity` for an immutable/unreassigned handle proved live; removal or reassignment invalidates proofs.

**Play in still water.** Followers chase leaders' 24-tick-old trail and graze.

7. **`prev` (66).** Tick-only read-only plain field (no handles, pools or streams) from before inputs/ticks. Copy once per tick into `_world`; index immutably.
8. **Shader conversion (207).** Total `sat(u32(f32))`: truncate `[0, 2³²)` toward zero, `NaN`/`<= 0` → `0`, `>= 2³²` → `0xffffffff`. Needs no float prover; `min(..., 255)` reuses integer bounds.
9. **Second pass, `load` (218).** Run in source order on the same pinned slot. `graphics(screen, load)` sets `PUCKFRM` `load = 1` (zero clear), adds `COLOR_ATTACHMENT_READ` to the inter-pass screen barrier's `dstAccessMask` ([frame §4.1](../../spec/frame.md#41-our-terms)), presents once after both.

**Play with moving water** before connecting peers.

10. **Sampled records (7, 19, 317, 319).** `export name: Module.Type = Instance.field` exports a top-level instance field; worlds resolve `Module.Type` without `import`. Require identical handle/pool/stream-free records, bind each input once, start ports at zero, record newest completed sample `>= 1` tick old in `TickInput`. Mutual ports (`Drawstring <-> Tide`) never form `PLN07` cycles. Lift `NOD01`.

## Test predictions

Drawstring WorldId `00..1f`. Hold right, up (`-y`), left, down 20 ticks each, then neutral. First `Seine/sea` draw: `0x687b77f9`.

* Without Tide: first bite tick 63 (slot 31, blades `15800..15807`). Tick 80: 81 knots, `inside = 0x00808070`, `grazing = 0x80000060`. Tick 81: 5 lamps, 37 draws; slots `4, 5, 6, 15, 23` at gen 2; fish 7 names `(6, 1)` at raw `(983121, 9793)`.
* With Tide (Tide `j` samples Drawstring `2j−2`; Drawstring `2j+2` samples Tide `j`; omit 0): first bite tick 63 (slot 31, blades `15288..15295`), grazing at 1/8 thrust through tick 126 (full swim 127), full drift. Tick 80: `inside = 0x00008070` (4 fish), `grazing = 0x80000070`; tick 81: 4 lamps, 36 draws; tick 86: raw `(920, −1640)`.
* Other axis 0: `7209` slack, `7210` pulls. Continuous pull overwrites knot 0 at tick 128.
* Reversal preserves membership; double traversal cancels. Crossings strictly right, lesser `y` only. Tears cost nothing. Three fish at 15 lights target lamps 15, 0, 1 (2 lit).
* Lone `255` at `(32, 20)` yields `126` and four `30`s, dying in 12 steps. Unimpulsed max drops `>= 1`/step to 0; shadow clears next tick.

Drawstring: 60 KiB (`_world` 2,616 B; 55,128 B at 2,624; 20 B/fish, 776 B/pool). Tide: 4 KiB (48 then 12 at 64). Grass starts at 16,792; only rows 14 mod 16 straddle blocks (even ticks); odd ticks do one aligned 8 B bite. Max 7/15 blocks change (0–4 hold all other state). Replay 10,000 ticks on Windows/Linux, Intel/AMD, resuming after 80; compare incremental vs full block hashes, state and chain per tick.

## What came across

[Drawstring](codex/) tested occupancy on arrival (visiting a replacement at slot 9 while at 2); [Reef](gemini/) skips it; [terrarium](lead/world.puck) left reuse implicit. Reef's snapshot walk, initialized insert and scoped lookup replace Drawstring's empty insert/`live` proof and terrarium's `.add`/borrow removal. All used `next`. Kept terrarium's moods and `prev` water (Reef copied a grid), Drawstring's rings, and Tide's current; dropped sand and Reef's tether. Used Reef's `read` with Drawstring's `shown` snapshot, avoiding generation-based interpolation (trail cells reuse ages). Two opaque passes preserve water under red warnings. Expect 4,096 crossings and full-screen water reads to dominate; Deck targets (200 µs/tick, 1 ms/frame) are unmeasured.

## Review amendments

Leg 2 mended `world.puck` and its spec notes:

- **Seagrass `+ 96` → `+ 160` and 32 → 64-tick graze.** Previously grass stayed below 160 for 160 ticks and half-second bites ended before followers bunched. Now deep channels (`depth >= 14`) stay `<= 157`, ripe beds bloom tick 1, first bites land tick 63, and 1-second grazes cluster 24-tick-delayed followers within the 7-block bound.
- **Unreachable birth branch (`else { break }` → `else { }`).** `shoal[baby]` follows an exclusive insert and cannot fail or break before trail init.
- **Total `min(sat(u32(site.x)), 255)`.** Avoids costly float-range/finiteness proofs on varyings while staying UB-free with existing integer proofs.
- **Spec tightening.** Corrected `sqrt` (`isqrt`, no tie), `read` (`current` half, ~179 KiB/frame, `u8 -> u32`), `SpirV/Lower.cs` masked shifts (`PIR11`, lines 260, 286, 287), handle/`slot(h)` invalidation and O(1) walk clearing, `prev` limits, `load` `COLOR_ATTACHMENT_READ`, and mutual sampled ports.
