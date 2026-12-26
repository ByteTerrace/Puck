# Reading a machine code listing

From the root of the checkout, `puckc ask Bits.spread2 --code` shows the Zen 2 version.
`--upper` selects Zen 4. Name a specialization explicitly, as in
`puckc ask "Integers.align_up'u64" --code`. For a world function, add the world path.

A jump that names a table goes [one of many ways](../../../../spec/lang.md#many-ways-from-one-number). The table stands
at the end, with the place in the code for each number.

Instruction support alone does not predict cost.
See why [bit deposits and extracts](../../../../spec/pir.md#35-integers-of-128-bits-and-longer-ones)
expand on the baseline target. In [timing comparisons](../../../../spec/best.txt),
repeating inputs can train the branch predictor and hide misses.

The [budget model](../../../../spec/budget.md#2-the-plans-budget-section)
explains the estimates. See [compiler queries](../../../../src/puckc/README.md#what-a-program-uses)
for the limits of execution counts and constant annotations. For [parallel loops](../../../../spec/plan.md#loops-on-several-cores),
`puckc ask Module.function <world>` reports the grain or the reason the loop stays on one core.
