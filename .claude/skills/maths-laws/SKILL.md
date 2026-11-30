---
name: maths-laws
description: "Authors Puck.Maths.Tests laws: laws/*.json rows, LawRegistry bindings, oracles, legs, waivers, structural law completeness. Primitive choice: maths-usage."
---

# Writing a Puck.Maths law that bites

This skill owns authoring and validating `tests/Puck.Maths.Tests`. The suite's
code and tests are authoritative; reconcile its README, XML documentation and
this skill with them when they disagree. AGENTS.md lifts test requirements for
the refactoring campaign and holds the owner's suspended suite target; the
workflow below keeps any law a change does add structurally complete.

## What a law is for

- Write a law where running the change cannot show the behavior: an exact
  fixed-point result, a refusal or overflow boundary, a determinism property.
  A new public member is classified by a law or a precise waiver when the
  change needs one. Nothing checks the whole public surface yet, so this is a
  convention, never a landing check, while AGENTS.md lifts test requirements.
- Author at the `Default` tier. A Deep row that only draws more random
  operands from its Default sibling's domain adds no evidence and no line
  coverage; write one only for a domain Default cannot reach (the exhaustive
  edge cross product, a whole finite carrier, a longer ladder), and delete a
  mirror you touch that does not.
- Write no recorded artifact: the Maths coverage ratchet, its floor and every
  recorded register stay deleted (AGENTS.md, no recorded ledgers).
  Declaration/binding completeness and member references are checked against
  current LawRegistry data.

## Required workflow

1. Declare a law in two places and nowhere else: the declaration (id, tier,
   covered members, legs) as a JSON row in
   `tests/Puck.Maths.Tests/laws/<family>.json`, and one binding in
   `LawRegistry.cs` or its per-family partial (`ClaimCase`, `SweptCase`, or
   `Case(id, run)` for any other run). A bare `[Fact]` runs but credits no
   member to the structural completeness check and declares no leg. A declaration without a binding,
   or a binding without a declaration, fails
   `LawDeclarationTests.EveryDeclarationHasExactlyOneCase` by name.
2. Choose the cheapest honest tier by measured cost, not by whether the word
   "exhaustive" fits. `Exhaustive` holds full-carrier sweeps and expensive
   finite checks, which take their own basis rather than a
   `Domain` and never imply a full-carrier proof.
3. State the claim, subject, operand domain and evidence legs explicitly.
4. Instantiate the existing `Laws.cs` combinators and shared domains instead of
   re-implementing their loops.
5. Give the claim independent evidence. A second expression of the same
   implementation is not an oracle: reference arithmetic lives in `Oracles.cs`,
   computed in `BigInteger`, and never calls a `Puck.Maths` kernel.
6. Classify every affected public Maths member with a covering law (`Members`
   in its declaration) or a precise waiver (`Coverage.WaiverDeclarations`).
   `LawCompletenessTests` validates those references and waiver reasons without a
   baseline; declaration/binding parity lives in `LawDeclarationTests`.
7. **The mutation probe runs in your own worktree, never the shared tree.**
   When it is in doubt whether a new law can fail, mutate the kernel by one
   plausible line there and watch the law go red. Commit your work first,
   restore the kernel from that commit afterwards, and never hand-revert files
   in a shared tree. A lane makes the
   filtered run only when its brief names it ([Run a tier](#run-a-tier)).
   Alternatively run `puck laws prove <law> --fix <commit>` (`--file-list` for
   an uncommitted fix), which works in its own clone. `puck laws prove` selects
   a test class or method, and most laws are rows of the one `LawTests.Law`
   theory, so prove such a row with an exact mutation, failing at the intended
   assertion, and name the mutation in the commit.

Deleting a law removes its JSON row, binding and any oracle only it used.
Every run uses the same deterministic operand window; no counter is persisted.

## Run a tier

Only the lead runs a suite (AGENTS.md): a lane builds the test project, runs a
filtered law when its brief names one, and otherwise files the run as a
verification request. The whole Default run and the Deep and Exhaustive tiers
are the lead's batch pass.

```text
dotnet build tests/Puck.Maths.Tests/Puck.Maths.Tests.csproj -c Release -nodeReuse:false
dotnet test tests/Puck.Maths.Tests/Puck.Maths.Tests.csproj -c Release --no-build
```

`-nodeReuse:false` belongs to the build step only
([verification](../verification/SKILL.md#build-before-you-test)). The plain run is the
Default tier and includes the completeness and leg checks,
which only a run that includes the Default tier checks. Deep and Exhaustive
cases are explicit:
`--explicit on --filter-trait tier=<tier>`, and without `--explicit on` such a
filter selects no test. One law runs with
`--explicit on --filter-display-name '<law-id>*'`; the trailing wildcard is
required.

## Load the full reference selectively

Read [references/complete-reference.md](references/complete-reference.md) for
the exact `Case` shape and combinators, tier budgets, the leg taxonomy and its
markers (`ENVELOPE:`, `OWED:`, `MIRROR of`, `DOC GAP:`), oracle standards,
domain construction, coverage categories and waivers, claim-body rules, the
mutation procedure and deliberate-correction rules.

## Route adjacent work

| Skill | Use when |
|---|---|
| [`maths-usage`](../maths-usage/SKILL.md) | Selecting a Maths primitive, applying consumer determinism rules, or choosing which verification tier shows a change. |
| [`content-search`](../content-search/SKILL.md) | Finding law ids, declarations, member names or textual patterns across the suite. |
| [`symbol-analysis`](../symbol-analysis/SKILL.md) | Resolving semantic C# references, overloads, implementers or rename and deletion safety. |
| [`gaming-bricks`](../gaming-bricks/SKILL.md) | Verifying a Maths change that reaches emulator code and its dedicated batteries. |
| [`verification`](../verification/SKILL.md) | Builds, the CLI copy and checks beyond the law suite. |
