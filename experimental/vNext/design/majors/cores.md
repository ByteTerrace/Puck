# One tick on several cores

**This page ends** when it stands in [`spec/plan.md`](../../spec/plan.md) and [`spec/abi.md`](../../spec/abi.md).

A tick runs on one core. Where the steps of a loop are free of each other they can run on any number, in any order, with the same bits.

**What to build**
- The compiler takes a free loop ([`Lower/Apart.cs`](lanes.md)) whose price is large enough to pay for the hand-over, makes its body a function of the module, `(context, from, to)`, and calls the host with it. The author writes nothing.
- The host hands ranges to its workers and returns when all are done. The one who calls works too, so one core alone is right as well. Workers are there from the start; nothing is made in a tick.
- Sums, least and greatest are gathered by range in a fixed order. For whole numbers any order gives the same; anything else is not free.

**Take care of:** a world that is itself on a worker; several worlds that tick at once; a fault inside a range (see the owner's decision of 08:12: only that world stops); saves at one instant; the longest tick that a plan is admitted by (it may count on one core only); random
draws (by number, not by order); what `puckc prices` says.

**Before that:** hand in the question for each of many bodies. Then this, and the fault that stays in its world after it.

**Measure:** the moths of Night Shift with 256 and with 4,096 on this PC and on the Deck: one, two, four cores.
