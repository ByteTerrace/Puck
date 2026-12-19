# Which work can disappear before the tick?

| Rank | Kernel and measured unit | ns plain → candidate | Paired gain [p10, p90] | Assumed calls or units | µs saved/s |
|---|---|---:|---:|---|---:|
| 1 | XXH3, two writable stripes/page | 71.00 → 14.31 | 4.94× [4.20, 5.62] | 64 pages/tick | 218 |
| 2 | Rounding one variable fixed divide | 4.64 → 1.63 | 2.75× [2.57, 2.86] | 65,536 distinct pairs/s | 197 |
| 3 | Full-width drag, per lane | 1.205 → 0.251 | 4.79× [3.95, 5.17] | 2,048 lanes/tick | 117 |
| 4 | One stream, per draw | 1.145 → 0.297 | 3.87× [3.85, 3.93] | 2,048 draws/tick | 104 |
| 5 | Peer delta, per moving page | 145.90 → 107.03 | 1.38× [1.23, 1.47] | 4 pages/tick | 9.33 |
| 6 | Frame push bytes, per pass | 8.23 → 3.15 | 2.62× [2.52, 2.98] | 1 pass/frame at 90 Hz | 0.46 |
| 7 | Slice motion, per tick | 9.84 → 5.25 | 1.88× [1.83, 1.93] | 1 instance/tick | 0.28 |
| 8 | First fit after occupied prefix, per search | 738 → 72 | 10.14× [6.87, 11.45] | 1 map/10 s | 0.067 |

Rank uses the difference of medians times the stated frequency, at 60 ticks/s. These are separate sizing examples, not a profile or additive savings. **For the slice, start with 1.** Even its one page changes every active tick, so whole-page caching alone saves nothing there. One page gives 3.4 µs/s against an already vectorized baseline. The slice has two drag lanes, no division, no bulk draws and no peer delta. The larger batches model future worlds.

## Evidence

[One C program](measured/codex/bench.c), revision `2cd67fc90f2b6c3517071a7817372c140f05a6d8`, 4070 PC, Ryzen 7 7800X3D, Windows 11 26300, Clang 19.1.6, logical CPU 15. System busy 28% including us over 0.315 s. Four warm pairs then 31 alternating pairs, hot repeated inputs. Checks and setup outside timing unless stated. Controls are optimized C or the specified assembly sequences. No engine or GPU timings.

Everything fits x86-64-v3 (`spec/abi.md` §1), so the Deck, Steam Machine, 2060, Surface and 4070 all take the same path per the device inventory. No optional instruction dispatch. Keep the plain forms as scalar definitions for other targets. Deck speed and Linux builds remain open. From [measured/codex](measured/codex) with Clang on PATH, on Linux use

```sh
clang -std=c17 -O2 -march=x86-64-v3 -Wall -Wextra -Werror -ffp-contract=off bench.c pages.c arithmetic.c motion.c frame.c pool.c delta.c stream.c -o /tmp/ideas-codex
/tmp/ideas-codex
```

