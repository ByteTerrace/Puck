# Reading a machine code listing

From the root of the checkout, `puckc ask Bits.spread2 --code` shows the Zen 2 version,
as a program has it: behind the passes, with what was put into it.
`--isa upper` selects Zen 4. A function that leaves a type or a number open has a listing for each copy
that a test, a `workload` or a world's module calls, under what it was made for. For a world's copy, add the world path.

A jump that names a table goes [one of many ways](../../../../spec/lang.md#many-ways-from-one-number). The table stands
at the end, with the place in the code for each number.

Instruction support alone does not predict cost.
See why [bit deposits and extracts](../../../../spec/pir.md#35-integers-of-128-bits-and-longer-ones)
expand on the baseline target. In [timing comparisons](../../../../spec/best.txt),
repeating inputs can train the branch predictor and hide misses.

The [budget model](../../../../spec/budget.md#2-the-plans-budget-section)
explains the estimates. See [compiler queries](../../../../src/puckc/README.md#what-a-program-uses)
for the limits of execution counts and constant annotations.
