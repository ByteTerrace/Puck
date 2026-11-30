# A constraint planner for Puck state

Use one model to answer three questions: is this state legal, can we find a
legal state, and can we repair the last answer after an input changes? Keep
those questions independent of how the engine finds the answer. A faster
solver should not require an author to rewrite a game.

The initial finite compatibility transform proves the narrow path: compile
the domains and relations once, read live state by ordinal, solve within a
deterministic budget, check the completed assignment, and publish it through
the arena journal. Its compatibility tables are a starting point, not the
long-term authoring surface.

## Preserve the structure that makes a problem cheap

Keep `allDifferent`, reachability, and arithmetic bounds as distinct
operations in the constraint model. Do not turn them into opaque predicates
or pairwise comparisons before choosing a solver. A squad with independent
unit-to-position eligibility and additive cover and movement scores is a
weighted bipartite assignment. Use matching for it. If the author adds a
condition involving two units' selected positions, such as line of sight
between them, it is no longer that assignment problem. The planner should
explain why it chose a different plan rather than silently ignoring the
condition.

Keep lexicographic objectives explicit. “Most cover, then least movement”
does not mean “most cover minus movement.” Keep an overflow-checked bound
before packing objectives into one integer, or compare exact cost tuples.
Use stable named identities to break otherwise equal results. Do not call
a solver's incidental traversal order “lexicographic.”

`RuleBounds` already evaluates small correlated sets using
`RuleExpressions`, then falls back to an interval when it can. Reuse that
semantics boundary for pruning, but don't assume a bound is a constraint
proof: a possible absence, fault, wrap, saturation or rounded operation can
invalidate a symbolic rewrite. The verifier must use Puck's actual
expression semantics. A solver that always verifies its returned answers
can still be wrong if it prunes a valid case or falsely claims optimality.

## Make repair part of state, not a second scheduler

`RuleEvaluator` already tracks the versions of declared row and fact reads.
`ArenaSearch` already stamps inputs and checkpoints unfinished work. A
constraint job should use these contracts: record its actual dependencies,
dirty only the affected components, and open a short journal scope only
when there is a complete candidate to check and publish. Do not leave the
authoritative arena partially assigned across ticks.

Do not copy `ArenaSearch.ResolveStampRows` unchanged. It removes installed
jobs' output rows from the search stamps. If a maintained equipment model
reads the output of a maintained inventory model, that row must stay in the
equipment model's dependency set. Link the models in dependency order and
invalidate downstream only when the upstream result changes.

The effect of a stale result is different from budget exhaustion. An
unfinished search is unknown; a witness for a prior input is not a witness
for the current one. Keep the last assignment for display or as a warm
start, but do not certify it as current without rechecking it. For the
first reactive version, reject cycles between maintained outputs unless
one explicitly declared model owns the simultaneous solve.

## Prove the difference on a formation

Start with 16 units and 64 positions. A flexible unit prefers position 0
but can use position 1. A second unit can only use position 0. A greedy
assignment fails in that order; a matching assigns the flexible unit to 1
and the second unit to 0. If position 1 is then blocked, the two units have
only one available position between them. This is a small, inspectable
certificate of infeasibility, not a timed-out search.

Check initial assignment, one-edge repair, a no-op tick, stale input before
publication, and infeasibility. Pair small weighted fixtures with exhaustive
enumeration and record work counts as well as results. Compare cold solves
with repair on the exact same edits before setting a frame-time target. A
scene where the same constraints validate a manual placement, suggest an
automatic one, and repair it after the map changes proves more than three
separate solver demos.

## What the formation lab establishes

`WeightedAssignment` is the kernel selected by the `assignment` model in
`solveFinite`. The [formation lab](../../worlds/debug/labs/formation.puck)
uses one domain and cost model to check a manual placement, solve from
scratch, and repair after a tile is withdrawn. The kernel accepts independent
integer source-to-target costs; the lab's squads are its sources and its
tiles are its targets. Opening targets or replacing several targets
triggers a fresh solve. Constraints between selected targets receive a
compile diagnostic rather than silently dropping the constraint.

**Optimality.** Give every source a label `u` and every target a label `v`.
For each allowed edge require `u[i] + v[j] <= cost[i,j]`, and require every
target label to be nonpositive. The sum of all labels then bounds every
legal assignment's cost from below. When the assigned edges are tight
and unused targets have zero labels, the bound equals the assignment's
cost. The independent verifier checks that equality, the model and
current availability, and that the assignment is legal.

**Repair.** Closing an unused target removes no assigned edge. Closing an
occupied target removes one edge; the other assigned edges are still
tight, and the labels still satisfy every remaining edge. Find a shortest
alternating path from the displaced source to a free target. Unmatched forward
edges have reduced cost `cost[i,j] - u[i] - v[j]`; the reverse of a matched
edge costs zero. All are nonnegative. Capping each shortest-path distance
at the endpoint distance preserves the reduced-cost inequalities.
Updating the source and target labels by those capped distances makes the
path tight. Flipping the path restores a full assignment, with unused
target labels still zero. If no free target is reachable, the reachable
sources have fewer neighboring targets than sources, so no full assignment
exists.

