# Reading a machine code listing

From `experimental/vNext`, `puckc ask Bits.spread2 --code` shows the Zen 2 version.
`--upper` selects Zen 4. Name a specialization explicitly, as in
`puckc ask "Integers.align_up'u64" --code`. For a world function, add the world path.

Instruction support alone does not predict cost.
[Zen 2 implements `pdep` and `pext` in microcode](../../../../experimental/vNext/bootstrap/Compiler/X64/Tier.cs).
For the Deck, [Rows.Deposited](../../../../experimental/vNext/bootstrap/Compiler/Lower/Rows.cs)
expands these into simpler operations. The upper target can use them directly.

For [Bits.lowest_bit](../../../../experimental/vNext/spec/best.txt), the Deck ran `blsi`
in two cycles and the Steam Machine in one. The Deck favored `neg` followed by
`and`. On the Steam Machine, repeating 256 inputs trained the branch predictor
and hid misses that fresh inputs exposed.

The [budget model](../../../../experimental/vNext/spec/budget.md#2-the-plans-budget-section)
explains the estimates. A constant printed beside an instruction matches by value.
It need not have supplied the bits. See [compiler queries](../../../../experimental/vNext/bootstrap/Compiler/README.md#what-a-program-uses)
for the limits of execution counts. For [parallel loops](../../../../experimental/vNext/spec/plan.md#loops-on-several-cores),
`puckc ask Module.function <world>` reports the grain or the reason the loop stays on one core.
