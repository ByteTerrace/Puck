# Vectors in the language

**Give authors four named CPU types of 32 bytes each.** Use ordinary expressions and three new built-ins, `bits`, `unzip` and `compress`. Require a packed implementation for every selected target. Leave `together` and AVX-512 dispatch for later. This is a proposal. The [C experiment](measured) runs today. The language changes await review.

## 1. What a world's author writes

A [body](pieces/5-bodies.puck) has a position and a speed on each axis. Here is one axis with drag and a bounce, first four bodies at a time, then with the compiler obliged to find the groups.

```puck
let xs = &[fixedx4; 64](x)
let vxs = &[fixedx4; 64](vx)
for i in 0..64 {
  let across = bounce4(xs[i], vxs[i] * drag)
  xs[i] = across.at
  vxs[i] = across.speed
}

for i in 0..256 together {
  let across = bounce(x[i], vx[i] * drag)
  x[i] = across.at
  vx[i] = across.speed
}
```

`together` would promise the ordinary loop's result, including its first exit and every write. The compiler must prove it can batch full groups or point to what prevents it. A final short group may run scalar. The [six pairs](pieces) show the appeal and where the promise gets expensive.

| Piece | Lines named / loop | What the compiler would have to recognize |
|---|---:|---|
| [Line end](pieces/1-line-end.puck) | 15 / 7 | Safe lookahead and the earliest return |
| [64 hex digits](pieces/2-hex.puck) | 14 / 15 | Two interleaved inputs, one output and a validity reduction |
| [Below a limit](pieces/3-below.puck) | 18 / 11 | A running output index and the first failed store |
| [Byte cells](pieces/4-cells.puck) | 16 / 12 | Eight neighbours in a separate grid |
| [256 bodies](pieces/5-bodies.puck) | 19 / 15 | Four disjoint arrays and an exact scaled product |
| [XXH3 page](pieces/6-page.puck) | 21 / 18 | Adjacent pairs read in reverse order within each stripe |

Counts exclude blanks, comments, module and shared constants. Loops read better for cells and bodies. Names make the byte shuffle and the filter's capacity check explicit. Even a compulsory loop needs these operations underneath, plus rules about dependence and early exits. Reconsider loop shorthand when worlds repeat the cells pattern.

## 2. What the measurements decide

Nanoseconds on one Ryzen 7 7800X3D, Windows, clang 19.1.6, `-O3`. Middle of three pinned runs under `puck lease quiet`, 41–53% host load. Scalar and Auto run the same C loop with vectorization disabled and allowed. The last three use intrinsics. [Results and spread](measured/results.txt) include five runs without that lease and a GCC 13 check under WSL.

| Work | Scalar | Auto | 16 B | **32 B AVX2** | 32 B AVX-512 |
|---|---:|---:|---:|---:|---:|
| First stop 201–264 bytes in | 55.5 | 55.1 | 6.40 | **3.74** | 3.39 |
| 64 valid hex digits | 50.6 | 3.92 | 4.58 | **3.28** | 2.69 |
| Filter, per input, about half kept | 0.633 | 0.635 | 0.479 | **0.414** | 0.111 |
| Life, per cell of 32,768 | 0.718 | 0.0549 | 0.0793 | **0.0511** | 0.0511 |
| Drag and bounce, per body | 3.81 | 2.72 | 2.66 | **1.31** | 0.934 |
| XXH3-128, 4 KiB | 219 | 67.8 | 102 | **68.0** | 69.9 |

**Choose 32 bytes.** It beat 16 on all six medians. Hex took 3.25–4.48 ns at 32 bytes against 4.55–4.65 at 16. For 1–60 bytes with no stop, 16 wins, 5.49 against 5.96. A zero-padded tail cost 8.20 on the 32-byte path. Keep the explicit byte loop. The [ABI floor](../../spec/abi.md) gives us AVX2 on all five. Only the two Zen 4 machines are candidates for the last column.

