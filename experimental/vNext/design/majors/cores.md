# One tick on several cores

**This page ends** when what is open below is built or dropped. What stands is in [`spec/plan.md`](../../spec/plan.md#loops-on-several-cores),
[`spec/abi.md`](../../spec/abi.md#8-a-loop-on-several-cores) and [`spec/pir.md`](../../spec/pir.md#38-steps-on-several-cores).

## Open

- **A fault that stays in its world.** `Faults` in the stub already ends a call without ending the process, for each range of a loop. The tick of a world becomes such a
  call as well, and `Team.split` then hands the fault of its earliest range to that call instead of ending the process.
- **Whole instances.** Two module instances whose ticks touch nothing of each other are free as a whole. The schedule would hand them out as it does ranges.

## All decide, then it is applied

Not to be built now. Two things in one tick: the first in the loop takes the gem, and one who is struck down cannot strike back. What is wanted is that all decide on the
same state, that it is applied after that, and that ties are drawn. A loop written so is free by itself. Today an author writes the two halves by hand, as `Moths.steer` does
with `next`. One word could say it:

```puck
for i in 0..count at once {
  if gem.taken_by == none and near(a = fighters[i].at, b = gem.at) { gem.taken_by = i }
}
```

- Inside, a place that the loop writes reads as it was before the loop. What a step writes is seen after the last step.
- If two steps write one place, the author says who wins, for example `gem.taken_by = i by next(draws)` for the least draw, and by step on a tie. Without a rule it is an error
  that names both writes.
- The compiler keeps the old value of a place only where a step reads what another one may write. That is what [Apart](../../bootstrap/Compiler/Lower/Apart.cs) finds out now.
