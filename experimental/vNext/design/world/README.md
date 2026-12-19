# Drawstring

Your skiff trails two seconds of turquoise wake, closed by a gold thread.
Fish swell inside the loop and fly to the lamps when you let go.
Each lit lamp pulls the tide harder until you fill the string or haul a thorn.

## How to play

Steer with one stick. Hunt the bright seagrass where feeding fish turn mint and slow down.
Catch a leader and its follower swims free. Red stars never graze.
Red thread means danger. Sail until the star slips out or wind around it twice.
Release on red and lose every lit lamp. Release on gold to bank the last preview even if the tide turns.
Each fish earns one pearl. Each full string of sixteen adds a thorn, from four up to twelve.

## What [the source](world.puck) asks of Puck

| Lines | Play | Compiler and language | Engine |
|---|---|---|---|
| 1–19, 314–329 | Lamps strengthen the rotating current | Shared record identity, multiple inputs | Feedback across 30 and 60 Hz |
| 39–49, 96–108, 184–193 | Tow, close, preview | Vector rounding, early return, loop-carried parity | 128-point ring, even–odd fill |
| 73–94, 120–159 | Haul and restock | Short circuit, shifts through bit 31, nested slot checks | Reuse, stale links, seeded replay |
| 62–71, 110–118, 160–181 | Ripples and feeding | Stencil, independent byte saturation, enum dispatch | Snapshot isolation, sparse writes |
| 197–312 | Water then light | Inline helpers, prove indices, join divergent vertex paths | Two draws, buffer lifetime, one pinned scene |

## What to build and when to play

Required [language](../../spec/lang.md) extensions in build order, with first-use lines.
`enum` (20) and statement `match` (171) already have §10 semantics. An unnamed mood takes `else` and recovers.

**First play needs no extensions.** Sample the skiff every thirty ticks into three named vectors.
Push those corners and one stationary fish. Draw a monochrome triangle outline and dot.
Use `crosses` three times, swell the dot inside and score on release.

1. **Tick arrays (29, first store 69).** Extend §6 to tick modules. Default every byte to zero.
   Prove indices. Load on access. Store immediately in place.
2. **Fixed square root (39).** Require a proved nonnegative `fixed`. Round √(raw(x) × 65536) to the nearest
   raw integer, ties to even. Propagate monotone bounds so the divisor here is at least one.
