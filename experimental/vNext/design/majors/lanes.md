# Loops that work on several elements at once

**This page ends** when it stands in [`spec/pir.md`](../../spec/pir.md) and `front/formulas` holds it.

A loop over 256 moths runs 256 times. The checker has already proved what other compilers must guess: every index is inside, a declared range holds, integer sums are exact, two fields of state do not overlap.

**What to build**
1. `Lower/Apart.cs`: what the steps of one loop touch, and whether two steps can meet. Its answer (free of each other; free but for these sums, least and greatest; not free, because of this line) is used here and for [cores](cores.md), so settle its form with `two-worlds` in your
   paper.
2. A pass over PIR that runs a free loop in lanes with a rest: arithmetic, comparisons, `min`, `max`, `clamp`, selections in place of small branches, loads and stores side by side, sums of whole numbers. First what the Deck has (AVX2: eight u32, four u64), with a width that
   [the upper end](ends.md) can double.
3. A price that decides: only where `Cost.cs` says that it wins, setup and rest included.

**Honest limits.** `fixed64` products need 128 bits, and there are no lanes for that on Zen 2; where they dominate, say so and leave the loop. Structs in a row need their members gathered: measure whether that wins, and write down what a layout by columns would give, without building it.

**Take care of:** a loop that ends early; an order of refusals and faults; `bound` and `ends`; draws; what the interpreter runs (the loop as written, so that it judges); code size; the time of compiling.

**Measure:** the light of the tutorial's cave and of Night Shift, `Bytes`, `Crowds.build`, the obstacles of the pinball table. Time on the machine, not only the model.
