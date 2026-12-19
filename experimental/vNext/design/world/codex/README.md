# Drawstring

Your skiff trails two seconds of turquoise wake, and a gold thread stretched between its ends makes a net.
Steer around a school until the fish swell, then let go to send them flying into the sixteen lamps above the water.
If a thorn turns the thread red, hauling will cost you every lit lamp, so sail on until it slips out or loop around it twice.

## What gets exercised

| [Source](world.puck) | Compiler | Language and engine |
|---|---|---|
| Towing, 25–30, 64–74 | Two lanes through division, rounding, conversion and multiplication | Stick dead zone, circular speed limit, sliding 128-point ring |
| Preview, 31–37, 115–126 | Early return inside a bounded inner loop carrying a vector and a boolean | Even–odd fill of a moving, possibly self-crossing polygon |
| Haul, 39–62 | Short circuit, continue, variable shifts through bit 31, population count | Save departures before reuse. Every 16 pearls add a thorn, from four to twelve |
| Birth, 76–92 | Conditional effect, nested initialization, break on exhaustion | Stream replay, lowest free slot, new generation, links between siblings |
| Pursuit, 94–114 | Validate a handle loaded inside another slot, widen and narrow velocity | Follow a leader's position 24 ticks ago while writing the same array. Catch the leader and the next fish breaks away |
| Lagoon, 130–219 | Inline a float helper, prove dynamic indices and shifts, join divergent vertex results | One draw for rope, trails, lamps, flying pearls and boat. Count set bits at and above each prize to place it on the string |

## What to build, in order

1. **Tick arrays** (8, 15, 21, 57, 72, 89, 114). Extend [§6](../../../spec/lang.md) to world state.
   Zero every byte initially. Prove every index, load a value at the read, commit each store immediately. Arrays stay in place.
2. **Fixed square root** (26). Require a provably nonnegative `fixed`. Return the nearest integer to
   `√(raw(x) × 65536)` as raw bits, ties to even. Carry monotone bounds through it, so this divisor is at least one.
3. **Streams** (6, 81). Seed a zero-default field once on creation by [arithmetic §4](../../../spec/arithmetic.md).
   `next(sea)` in a tick returns the old state's PCG32 output and advances once right there. No draw on failed insertion.
4. **Pools and handles** (4, 7, 55–58, 77–91, 99–111). Implement [layout §3](../../../spec/layout.md) through restore and migration too.
   Resolve `handle<shoal>` by field path, even inside its element type. Zero is null.
   `if let h = insert(p)` claims the lowest free unretired slot, initially zero, increments its generation and binds the live handle in the success arm.
   Require `else`. When every slot is occupied or retired, execute that arm with the pool unchanged.
   `live(h)` checks bounds, occupancy and generation. Require proof of liveness for `p[h]` (the slot, readable and writable), `slot(h)` (its `u32` index below capacity) and `remove(p,h)`.
   Removal clears occupancy, zeroes the slot and invalidates outstanding proofs for that pool. Keep the generation. Removing generation `0xffffffff` retires that slot forever.
   Handles stay in their block. The node currently refuses these layouts and streams with `NOD02`.
5. **Pool walks** (54, 98). Visit indices once in ascending order, testing occupancy on arrival and binding the current live handle.
   Removing the current item is legal. A new occupant ahead participates if still there on arrival. At or behind the cursor it waits for the next walk. Maximum trips equal capacity.
6. **Snapshot buffers** (133–142, 159–165, 174, 197). Extend `shown` to whole fixed-vector arrays in a read-only `buffer`.
   Copy the same pinned half as the raw push fields, converting each lane to `f32` without interpolation.
   Pack in declaration order under the GPU layout rule. Describe the sources in the frame program, upload once per frame and make writes visible before vertex reads.
   Hold storage until GPU completion. Prove subscripts as for state and index the storage buffer directly. Handles stay private.
7. **Stage results** (143, 209–217). After clip position, match named float values by order and type to fragment inputs at consecutive locations from zero, perspective-correct.
   Fragment-only `discard` terminates that invocation without a colour write.

## Laws to try

- With test WorldId bytes `00 01 … 1f` in order, `Seine/sea` first yields `0x687b77f9`.
  From genesis hold full right, up (negative y), left, down for 20 ticks each. Tick 80 has 81 knots and `inside = 0x80808070`.
  Neutral on 81 gives six pearls and 38 total PCG draws. Slots 4, 5, 6, 15, 23 and 31 have generation two.
  Slot 7 still names (6, 1) and swims free to raw (983121, 9793). These are independent arithmetic predictions.
- With the other axis zero, magnitude 7209 stays slack and 7210 pulls. On a continuous pull, tick 128 overwrites knot zero, leaving 128 points.
- On the snapped grid, count crossings strictly to the right of the head, including the lower y endpoint and excluding the higher. Skip horizontal edges.
  The square from (0, 0) to (2, 2) accepts (0, 0) and rejects (2, 1). Reversal preserves membership. Traversing twice cancels.
- A torn haul removes nothing and consumes no randomness. A clean haul of three at 15 lights leaves two, targeting lamps 15, 0, 1.
  Every preview is a subset of `heads`. Reversing just the swim walk preserves all bytes since the read ages are 1 and 24, the write age zero.
- Replay the opening followed by 9,919 recorded ticks on Windows and Linux across Intel and AMD, also resuming after tick 80.
  Compare all five block hashes, state and chain each tick. At tick 18, `swim[210]` writes x at arena offset 4088 and y at 4096.
  Indices 466, 722 and 978 straddle the other boundaries. Compare incremental hashing with a full scan. A colour edit alone must preserve state hashes.

## Cost and risks

Fish occupy 16 bytes each. The pool takes 648 bytes, the instance 19,672 and the arena 20,480.
The 16 KiB of swimming history serves both pursuit and the picture. With arrays packed first, 18,980 present bytes require 114,304 bytes across three slots including headers.
Expect the 4,096 possible edge tests to dominate a tick, especially if the compiler reloads the rope base per edge.
I would look for a lost parity value after the horizontal-edge return and a cached liveness check across reuse.
The pass pushes 36 bytes and streams 9,472 bytes. Expect the 7,206 vertices of mostly tiny triangles to dominate.
Check the unsigned shift at prize 31 and stale samples at wrap. Deck times are targets, unmeasured.

## Two ideas I dropped

**Time duet.** Every lap records a partner for the next, and both must touch opposite bells.
One bad lap would leave you waiting through the next to repair it.

**Sand organ.** Tilt a glass box to sort luminous grains through vibrating gates.
The pour would look lovely, but almost all the compiler work would be one repeated neighbourhood stencil.