3. **Pass `read` (200, vectors 220).** Bind whole arrays via `shown`. Use one pinned half for both passes
   and raw pushes. Never interpolate arrays. Zero-extend bytes to u32 and convert fixed lanes
   to f32. Pack by declaration under [GPU layout](../../spec/layout.md#2-sizes-and-alignment).
   Extend the frame program with source ranges, conversions and bindings. Upload before shader reads, index the
   immutable storage buffer directly with proved bounds and retain it until GPU completion.
4. **Varyings (201, 206) and `discard` (307).** After position, bind float outputs to matching fragment parameters by
   order and type at consecutive locations from zero, perspective-correct. Discard ends only that fragment without writing.

**Play the sliding net** with stationary targets, thorns and lamps. Clear in the lagoon pass.

5. **Streams (23, 127).** Zero default, seed once on creation by [arithmetic §4](../../spec/arithmetic.md#4-streams).
   Tick-only `next(sea)` returns the old state's PCG32 output and advances once at evaluation.
   Keep streams outside collections. Restore and migrate streams and pools (`NOD02`).
6. **Handles (21) and pools (24).** Follow [layout §3](../../spec/layout.md#3-pools-handles-generations).
   Resolve the pool by field path even within its element type. Handles stay in that block. Zero is null.
   Live means non-null, in bounds, occupied and generation equal. Both `if let` forms require `else` and bind only on success.
   - **Insert (126).** Evaluate the value once. Claim the lowest empty slot below generation 0xffffffff, increment generation,
     store the value with zero padding, set occupancy and bind its handle. If none qualifies, run `else` without changing the pool.
   - **Lookup (131).** Test liveness once. On failure run `else`. On success bind a readable, writable slot confined to the arm.
     Nested bindings can alias and see writes immediately. Forbid inserting or removing in that pool throughout the arm.
   - **Remove (90).** Ignore dead handles. Clear occupancy, zero slot bytes and retain generation. Retire on removal at 0xffffffff.
   - **Walk (85), `slot` (86).** Visit handles live at entry once, lowest slot first. Skip removals and all additions,
     including replacements. Bound by capacity. Allow removal of the current fish. `slot(h)` gives its u32 index below capacity
     only with proven liveness from insertion, lookup or walk. Removal invalidates proofs for the pool.

**Play in still water.** Followers aim where leaders swam 24 ticks ago. Watch them graze.

7. **`prev` (66).** Read a field as it stood after migration and before inputs or ticks.
   Copy once per tick into hashed `_world` storage. Use the current index on that immutable copy.
8. **Shader conversion (207).** Accept `u32(f32)` for proved finite values in `[0, 2³²)`. Truncate toward zero and carry bounds.
9. **Second pass and `load` (218).** Execute in source order. Preserve water, then overwrite covered fragments.
   Synchronize screen writes to attachment reads and writes between passes. Present once after both.

**Play with moving water** before connecting peers.

10. **Sampled records (7, second input 19, port 317, export 319).** Export an instance field after commit.
    Resolve `Module.Type` in worlds by exported name. Require identical state record types without handles, pools
    or streams. Bind each input once. Start sampled ports at zero.
    Each receiver records the newest completed sample at least one tick old in `TickInput`, retaining it until replaced.
    Replay sender, tick and record. No shared clock or same-tick dependency. Lift `NOD01`.

## Test predictions

Use Drawstring WorldId bytes 00 through 1f. Hold full right, up (negative y), left, down for twenty ticks each, then neutral.
The first `Seine/sea` draw is 0x687b77f9.

* Withhold samples. Tick 80 has 81 knots and mask 0x80808070. Tick 81 lights six lamps after 38 draws.
  Slots 4, 5, 6, 15, 23 and 31 reach generation two. Fish 7 still names (6,1) and swims to raw (983121,9793).
* At Tide tick j sample Drawstring 2j−2. At Drawstring 2j+2 sample Tide j. Omit tick zero.
  Tick 80 now gives 0x8070, four fish. Tick 86 receives raw (920,−1640). Tick 201 sees the first bite.
  Slot 4 clears blades 7592–7599 and swims at one eighth thrust through tick 232, with full drift.
* With the other axis zero, 7209 stays slack and 7210 pulls. On a continuous pull tick 128 overwrites knot zero.
* Reversal preserves membership. Double traversal cancels. Count crossings strictly right, including lesser y only.
  A tear costs no fish or draws. Three fish at fifteen lights target lamps 15, 0, 1 and leave two lit.
* A lone 255 at (32,20) becomes 126 with four neighbours of 30 and dies in twelve steps.
  Without impulses the maximum falls at least one per step until zero. The shadow clears one tick later.

Drawstring uses 60 KiB. Its 2,616-byte world block precedes 55,128 bytes at 2,624 (20 per fish, 776 per pool).
Tide uses 4 KiB (48 then 12 at offset 64). Grass starts at 16,792. Only rows 14 modulo 16 straddle blocks,
always on even ticks. Odd ticks allow one aligned eight-byte bite. At most seven of fifteen blocks can change,
including 4 KiB blocks 0–4 holding all other state.
Replay 10,000 recorded ticks per world on Windows and Linux, Intel and AMD, also resuming after 80.
Compare incremental and full block hashes, state and chain every tick.

## What came across

Replace slot 9 while visiting 2. [Drawstring](codex/) tested occupancy on arrival and would visit the replacement.
[Reef](gemini/) skips it. The [terrarium](lead/world.puck) specified the starting population but left reuse implicit.
Reef's snapshot walk gives each newborn its first move next walk regardless of slot. Its initialized insert and
scoped lookup replace Drawstring's empty insert and `live` proof and the terrarium's `.add` and removal during a borrow.

All three used `next`. Keep the terrarium's moods and `prev` for water. Reef wrote a second grid and copied it back.
Keep Drawstring's rings for pursuit. Grass rewards patient hunting. Sand and Reef's tether would compete with the net.
Sending the count back to Tide raises the stakes near a full string.

Use Reef's `read` with Drawstring's typed `buffer` and snapshot timing. Reef interpolated survivors by generation,
but even survivors reuse trail cells for unrelated ages. The terrarium exposed whole pools in one pass.
Two passes test preserving water under the catch. Opaque silhouettes keep red warnings clear over bright ripples.

Expect 4,096 crossing tests and the full-screen water reads to dominate. Watch for lost parity on early return,
stale generation checks across reuse and vertex spills. Deck targets of 200 µs per tick and 1 ms per frame remain unmeasured.
