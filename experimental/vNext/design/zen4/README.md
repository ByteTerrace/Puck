# Zen 4 timing

Use dependency chains for latency and independent operations for throughput.
Keep operand width, memory operands and the dependent input fixed when
comparing [EVEX forms](evex/Program.cs). [Pipe probes](pipes.py) test which
instructions contend for the same units.

[The model law](../../bootstrap/Laws/ModelLaws.cs) prints the single `add`
beside `mulx` for information. Queue placement can change that pairing even
when the individual instruction costs agree. Keep this distinction when
comparing the [upper target](../../bootstrap/Compiler/X64/Zen4.cs) with
[baseline prices](../../spec/budget.md).

[Limb products](limbs/Program.cs) time whole products of n words by `mulx` and by
`vpmadd52` in 256 and 512 bits, cutting and joining included ([times](limbs.txt)).
Each product is checked against `BigInteger`. The times were taken on a busy PC, a Zen 4
that does 512 bits in two halves, and decide nothing: take them again on a calm machine.
All three are rows or columns without Karatsuba's trick.

## 512 bits

The upper target supports AVX-512 as a standard, for processors to come as much as for
Zen 4, and vectors of 64 bytes are a full part of it beside those of 32. Zen 2 keeps its
code. This is what the compiler needs for them, in order. Each step needs the ones before
it and brings a check of every new lowering against a second way to the same result, on
this processor. No step waits for a time.

| | Step | What there is, and what is missing |
|---|---|---|
| 1 | **Instructions on 64 bytes.** The [table](../../src/compiler/instructions.puck) has EVEX for every instruction that the compiler uses on 32 bytes and that AVX-512 has without a mask | Done, with registers 0 to 15. [Halves](../../bootstrap/Compiler/Products/Halves.cs) runs each beside its form of 32 bytes on both halves, in `puckc seed` |
| 2 | **Masks.** Registers `k0` to `k7` as operands, `{k}` and `{z}`, `kmov` and `kortest`, comparisons into masks, blends by masks | [Forms](../../src/compiler/forms.puck) compares into vectors, blends with `vpblendvb`, `vpblendw` and `vpblendd`, and reads bits with `vpmovmskb` and `vptest`. None of these has 64 bytes. Until a value can live in a mask, a form takes `k1` for itself |
| 3 | **Values of 64 bytes in PIR.** `u8x64`, `u16x32`, `u32x16` and `u64x8` | 32 bytes stand in the [Verifier](../../src/compiler/verifier.puck), the [text](../../src/compiler/pir_text.puck), `Evaluator.most_lanes`, both interpreters and `PType.Full`. `lanes.bits` gives 32 bits and needs 64. The interpreter is the second way for steps 4 to 7 |
| 4 | **Places of 64 bytes.** A shape of 8 slots, a spot for it, moves, and the slots that a copy parks a register in | [Notes](../../src/compiler/notes.puck) has spots of 8, 16 and 32 bytes, and `Registers.park_slots` counts 4 for a vector. `rsp` is a multiple of 16, so `vmovdqu64` spills right as it is. To keep a slot in one cache line, the frame rounds `rsp` down to 64: `rbp` finds the caller's part, and the Windows unwind codes then have to name `rbp` too. Vector constants already lie on multiples of their size |
| 5 | **Forms of 64 bytes.** A third text for each `Operations.Vector` | The kind of a lane tells 16 bytes (`u32`) from 32 (`i32` and the others), which leaves no way to say 64: an operation needs its length. A complement is one `vpternlog`. The least and greatest `u64` are one instruction, where 32 bytes take six |
| 6 | **Costs.** [Zen4.cs](../../bootstrap/Compiler/X64/Zen4.cs) for each new form | Only `vpternlog`, loads and stores tell 64 bytes from 32. An opcode without a row ends the estimate, so this comes with step 5. The numbers come from published tables, and are ours only after calm runs. A processor with full 512-bit units gets a model of its own |
| 7 | **Loops of 64 lanes.** `Tier.Upper.Width` is 64 | [Abreast](../../src/compiler/abreast.puck) writes 32 bytes into its lanes and is not told the target. It has to take the length, which its caller asks for (`Asking.Width`), and the rest of a loop may then run under a mask |
| 8 | **Registers 16 to 31.** | EVEX.R', X and V' in the encoder and the reader. A place is one byte in which 32 means memory, and sets of registers are 32 bits, 16 of them for vectors: they need 64. Zen 2 keeps 16. A step whose instructions have VEX alone must not get one of them |
| 9 | **Values in masks.** A third kind of register for a truth of each lane | `k1` to `k7`, which a call may change. Blends then take the comparison as it is |
| 10 | **More instructions.** `vpmadd52luq` and `vpmadd52huq`, `vpermb`, `vpcompress`, `vpmullq`, `vgf2p8affineqb`, `vpclmulqdq` | The [limb products](limbs/Program.cs) run IFMA beside `BigInteger` with an encoder of their own, which this replaces |
| 11 | **The language.** `u64x8` beside `u64x4` | A decision of its own, once the rest stands |

Two parts need nothing. A processor counts as the upper target only if the system saves
the masks and all of the wide registers (XCR0 bits 5, 6 and 7), which
[Cpu](../../src/std/cpu.puck) and `Tier.UpperRuns` both ask. A call may
change every vector register ([abi](../../spec/abi.md)). That page has to say so of `zmm16` to
`zmm31` and of the masks before steps 8 and 9 use them. `vzeroupper` leaves those 16 as
they are, and no code without EVEX names them.
