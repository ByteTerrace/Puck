# Constraint-oriented Puck: evidence and engineering handoff

## Thesis and what would disprove it

Authors should declare legal outcomes and preferences. Puck should keep
enough of the problem's structure to choose an exact algorithm, apply its
answer through the rule journal, and reproduce it after restoring an
authority checkpoint. A general search engine is a fallback, not the
default. The thesis fails for a model if specialization silently changes
its legal outcomes, if a work limit becomes an infeasibility verdict, or
if the presence of a non-authoritative cache changes the published answer.
Whether it saves time is a separate, workload-dependent claim.

## What is implemented

One `solveFinite` effect compiles to three plans. Binary compatibility
uses domain propagation and bounded search. The
[formation lab](../../worlds/debug/labs/formation.puck) uses weighted
assignment (matching) for fixed eligibility and additive target costs with
distinct destinations. The [loadout lab](../../worlds/debug/labs/loadout.puck)
uses the multiple-choice knapsack (capacity dynamic programming) for one pick
per group, independent weights and scores, and a shared weight limit. Each
specialized plan also checks
manual choices. Mixed models and additional coupled relations receive
diagnostics. The author currently supplies the model shape explicitly;
the compiler does not infer it from arbitrary predicates.

The assignment [proof](state-constraint-planner.md) bounds the cost of all
legal assignments with dual labels. Its matching certificate is now
stored in a `ruleOwned` row. The world compiler requires that designation,
and the mutation doors refuse external cell edits, row replacement and
removal, and externally submitted transforms. The lab publishes separate
authoritative positions and an applied mask. Its manual slots are inputs,
not edits to the published assignment. After a refused solve, positions
remain valid only for the retained applied mask.

## Proof for the second model

Let `F(group, capacity)` be the best score obtainable from the remaining
groups with at most that capacity. After the last group its score is zero.
At any other group, try each eligible item that fits, add its value to
`F(nextGroup, capacity - itemWeight)`, and take the maximum of the feasible
branches. If there are no feasible branches, that entry is impossible.
Every legal choice starts with exactly one of those items. Induction over
the groups proves that the table contains the global optimum, including
negative values and zero-weight items. Reconstruction tests eligible items
in ordinal order and takes the first that attains the stored optimum,
giving a unique lexicographic answer for equal scores.

The table uses `(groups + 1) × (capacity + 1)` entries and work proportional
to `(capacity + 1) × sum(eligible items per group)`, plus reconstruction.
This is a bounded integer-capacity backend, not a general polynomial-time
optimizer. The compiler forbids negative weights and extra pairwise
coupling. Work exhaustion refuses the firing without interpreting the
partial search as a proof. The authored test compares all 21 capacities
against complete enumeration; the independent oracle varies the model,
eligibility, weights, and signed values.

## .NET implementation checks

The compiler resolves and validates storage before execution. None of the
three kernels looks up names on its inner loop. The knapsack refuses an
insufficient table-fill budget before borrowing scratch. At the 16-group,
1024-capacity shape limit the logical table is 17,425 `long` entries; the
arena retains the reusable backing buffer. The knapsack kernel explicitly
initializes its terminal row, so earlier workspace contents cannot change
the answer. The matching kernel settles vertices by a dense scan over at most 128
distances held on the stack, so an augmentation allocates nothing, and it
keeps the last checkpoint it decoded so a firing that reads back its own
certificate does not parse it again. The fixed-size
certificate rejects out-of-range labels before arithmetic and fits the
1024-character text slot: at most 888 base64 characters for a 16-by-64 plan.

All numeric publication uses the same checked arena-write helper. An
unchanged slot is not written, and a clamped or refused output causes the
surrounding journal scope to rewind. The two authored lab documents
round-trip through the decompiler without losing their solver shape or
write ownership. No dependency was added and no analyzer was disabled.
These checks do not substitute for Native AOT publication or hardware
profiling of the complete product.

## Release gates

1. **Authority:** Keep certificate, optimized output and applied-mask rows
   rule-owned. Preserve the denial laws when adding another write path.
   A privileged change to authored world definitions is outside the player
   trust boundary. If future changes introduce asynchronous solving,
   bind every proposal to the versions of every input it used and recheck
   those versions before publishing.
2. **Replay and model evolution:** Require identical authoritative state
   hashes on saved-input replay and a fresh process restoring the checkpoint.
   The matching plan replays its retained certificate, not a warm-cache
   guess. Do not change the cold/warm selection policy based on local timing
   where it can change which optimum is published. The knapsack already has
   history-independent tie-breaking. Define checkpoint compatibility
   before changing the serialized format or cost semantics.
3. **Target performance:** Run the included same-rule probe first, then
   repeat the paired comparison in a representative scene on actual target
   hardware. Pin commit, runtime, device mode, scene, inputs, render scale
   and tick rate. Warm up before measurement; alternate pair order. Record
   p50, p95, p99, missed tick deadlines, allocations and the solver counters.
   Include unchanged inputs, one occupied tile closure, broad closures or
   openings, infeasibility and work exhaustion. Compare equivalent scores
   and include verification and commit. Treat no repeatable tail-latency
   improvement as a reason not to promise a game-wide speedup.
4. **Language before commitment:** Extend the typed constraint model only
   after another independent workload forces a useful common representation.
   Preserve kinds, objective order and dependencies. Require a compiler
   explanation and a test that changes a qualifying model into a
   non-qualifying one. Keep arbitrary symbolic inference, dynamic costs
   and generalized incremental solving out of the shipped claim until
   they have separate correctness and load evidence.

The archived probe runs the actual headless server and includes checkpoint
restore and edit replay. It is not a rendered Steam Deck or Steam Machine
test and does not measure a production world's frame time.

## Results on the proof host

Both labs and the generated schema validate, and all 14 focused tests
pass. The headless probe reproduced the authority hash after restoring a
serialized checkpoint and applying the same edit. The ownership probe
refused a seat's direct write with an explicit edit grant, as well as six
submitted cell, row, transform and batch forms. The batch's other write
was also unchanged. The knapsack oracle agreed with exhaustive enumeration
on 2,048 independently generated cases, including 564 infeasible cases.
It also measured zero managed bytes across 4,096 warmed kernel calls
with reused scratch, not across the whole tick.

On the dense headless fixture, repair used 145 versus 2,584 solver
operations and measured 366.5 versus 395.8 microseconds at the median.
At p95 the order reversed: 1,304.5 versus 706.6 microseconds. The small
fixture had no useful median win. These are exploratory host measurements
from 120 pairs per fixture. The tail reversal is a reason to keep the
target-hardware gate open, not evidence of a particular cause. Do not
promote the repair path on the median or the solver work count alone.
