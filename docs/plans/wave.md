# The current wave

The one plan the three machines work from
([work as one team](../../.claude/skills/orchestration/SKILL.md#work-as-one-team)).
The lead rewrites it at the start of each wave and pushes it; each lead
updates its own rows as work moves. Open work that outlives a wave lives in
[open items](open-items.md).

## What this wave achieves

By its end:

1. **The ship path is green.** `lead/winter` passes the Azure validation run,
   goes to `main`, and deploys, and a partner's clean player install of the
   official world runs both alone and joined to the hosted authority.
2. **A remote seat plays.** A seat on the Steam Machine joins the lead
   machine's gallery authority and plays as a local seat does, its admission
   safe because the withdrawal reset is built.
3. **The moon is a world of its own.** A moon package exists, and a world
   other than the gallery links it and shows it, the first real cross-world
   composition built from modules.

Everything else in this file serves one of those, or is leftover work that
runs only on a slot no goal item can use. A finding that serves none goes to
[open items](open-items.md), not into this wave.

## Each machine's first moves

Every lead starts these from the rows below without waiting to be briefed,
and reports at the first landing window.

- **Lead machine:** read the result of the Azure release run started on the
  final tip; fix what is red and push to `main` when it is green. Then the
  menu-rules fix and the moon package.
- **Steam Machine:** the withdrawal reset, then a remote seat joined to the
  lead's gallery authority.
- **RTX 2060:** land `p2060/release-shipment-ci` against the release item,
  then the official world's clean player install against the hosted
  authority, then the admission-facts follow-ups.

## Landing

Whatever has reached `origin` at a landing time lands together in one batch
on `lead/winter`. The lead names the times in its first message of the wave.

## Items

| Goal | Item | Owner | Depends on | State |
|---|---|---|---|---|
| 1 | Azure validation run on `lead/winter`, then `main`. The release run was started on the final tip; the run before it failed on an earlier commit, at its test shards and its missing cache sets | lead | nothing | read the run first |
| 1 | `p2060/release-shipment-ci` ("the release ships the packages its entry reads, not the whole worlds tree") looks like the fix for [the host release shipping only the official package](open-items.md#the-release). Check it against that item and land it | RTX 2060 | nothing | pushed, unreported |
| 1 | The official world's clean player install, run alone and against the hosted authority | RTX 2060 | a green deploy | not started |
| 2 | The withdrawal reset (`lane/withdrawal-door`'s unbuilt second commit; the hosted world admits no one until it is done) | Steam Machine | nothing | started on the branch; its finished first commit has landed |
| 2 | A seat on the Steam Machine joins the lead's gallery authority and plays as a local seat does | Steam Machine, with the lead's authority | the withdrawal reset | not started |
| 2 | Admission facts' follow-ups: record and verify a tape with a remote peer joining, parking and resuming; restore a checkpoint holding a parked transferred peer; explain the `replay.drive` divergence `CrossingIdentityPrivacyLawTests.ADriveThatEndsRebindsAnOwnedSeatToTheLiveIdentity` logs at tick 0, or assert there is none; drop `WorldPeerEventEntry.Identity`, which `BodyIndex` and `Admission.Generation` derive | RTX 2060 | nothing | not started |
| 2 | Adversarial review of the scene-proof generation change (a trust boundary) by a family other than its author's | Codex or Antigravity on the lead machine | nothing | landed, review owed |
| 3 | The moon world as its own package, linked by a world other than the gallery ([hand-off](open-items.md#start-here), step 4) | lead | nothing | not started |
| all | Menu rules refused every tick in the gallery: growing one row touches only that row ([hand-off](open-items.md#start-here), step 4) | lead | nothing | not started |
| all | The gallery's missed refreshes: frames of 33 ms at about 3.5 ms of work, read without the quiet lease, so no verdict. Read again in the first quiet window | lead | a quiet window | owed |
| leftover | `lane/dsl-defects`: the tip refuses a kind annotation (`: Fixed` is PUCK107; authors write `toFixed(...)`), and the lane keeps `: Fixed` as the row's kind. Once the language question is ruled, land the lane's other compiler and printer fixes on it | an agent the lead briefs | the ruling | conflicts in `worlds/standard/companion.puck`, `docs/reference/dsl.md` and the puck-dsl grammar reference |
| leftover | `puck` verb review: keep what the team uses, delete the rest with its docs and tests; it decides `lane/quiet-readings` too | an agent the lead briefs | nothing | not started |
| leftover | `lane/idle-work` (a bench round handed back before this wave): land it or delete it with the owner's word | lead | nothing | not started |
| later | Expand the Sudoku lab (`worlds/debug/labs/sudoku.puck`, rules only so far, its 7 verdicts passing) into a played table | lead | the owner says how | committed as a probe |
