# The current wave

The one plan the three machines work from
([work as one team](../../.claude/skills/orchestration/SKILL.md#work-as-one-team)).
The lead rewrites it at the start of each wave and pushes it; each lead
updates its own rows as work moves. Open work that outlives a wave lives in
[open items](open-items.md).

## Landing

Whatever has reached `origin` at a landing time lands together in one batch
on `lead/winter`. The lead sets the times when the wave starts.

## Items

The first three rows were meant to have landed before this wave; they go first.

| Item | Owner | Depends on | State |
|---|---|---|---|
| The withdrawal reset (`lane/withdrawal-door`'s unbuilt second commit; the hosted world admits no one until it is done) | an agent the lead briefs | nothing | started on the branch, unbuilt; its finished first commit has landed |
| `lane/dsl-defects`: one language decision first. The tip refuses a kind annotation (`: Fixed` is PUCK107, authors write `toFixed(...)`); the lane keeps `: Fixed` as the row's kind. Choose one, then land the lane's other compiler and printer fixes on it | an agent the lead briefs, after the lead rules | the ruling | conflicts in `worlds/standard/companion.puck`, `docs/reference/dsl.md` and the puck-dsl grammar reference |
| `lane/quiet-readings`: decided by the verb review | the verb-review agent | the verb review | one WIP commit |
| Adversarial review of the scene-proof generation change (a trust boundary) by a family other than its author's | Codex or Antigravity | nothing | landed, review owed |
| Admission facts' follow-ups: record and verify a tape with a remote peer joining, parking and resuming; restore a checkpoint holding a parked transferred peer; explain the `replay.drive` divergence `CrossingIdentityPrivacyLawTests.ADriveThatEndsRebindsAnOwnedSeatToTheLiveIdentity` logs at tick 0, or assert there is none; drop `WorldPeerEventEntry.Identity`, which `BodyIndex` and `Admission.Generation` derive | RTX 2060 | nothing | not started |
| Menu rules refused every tick: growing one row touches only that row ([hand-off](open-items.md#start-here), step 4) | lead | nothing | not started |
| The moon world as its own package, linked by the worlds that show it ([hand-off](open-items.md#start-here), step 4) | lead | nothing | not started |
| `puck` verb review: keep what the team uses, delete the rest with its docs and tests | an agent the lead briefs | nothing | not started |
| Azure validation run on `lead/winter`, then `main` | lead | nothing | held for a green run |