**Replay.** The same optimum cost does not imply the same placement. The
warm path can choose different equally good targets from the cold path.
Here the matching and its labels are authoritative text state, not an
optional cache. Record the edit inputs and restore that state to repeat
the same path. Do not grant participants writes to the certificate slot.
On load the solver checks a certificate against the declared model before
reusing it. It checks current availability before publishing and commits
the positions, work readout and certificate together. If a solve fails,
the lab retains the last answer and leaves `formationSolvedOpen` unchanged;
consumers must compare it with `formationOpen` before treating those
positions as current.

This lab does not settle general constraint syntax, other specialized
models, async solving, or distributed scheduling.

## Counting and optimising over the same model

An author asks three things of one problem: is there a legal answer, which is
the best, and is there another that is equally good. Each is the same sum over
legal answers read in a different algebra. Legal is the Boolean one (some
answer exists). Best is min-plus or max-plus (the least or greatest total).
"Best, and how many reach it" is the pair of a value and a count: adding two
alternatives keeps the better value and adds the counts when the values tie,
and combining two independent parts adds their values and multiplies their
counts. Another equally good answer is the *k*-th of those, found by walking
the counts, which gives a deterministic choice for any index an author feeds
in, a seeded draw included. The question is whether each existing kernel can be
read in these algebras without becoming a second solver.

**Invariant.** A solve that reports a count or an index reads the same table
that produces its answer, and the answer it publishes is still checked by the
independent verifier (`ChoiceKnapsack.Satisfies`, `WeightedAssignment.Verify`)
before it reaches the arena. A count never gates an answer: the index selects
among answers the verifier then certifies.

**Knapsack: fits, built.** `ChoiceKnapsack.Solve` already fills a table of the
best value from each group on and each remaining capacity, a max-plus
dynamic programme. Carrying a second table of "how many choices reach this
value" through the same loop is the paired-value reading: the candidate visits
and the work units are unchanged, and each cell costs one extra saturating add
(`BinaryIntegerFunctions.AddSaturating`). Reading the answer back by counts
instead of taking the first match gives the *k*-th optimal choice in item order,
and index 0 is the lexicographically smallest, which is what the solver already
returned. The model exposes the count (`ties`) and the index (`variant`); the
table is shared rather than a second kernel. `ConstraintLabTests`
compares every capacity from 0 to 40, and every index and its wrap, against
complete enumeration. `Puck.Maths`' `Oracle` semiring materials
(`IExactSemiringMaterial`) were considered and left: they serve presented
algebras through virtual operations, and a two-array table is the form a hot
loop wants.

**Assignment: counting does not fit; turns to an alternative are built.**
`WeightedAssignment` is a primal-dual matching that never enumerates: its answer
is a matching and a set of labels, not a table over which a sum could carry a
count. The optimal assignments are exactly the matchings that use only tight
edges (reduced cost zero) of the certificate. Counting them is counting perfect
matchings of that subgraph, the permanent of a 0/1 matrix (Valiant, 1979), so
no lowering of the kernel gives it. Within the lab's limit of 16 sources it can
be done by a dynamic programme over subsets of sources, `2^16` states per target,
which is a different kernel with its own price, not a reading of this one. Another
equally good assignment is cheaper: it exists exactly when the tight subgraph has
an alternating cycle, or an alternating path from a placed source to a free
target whose label is zero. First-found turns form a deterministic sequence, not
a ranking, so "the *k*-th equally good assignment" has no meaning without the
subset count. The model is honest about that: `variant` is a number of turns
(`WeightedAssignment.Turn`), each a breadth-first search over tight edges that
starts from the next source in turn, and `alternatives` reports whether any turn
exists. The checkpoint keeps the solver's own answer, so repair always starts
from one certificate.

**Compatibility: counting fits as exhaustion and is built; best has no model.**
`FiniteConstraintPlan.Solve` propagates and searches for the first solution.
Propagation preserves the solution set, so letting the search continue past a
leaf and add one counts them exactly, in the same work units, with the budget
returning "at least n" instead of a count when it runs out. That changes the
search's leaf action, not its structure, and it can cost exponentially more than
the first-answer solve, so it sits behind its own budget
(`FiniteConstraintPlan.Count`, the `count` block of `solveFinite`, which the
seating lab reports). "Best" needs an objective, and this model has none: it
takes no cost per value. Adding unary costs per unknown value turns the search
into branch and bound over the same propagation, which is a model addition to
decide with an author who has the problem, not a lowering of the present one.

**Mechanical checks.** Knapsack: the `ConstraintLabTests` loadout law (ties and
every index against enumeration) and `FiniteConstraintLawTests`. The assignment's
turns and the compatibility count were checked by running them: the turns
against enumerated optima of the formation costs (a unique optimum reports no
alternative, the mask with two optima turns through both), the count against
the chromatic polynomial of rings and the seating lab's enumerated counts.

**Evidence.** The headless `WorldServer` probe drives the authored rule
through `Advance`. It encodes and decodes a real authority checkpoint,
replays the edit on a fresh server, and checks the resulting authority
hash. The same-rule timing comparison changes only whether the initial
snapshot holds the saved certificate. It alternates order over 120
measured pairs after 24 warm-up pairs. The measured tick includes
processing the two console writes, checking the result, and committing
the rule, but excludes setup and checkpoint restoration. The small lab
does three times less solver work and shows essentially no tick-time win.
A dense 16-source, 64-target example shows a tick-time improvement on the
test host. The archived probe and raw counts accompany the handoff;
neither result is a claim about rendering, Steam Deck, or the wider MMO.