Windows used the same flags with `-o ../../../../out/ideas-final.exe`. Run from the source directory for the frame fixtures. The program pins itself to the highest allowed CPU. Instruction meanings follow the [Intel SDM, volume 2](https://www.intel.com/content/www/us/en/developer/articles/technical/intel-sdm.html).

## 1. Precompute the immutable part of a changing page

`src/node/states.puck` calls `Xxh3.hash` on every page. In [XXH3](https://github.com/Cyan4973/xxHash/blob/v0.8.3/doc/xxhash_spec.md), contributions of 64-byte stripes **add** modulo 2⁶⁴ until a scramble. During prepare, sum immutable stripes separately for each KiB. At tick end add just the writable stripes to those sums, applying the three scrambles in order. Stripe 63 takes key offset 121, even if frozen. Preserve the merge, byte order and outer hash including tick.

[pages.c](measured/codex/pages.c) matched the published 4096-byte vector and full AVX2 on 10,240 mutations including every single stripe. The slice writes the seat at 0 and shape at 64. Setup cost 105 ns/page, recovered in two uses. With 16 writable stripes, 70 → 31 ns. With 64, 72 → 86 ns. Use whole pages for dense writes.

Medium change in std and node. Budget four 64-byte sums plus an eight-byte mask per selected page, rounded to alignment. Derive the mask from plan extents, including node input, previous values and every possible store. Rebuild after restore or switch. Keep full hashing at genesis, migration and in verification. The negative control missed a write to an omitted stripe. This optimization can hide a compiler scribble outside its declared writes.

## 2. Put the tie into the remainder

`bootstrap/Compiler/X64/Emitter.cs`, `FixedDivide`, once per variable quotient, for example in planned contact solving. After unsigned division, increment exactly when `2*r + (q & 1) > d`. The extra bit changes only equality. Even the largest adjusted remainder fits u64 since the magnitude of the divisor is at most 2⁶³−1. Compare d against that sum and use `adc q,0`. Small selection change. Retain the pre-division overflow guard, symmetric saturation and sign restoration.

[arithmetic.c](measured/codex/arithmetic.c) compares both rounding branches with this sequence, checking a rational oracle including 65,536 quotient ties. **Trace length reversed the verdict.** At the same 65,536-element footprint, tiling the first 2,048 random pairs gave 1.47 → 1.56 ns, against 4.64 → 1.63 for the long pattern. Consistent with branch learning. Exact divisions were level. Include both patterns in M9 before choosing.

## 3. Multiply four full Q48.16 values without a 128-bit vector product

For a proven raw coefficient k in 0…65536, write x as signed high H and unsigned low L. Then

```text
RNE(x*k / 65536) = (H*k << 16) + RNE(L*k / 65536)
```

The upper contribution is even, so ties survive. The low product takes at most 48 bits. A contraction cannot saturate a valid x. [arithmetic.c](measured/codex/arithmetic.c) uses `vpmuldq` and `vpmuludq`, checking every coefficient with four inputs including both extremes. Timed against 128-bit C at the slice's 58982 on 2,048 random wide velocities. Signed low halves or extending this to gains above one break it.

Compiler selection in `X64/Packed.cs` for batched damping and scaling. Medium effort for YMM spills and lane tests. Prioritize four u64 lanes, widening signed and unsigned 32-bit products, shifts and wrapping add. These also cover the page arithmetic. Keep ordinary fixed multiplication at the surface.

## 4. Eight consecutive draws from one stream

For a planned particle burst or procedural tile, expand `spec/arithmetic.md` §4's recurrence at compile time. Start lanes at states 0…7. Advance each by eight with the same [PCG jump](https://www.pcg-random.org/using-pcg-c.html), two vectors of four states. Combine their low dwords in time order for variable rotates. Lane zero now holds the next scalar state. [stream.c](measured/codex/stream.c) includes setup, matches the published first three draws, then checks every length 0…2048 and final state.

Medium std helper once streams land. Add lane-wise rotate and constant lane selection. A rotate by zero needs defined shift semantics. Preserve scalar tails and never batch across a conditional draw. Eight total draws lost, 0.65 → 0.96 ns each. `NOD02` still excludes stream fields.

## 5. One byte width for sixteen changes

For planned peer snapshots of a transform column, subtract corresponding u64 words modulo 2⁶⁴, [ZigZag](https://protobuf.dev/programming-guides/encoding/) the differences, OR sixteen results and keep the shortest common byte width. Fold the nonzero-byte mask across four lanes to find that width. Nine shuffle patterns suffice. This borrows byte packing from [Stream VByte](https://github.com/fast-pack/streamvbyte) with one width per group.

[delta.c](measured/codex/delta.c) checks identical encoded bytes and decodes 4,096 pages across all bit widths. Motions of ±4096 raw units used 1,056 bytes per 4 KiB. Full-width changes took 4,128 bytes and 337 → 292 ns. Use raw pages when smaller. Medium codec work. Bind the exact base, layout and lane order, validate lengths and reconstruct before hashing. Overlapping stores require private worst-case scratch. Send only the returned prefix.

## 6. Prepare push bytes with the pipeline

`src/gpu/gpu.puck:push_bytes` walks passes to find constants, then interprets sources each draw. Cache a zero-padded template and a patch offset per prepared pass. [frame.c](measured/codex/frame.c) specializes a single interpolated fixed pair plus constants. Even giving the control prelocated constants, patching won. Both frame vectors, all 65,537 alpha values and four slot flag combinations agreed on draw eligibility and all successful bytes.

Small CPU change, 132 bytes/pass for this shape. Reject overlapping patches from specialization. Keep templates with their program slot so a colour edit cannot reuse stale bytes. Preserve the missing-slot refusal and current-only case. Floats stay entirely in presentation.

## 7. Prove a range across ticks

In `worlds/slice/slice.puck`, raw |velocity| ≤ 4096 implies next magnitude ≤ 3686 + 262 + 1 = 3949. Position closes at ±65536. Both products including rounding bias fit signed 32 bits. Use ordinary narrow temporaries while keeping the wide layout and both rounding points. [motion.c](measured/codex/motion.c) checks 65,536 tick transitions, as many imported states and every bounded velocity at both stick extremes.

Large compiler change. Prove closure over every writer and select once at genesis, restore or switch, retaining wide code for other starts. One guard each tick lost, 9.69 → 10.62 ns. The measured narrow version also simplifies stick conversion. After clamping −32768 to −32767 use `2*v + ((v + 8192 + (v >> 31)) >> 14)` with arithmetic shifts. Exact thresholds are 8192 and 24576 in magnitude. All inputs checked. This part alone took 5.93 → 5.25 ns in the narrow tick.

## 8. Find a run under the image lock

`src/stub/pool.puck:take` needs consecutive pages per mapped binding. Adapt [Go's page allocator](https://go.dev/src/runtime/mpallocbits.go). Test the previous free suffix plus this word's free prefix first. For an internal run intersect free bits with shifted copies, doubling the covered length, then shifting by just the remainder. The lowest surviving start wins. Carry whole free words for long requests. Mask the partial last word as occupied.

Small stub change, no metadata. [pool.c](measured/codex/pool.c) checked every 16-bit map for requests 1…17 and 20,000 longer cases. At 4,096 pages with 75% random occupancy and requests 3…16, 8,666 → 121 ns. Empty one-page searches lost, 1.29 → 1.89 ns. Excludes locking and OS commits. Preserve first fit and rollback. Never apply this directly to simulation pools, where a free bit can hide a retired generation.

## Tried and dropped

* Replacing the multiply rounder's shift, mask and bias with `bt eax,16` then `adc rax,32767` worked, including negative ties. [arithmetic.c](measured/codex/arithmetic.c) kept the high carry and saturation. 1.16 → 1.06 ns, but paired gain 1.08× [0.98, 1.14]. Defer until a dependent chain or Deck result separates it.
* Drop per-tick range guards, dense stripe caching and short vector draws for the losses above. No claims about waiting, queue contention or GPU execution from a single pinned CPU thread.
