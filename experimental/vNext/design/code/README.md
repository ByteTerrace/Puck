# `puckc ask Module.function --code [--upper]`

Prints a standard function's machine code, for whoever judges speed: one instruction a line, in Intel syntax, with its latency and uops on
the core it is priced on, under the source statement it came from with that statement's usual cycles. Without `--upper` the code is the
low end's, as the price board compiles it, priced on Zen 2 (the Steam Deck); with it, the upper end's, priced on Zen 4 (the Steam Machine).

```text
puckc ask Bits.spread2 --code
puckc ask Zorder.key2 --code --upper          # pdep where the low end deposits by plain operations
puckc ask "Wholes.align_up'u64" --code        # a version of a function for several types; without it, the widest that fits 64 bits
```

## What is built

- **The printer** (`bootstrap/Compiler/X64/Listing.cs`) prints from `Instruction.Read`, the decoder the price model already uses, through
  its forms: each family the emitter picks among by a parameter (a condition, an operation of a group, a register, a width, a register or
  memory), generated whole, and a table of the rest. They were made by pairing each instruction of the node, the stub, the seven worlds and
  every x86/forms form with llvm-objdump 23.1's text at the same offset. A form neither has prints as its bytes.
- **The verb** (`bootstrap/Compiler/Products/CodeListing.cs`), wired into `puckc ask` as `--code`:
  - The first line names the end and its core, and gives the usual and longest prices on that core (`Prices.Priced`). The low end's code
    is the board's; the upper end's is compiled for `Tier.Upper` alone, with the std functions it calls written in.
  - With records, the second line gives calls a tick and the price a call by the worlds' replayed calls (`Usuals.Worlds`, compiled for the
    same end), so ns a tick. A function whose replay departs says so, and why.
  - Each recorded question and loop sits on its statement: asked, held, turns a run. They are found by marks relative to `CallRecords.Base`.
  - A loop of unknown length takes 100 turns in the statement cycles, and the header says so.
- **The law x86/printed:** every instruction of the node, the forms and each family the assembler makes prints by name, and the forms
  written out in bytes print as the SDM spells them. The verb lists Bits.spread2 for the low end, and Zorder.key2 with `pdep` for the upper
  end and without it for the low.

## Not built yet

- Units of each instruction (the model's `Places`) are not printed: latency, uops and holding cycles are.
- An import the upper end's code still calls is priced by its module's low-end code.

## The queue after this, in order

1. **Bitboards:** sliding attacks for the gallery's board games as std kernels, not a world. Magic multiplication on Zen 2, PEXT and a
   table on Zen 4 (the Deck's numbers forbid pdep and pext on Zen 2). Time both ends, and read them with this verb.
2. **Ternlog** (vpternlogd/q) as the first AVX-512 user of versions by capability, and bit-sliced Game of Life over u64x4 (zmm on Zen 4),
   its full adder as two ternlogs (0x96, 0xE8).
3. **Calibrating the Zen 4 core** on the Steam Machine (design/zen4). The board and best.txt get a column for each end.
4. **Records per feature class**, low and upper, where code chooses a path by processor (SHA today, deposit tomorrow); the law holds each
   class to its own.
