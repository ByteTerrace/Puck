# Zen 4 timing

Use dependency chains for latency and independent operations for throughput.
Keep operand width, memory operands, and the dependent input fixed when
comparing [EVEX forms](evex/Program.cs). [Pipe probes](pipes.py) test which
instructions contend for the same units.

[The model law](../../bootstrap/Laws/ModelLaws.cs) prints the single `add`
beside `mulx` for information. Queue placement can change that pairing even
when the individual instruction costs agree. Keep this distinction when
comparing the [upper target](../../bootstrap/Compiler/X64/Zen4.cs) with
[baseline prices](../../spec/budget.md).

[Limb products](limbs/Program.cs) time full products of n words using `mulx`
and `vpmadd52` in 256 and 512 bits, including splitting and rejoining
([times](limbs.txt)), checked against `BigInteger`. Those measurements were
taken on a busy Zen 4 PC that splits 512-bit operations into two halves, so
remeasure them on a quiet machine before deciding anything. All three use
rows or columns without Karatsuba.

## Division

The [baseline](../../bootstrap/Compiler/X64/Zen2.cs) and
[upper target](../../bootstrap/Compiler/X64/Zen4.cs) price division by
quotient width. Keep setup cost explicit when comparing
[invariant divisors](invariant.py) ([times](invariant-zen4.txt)): `P` divides
each element, `C` builds the reciprocal on entry with one wide divide, and
`A` loads a reciprocal prepared by the caller. Compare at the same iteration
count and quotient width.

## 512 bits

The upper target supports AVX-512 as a standard, with 64-byte vectors beside
32-byte ones. Zen 2 keeps its code. Each step depends on those before it and
checks every new lowering against a second implementation on the processor.

| | Step | Status and remaining work |
|---|---|---|
| 1 | **Instructions on 64 bytes.** The [table](../../src/compiler/instructions.puck) has EVEX encodings for unmasked 32-byte instructions with AVX-512 equivalents. | Done for registers 0 to 15. [Halves](../../bootstrap/Compiler/Products/Halves.cs) checks each against its 32-byte form during `puckc seed`. |
| 2 | **Masks.** Registers `k0` to `k7`, `{k}` and `{z}`, `kmov`, `kortest`, mask comparisons, and masked blends. | [Forms](../../src/compiler/forms.puck) still uses `vpblendvb`, `vpblendw`, `vpblendd`, `vpmovmskb`, and `vptest`. Until values can live in masks, a form uses `k1` temporarily. |
| 3 | **64-byte values in PIR.** `u8x64`, `u16x32`, `u32x16`, and `u64x8`. | The [verifier](../../src/compiler/verifier.puck), [PIR text](../../src/compiler/pir_text.puck), `Evaluator.most_lanes`, both interpreters, and `PType.Full` still assume 32 bytes. `lanes.bits` needs 64 bits. The interpreter checks steps 4 to 7. |
| 4 | **64-byte storage.** 8-slot shape, spot, moves, and copy park slots. | [Notes](../../src/compiler/notes.puck) covers 8-, 16-, and 32-byte spots, and `Registers.park_slots` reserves 10 slots. `rsp` is 16-byte aligned, so `vmovdqu64` spills safely; aligning slots to a cache line requires 64-byte frame alignment and `rbp` unwind codes on Windows. Vector constants are already size-aligned. |
| 5 | **64-byte forms.** A third lowering for each `Operations.Vector`. | Lane kind distinguishes 16 bytes (`u32`) from 32 (`i32` and others), so operations need explicit byte width. Complement becomes `vpternlog`; `u64` min and max become one instruction instead of six. |
| 6 | **Costs.** [Zen4.cs](../../bootstrap/Compiler/X64/Zen4.cs) entries for new forms. | Only `vpternlog`, loads, and stores distinguish 64 bytes from 32. Missing rows stop cost estimation, so this lands with step 5. Start with published tables and refine on a quiet machine. Full 512-bit processors get a separate model. |
| 7 | **64-lane loops.** | Pass the target vector width to [Abreast](../../src/compiler/abreast.puck) instead of assuming 32 bytes, and run loop tails under a mask. |
| 8 | **Registers 16 to 31.** | Add EVEX.R', X, and V' to the encoder and decoder. Register places and 32-bit register sets must widen to 64 bits. Keep Zen 2 on 16 registers and forbid registers 16 to 31 on VEX-only instructions. |
| 9 | **Values in masks.** A third register class for per-lane booleans. | Use caller-saved `k1` to `k7` so blends consume comparisons directly. |
| 10 | **More instructions.** `vpmadd52luq`, `vpmadd52huq`, `vpermb`, `vpcompress`, `vpmullq`, `vgf2p8affineqb`, and `vpclmulqdq`. | Replaces the custom encoder in [limb products](limbs/Program.cs). |
| 11 | **Language types.** `u64x8` beside `u64x4`. | Separate decision once steps 1 to 10 stand. |

[Cpu](../../src/std/cpu.puck) and `Tier.UpperRuns` already require XCR0 bits 5,
6, and 7 so the OS saves masks and full wide registers. Before steps 8 and 9
use `zmm16` to `zmm31` or mask registers, document in [abi](../../spec/abi.md)
that calls may clobber them. `vzeroupper` leaves `zmm16` to `zmm31` intact, and
non-EVEX code cannot name them.
