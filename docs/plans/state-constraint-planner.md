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
