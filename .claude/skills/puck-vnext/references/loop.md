# Reading a machine code listing

From `experimental/vNext`, `puckc ask Bits.spread2 --code` shows the Zen 2 version.
`--upper` selects Zen 4. Name a specialization explicitly, as in
`puckc ask "Integers.align_up'u64" --code`. For a world function, add the world path.

Instruction support alone does not predict cost.
[Zen 2 implements `pdep` and `pext` in microcode](../../../../experimental/vNext/bootstrap/Compiler/X64/Tier.cs).
The upper target can use them directly. [Bits.lowest_bit](../../../../experimental/vNext/spec/best.txt)
illustrates another difference. The recorded latency of `blsi` was two cycles on the Deck
and one on the Steam Machine. Repeating 256 inputs on the latter trained the branch
predictor and hid misses on fresh data.

The [budget model](../../../../experimental/vNext/spec/budget.md#2-the-plans-budget-section)
explains the estimates. A constant printed beside an instruction matches by value.
It need not have supplied the bits. See [compiler queries](../../../../experimental/vNext/bootstrap/Compiler/README.md#what-a-program-uses)
for the limits of execution counts. For [parallel loops](../../../../experimental/vNext/spec/plan.md#loops-on-several-cores),
`puckc ask Module.function <world>` reports the grain or the reason the loop stays on one core.