**The XXH3 loop.** Read the neighbour's data instead of updating its accumulator. Both compilers now vectorize XXH3's stripe and Life. Clang also takes hex and drag. Its outer page loop still says “loop not vectorized”, yet the stripe uses YMM multiplies. The sketches take initialized accumulators through stripe 63 (key offset 121, once). C includes initialization and the common scalar merge. Bodies include a reset copy per eight ticks. These are warm kernels, with no claim about `puckc` or whole ticks.

## 3. The contract

`u8x32`, `u32x8`, `u64x4`, `fixedx4` hold 32, 8, 4, 4 values respectively. Index zero is at the lowest address, each element little-endian. These are distinct from geometry types, including `vec4<fixed>`. Amend [language §4](../../spec/lang.md) to allow wider packed values. Integers still stop at 128 bits.

A scalar beside a vector is evaluated once and repeated in every lane. The vector supplies the element type. An assignment supplies it for two literal arms, as in Life. Otherwise shapes must match. An interval covers **every** lane. Apply [arithmetic](../../spec/arithmetic.md) independently in each, including at every intermediate result.

* Unsigned addition and subtraction at all widths, and multiplication at 32 and 64 bits, require proof of fit. `wrap` takes low bits throughout its expression. `sat` clamps one add or subtraction to the unsigned range. Allow `& | ^ ~` and logical shifts by one scalar constant in `0..width` (exclusive end). Left shift discards high bits. Reject an excessive or negative count (`R004`). Byte shifts mask out leakage between bytes.
* `u64x4` products use one widening multiply if both operands fit 32 bits. For a general wrapping product keep low×low and the two cross products shifted by 32, modulo 2⁶⁴. No widening type is exposed.
* `fixedx4` is Q48.16. Negation and `abs` are exact. Addition and subtraction clamp the exact raw result to ±(2⁶³−1), including a result of −2⁶³. `clamp` requires ordered bounds. Multiply raw integers exactly, divide by 65,536, round once to nearest with ties to even, then saturate. Never fuse a following add.
* Admit that multiply only when one factor is proved in [0, 1]. For its raw `k`, split the other raw value into 32-bit halves, signed high `h` and unsigned low `l`. Compute `h*k*65536 + RNE(l*k/65536)`. For nonnegative `p=l*k`, RNE here is `(p + 32767 + ((p >> 16) & 1)) >> 16`. The high term is even, so negative ties survive. Scaling cannot overflow. This is the [measured split](https://github.com/ByteTerrace/Puck/blob/091570b9bda0ab3c954e244e45cd8a9e5f05c578/experimental/vNext/design/instructions/codex.md) used for drag.
* Numeric comparisons produce `boolx32`, `boolx8` or `boolx4`. These are logical masks with no byte representation in the language. `bits(m)` returns a `u32` with bit i set exactly for true lane i and unused bits zero. For example, matches at bytes 1 and 4 give 18, so `tzcnt` returns 1. Masks cannot be cast to numbers. Only scalar bool controls a statement. `if m then a else b` selects corresponding numeric lanes. Evaluate mask and arms once, left to right. Require both arms pure, total and independently proved. No masked bounds proof or suppressed fault. Implement the choice with PIR `select`. Scalar short circuit stays unchanged. Defer mask logic. AVX2 holds true as all ones and false as zero in a lane as wide as the compared element.
* `unzip(a,b)` on byte vectors returns two byte vectors, `.even` and `.odd`, taking positions 2i and 2i+1 of a followed by b. For `u64x4` allow a constant reorder of one value (`x y z w` denote lanes 0–3), as in `(d.y,d.x,d.w,d.z)`. No dynamic lane index.
* Defer byte multiplication, saturating unsigned multiplication, division, remainder and arbitrary permutations. No example needs a vector table lookup. If admitted, `table[v]` returns `u8x32`, lane i equal to byte `v[i]` of a constant table of 1–16 bytes. Require every index below its length (`R005`). Reject unproved indices before a target can wrap or zero them.

## 4. Memory and tails

Build on [views](https://github.com/ByteTerrace/Puck/blob/6dd84cbc8737e7503b431a02f11a7f85d389b921/experimental/vNext/design/views/README.md). Keep vectors and masks in locals, internal parameters and results, and value structs. Exclude them transitively from stored structs, state, inputs, push blocks, exports and foreign signatures. Export scalar-element views. Keep [layout §2](../../spec/layout.md), migrations and hashes independent of grouping.

* `&[fixedx4; 64](x)` borrows the first 256 **fixed** elements for writing. In general require a constant group count, the same scalar type, sufficient rights and `groups <= length(x)/lanes`. Index by groups, stride 32 bytes. Grouped views are local borrows only. No added alignment test. Inherit the source lifetime. Writable arguments must be disjoint from other arguments ([choice 20](../choice.md), unchecked today).
* `load(V,v)` takes one full group from a matching scalar view. Unsigned vectors also load from 32 bytes at any address, including `secret[121..]`. Never reinterpret arbitrary bytes as fixed (forbidden raw minimum) or masks. Prove each range or use the views `else` before access. Restrict vector accesses to ordinary, unshared memory. Never round up a read or branch on alignment. Vector stores have no atomicity guarantee.
* `compress(&to, v, m) -> u64?` takes `&[u32]`, `u32x8`, `boolx8`. Let k be the true count. If fewer than k places remain, take the enclosing `else` without writing. Otherwise store exactly the selected values in increasing lane order and return k as `u64`. Zero touches nothing. With input `[9,2,4,8,1,7,6,5]` and limit 5, three slots receive `[2,4,1]`. With two slots this operation fails before either write. AVX2 uses the eight bits to index 256 eight-byte permutation rows, widens indices, permutes and [masks the store](https://www.felixcloutier.com/x86/vpmaskmov).
* Piece 3 retries a failed group one number at a time. Within eight turns it fills the destination and returns `none`. Otherwise the tail has at most seven. No suffix changes. Private scratch permitting extra writes took 0.083 ns/input, a different contract. Both variable-length pieces reject inputs above 2³²−1 elements before starting because a loop stops silently at its bound.

## 5. Machines and replay

Publish a fixed sequence of packed instructions for each operation on each target. Allow scalar addressing, mask and capacity work. Forbid lane loops and hidden helpers. Refuse missing forms at compile time with the operation, target and remedy (prove the factor range or write an explicit loop). Report instruction counts, spills and remaining calls per loop. This promises a code shape. Timing still needs measurement.

**AVX2** is the five machines' baseline. Later, select a second body at mapping only after checking CPUID for every feature emitted, OSXSAVE and XCR0 bits 1, 2, 5–7. A new binding would be needed. [Image kind 3](../../spec/image.md) chooses platform thunks only. Keep one semantic width. Compare each body with the interpreter before enabling dispatch. Budget the more expensive path and larger stack.

| Optional 256-bit lowering | Equivalence obligation |
|---|---|
| [VPTERNLOG](https://www.felixcloutier.com/x86/vpternlogd:vpternlogq), F+VL | Match all eight input bit triples of a Boolean expression |
| [VPERMI2B](https://www.felixcloutier.com/x86/vpermi2b.html), VBMI+VL | Check each source index against unzip, including the half boundaries |
| [VPCOMPRESSD](https://www.felixcloutier.com/x86/vpcompressd), F+VL | Compress to a register, store its first k words with masked VMOVDQU32. Check all 256 masks at capacities 0–8 |

**AArch64 NEON later** uses two 128-bit registers, lower lanes first. Join the low and high masks as `lo | (hi << half_lanes)`. Unzip the two halves of `a` together, then those of `b`. Withhold compression until exact short stores have a published sequence. **Shaders** keep existing types through four lanes. Reject these CPU shapes even through pure helpers (`E003`).

A tick sees only exact values. Preserve statement order and rounding points. No CPU feature query reaches a tick. Dispatch, pointers and scratch bytes cannot enter state. Tick writes require arrays and permission for views of its own state first. [Drawstring](https://github.com/ByteTerrace/Puck/blob/bccb246dfd688f2da28a3ce9eb97b61c20728019/experimental/vNext/design/world/world.puck) shows the next gaps. Its ripple widens before averaging. Its crossings use paired coordinates and need products of two bounded signed factors. Both need more than Life. Defer a second multiply rule until those bounds can be proved.

## 6. Compiler cost and build order

The first deliverable is XXH3. It needs three changes together.

1. Extend [PIR](../../spec/pir.md) types, parser, printer and verifier with a packed distinction so `fixedx4` cannot silently become geometry. Carry operand ranges via `prove`. Check legality before inlining so optimization never decides acceptance. Update interpreter and constant folding together. Compare and select currently inspect lane zero. Add mask results, broadcasts, bits, unzip and a compression store retained even if its count is unused, each with its first user.
2. In [Packed](../../bootstrap/Compiler/X64/Packed.cs) replace the four-u32 assumption with shape-specific selection. Start with `u64x4`. Refuse any `Scalars` fallback. Give every temporary a live interval before allocation. Use VEX, a constant pool and one YMM home sharing the XMM register number. [Allocator](../../bootstrap/Compiler/X64/Allocator.cs), frame offsets and parallel moves need widths, including cycles. Spill all 32 bytes unaligned in four slots. Spill live vectors across calls. [VZEROUPPER](https://www.felixcloutier.com/x86/vzeroupper) destroys live upper halves. Allow it only after they die or spill, including before legacy SHA.
3. Keep the ABI unchanged. Inline private functions taking or returning packed values, including inside structs. Forbid taking their address. Refuse `stack` in those helpers or expansion past 256 instructions per helper or 2,048 per caller. Count expanded PIR records separately from [budget](../../spec/budget.md) lane work. Today 32 for a byte add exceeds the [automatic threshold](../../bootstrap/Compiler/README.md) of eight, though larger single-use helpers can inline. Keep lane accounting, charge unzip 64 and compression eight even on failure. Charge mask extraction by input lanes and include actual frame bytes.

Then ship four increments in order. Add bytes and masks for search and Life, unzip for hex, fixed for bodies, then `u32x8` and compression for filtering. At each step compare both forms against the interpreter on every forced back end, including every byte pair, fixed ties of both signs, saturation, spills across SHA, guarded tails and replay hashes.

## 7. Sources and revisions

* [ISPC](https://ispc.github.io/ispc.html#data-races-within-a-gang) shows how gang size affects results. [Zig](https://ziglang.org/documentation/master/#Vectors) lends ordinary operators. Avoid implicit scalar fallback.
* [Rust portable SIMD](https://doc.rust-lang.org/std/simd/struct.Simd.html) suggested the padded load we measured and dropped. [Highway](https://google.github.io/highway/en/master/quick_reference.html) has `CompressBlendedStore`. Here capacity is checked too.
* [Mojo](https://mojolang.org/docs/std/simd/SIMD/) separates even and odd lanes. Keep fixed shapes. [Halide](https://github.com/halide/Halide/blob/main/src/Schedule.h) offers tail policies. Spell the cleanup in ordinary code.

## What changed on review

Invalid hex now writes the same bytes either way. Each bad digit contributes 255 before shift or OR. Compression replaces a full-width store that rejected exact fits. Independent stripe updates remove the apparent XXH3 loss. One `unzip` replaces `even` and `odd`. A group index of 64 into 64 groups passed the old [projection](measured/one-lane.py). It now checks group counts too.

All twelve projections passed the views checker and six planted overruns failed. The projections omit `together` and substitute scalar stubs for vector operations. C checks destinations including failed decodes, all filter masks against a protected page, line lengths 0–130 and the [published page digest](../../spec/vectors/xxh3-128/values.txt).

Only Zen 4 was timed. Repeat `sh design/vectors/measured/build.sh` from vNext on the Deck. Intel transitions, Arm costs, inlining limits and emitted Puck performance remain open.

## Three questions for the owner

1. **By name alone, with no `together` loop?** Yes, despite four extra view declarations for bodies.
2. **Refuse operations without a short form?** Yes, including unrestricted `fixedx4` multiplication.
3. **Defer AVX-512 until the Deck meets its budget?** Yes. Exact filtering gained 3.7× here, but the Deck cannot use it.
