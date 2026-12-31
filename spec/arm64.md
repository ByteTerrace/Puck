# ARM64

The second processor that Puck makes machine code for. This page says what the code of it keeps to, and how it is tried
on a machine that does not have it. What a program does is the same on both processors: a result is what
[PIR](pir.md) and [arithmetic](arithmetic.md) say, and never what an instruction happens to do.

Arm ARM is the Arm Architecture Reference Manual for A-profile architecture, DDI 0487, and AAPCS64 the Procedure Call
Standard for the Arm 64-bit Architecture.

## 1. The target

There is one target, `arm64`: Armv8.0-A in AArch64 with floating point, Advanced SIMD and the CRC32 instructions, on
which [`hash`](arithmetic.md#3-integers) rests. It has no upper form as x86-64 has. An atomic step is a pair of
exclusive instructions, and one instruction only where a target says that it has FEAT_LSE, which this one does not.

## 2. Frames and calls

| Rule | On ARM64 |
|---|---|
| Arguments | where AAPCS64 has scalars: whole numbers and pointers in `x0` to `x7`, `float32` in `v0` to `v7`, further ones in slots of 8 bytes on the stack (AAPCS64 6.8.2, C.1, C.9, C.14) |
| Results | in `x0` to `x7` and `v0` to `v7`, further ones in slots of the caller above those of the arguments |
| Kept by the called function | `x19` to `x28`, `x29` and `sp`. No vector register is kept between functions of Puck. |
| `x18` | never named: it is the system's |
| Scratch | `x8`, `x13` to `x17` and `v29` to `v31` are the encoder's. `x16` takes the address of a slot or another place that no one instruction reaches, so it holds nothing across a load or a store: an address that is held across one is in `x17`. |
| Stack | `sp` is a multiple of 16 always (AAPCS64 6.4.5.1). The record of a frame, the caller's `x29` and the return address, is its lowest 16 bytes. A frame of 4096 bytes or more touches each page downwards before `sp` moves. A frame of 16 MiB or more is refused (`R008`). |
| Code of others | A thunk extends narrow arguments and results, which AAPCS64 leaves open (6.8.2). Around a call from outside it keeps the low halves of `v8` to `v15` and has `FPCR` be 0 (6.1.2). |
| Reach | Code is position-independent. A call reaches 128 MiB. A jump by a condition that does not reach becomes the opposite condition over a `b` (Arm ARM C1.3.2): `b.cond`, `cbz` and `cbnz` reach 1 MiB, `tbz` and `tbnz` 32 KiB. `adrp` reaches 4 GiB of pages, with an `add` or a load for the bytes below a page. A load or a store reaches 4095 times its size above its base, or from 256 bytes below it to 255 above it, and else takes its address in `x16` first. |

## 3. Words that threads share

Each atomic step is acquire and release, `load_acquire` is `ldar` and `store_release` is `stlr`
([PIR §3.4](pir.md#34-words-that-threads-share)). Without FEAT_LSE a step is `ldaxr`, arithmetic on registers alone,
`stlxr`, a jump back where that did not store, and `dmb ish`, which makes the pair the full barrier that one atomic
instruction is. A compare that finds another value writes nothing and only acquires.

## 4. Where the processors differ

| What | On ARM64 |
|---|---|
| Division by zero, and the least number by -1 | Neither faults by itself (Arm ARM C3.7.10.2), so where code can get there a jump leads to `udf #2`. |
| A fault of the program | `udf #1`, and behind it 4 bytes with the distance to the text, or 0 where `x16` has its address |
| A rotation to the left | a rotation to the right by the negated count: there is no other |
| What asks `cpuid` or `XCR0` | reads zeros, so it takes its way without what they would tell of |
| Counters 1 and 2 of [PIR §3.6](pir.md#36-steps-not-every-processor-has) | are not there: a read of one is `udf #0` |

## 5. Vectors

A register of Advanced SIMD has 16 bytes. A vector of 32 bytes is two values, the low half first, and each step is made
once on each. A step takes a few instructions for each lane at most, whatever its numbers are.

## 6. How the code is tried

`puckc check --arm64` runs every block as ARM64 code on the machine that builds, beside the interpreter and the machine
code of that machine. Its program is linked for Linux, and [the reader](../src/compiler/native/arm64/arm64_reader.puck)
runs it one instruction after the other, from the manual, by the table that wrote it. So it needs no emulator and no
device.

- A block has the time that it has as machine code: ten seconds for one input, and half an hour for all. The reader
  takes some hundred instructions for one, so a block that it does not finish does not fail, as what another part of a
  check does not judge does not fail one. `check` then does not say that all checks passed: it names the first five such
  blocks and says how many there are.
- Each load and store is held against the code, which is only read, the data of the program, the stack of the call, the
  frame and the pages of the views. An access outside of these, an instruction that the reader does not know and a jump
  out of the code are faults that name the instruction and its place.
- Functions of the system are not bound, so a call of one is a fault, as in the machine code that `check` runs.
- It runs one thread, and an exclusive pair always stores. So it shows no race, no missing barrier or order, no fault
  in the loop behind a store that fails, and no address that has to be aligned and is not.
- A wrong bit in the table shows as a wrong result. A wrong belief about an instruction that the writer and the reader
  share does not. That takes a processor or an emulator: `check --arm64 <program>` has the blocks run as a program of
  Linux by the program that is named.

`puckc ask <function> --code --arm64` shows the code of a function.

## 7. What is not there

| Missing | What stands in |
|---|---|
| The carry-less product | 64 turns that each cost the same, by `csel` and no jump |
| Steps for SHA | rounds in general registers, in the same time whatever the words are |
| AES where the processor has no cryptography extension | Nothing: the steps of PIR for AES are `aese`, `aesd` and the mixing of columns, so a program asks before it takes them. |
