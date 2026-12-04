# The current wave

The one plan the three machines work from
([work as one team](../../.claude/skills/orchestration/SKILL.md#work-as-one-team)).
The lead rewrites it at the start of each wave and pushes it; each lead
updates its own rows as work moves. Open work that outlives a wave lives in
[open items](open-items.md). The focus it serves is AGENTS.md's four areas:
networking, cross-world composition, the `.puck` language, and general
health.

## What this wave achieves

By its end:

1. **The ship path is green** (networking). `lead/winter` passes the Azure
   validation run, deploys, and goes to `main`, and a partner's clean player
   install of the official world runs both alone and joined to the hosted
   authority.
2. **A remote seat plays** (networking). A seat on the Steam Machine joins
   the lead machine's gallery authority and plays as a local seat does, its
   admission safe because the withdrawal reset is built.
3. **The moon is a world of its own** (cross-world composition). A moon
   package exists, and a world other than the gallery links it and shows it.
4. **A row's kind reads as authors write it** (the language). `table x:
   Fixed` and `toFixed(...)` both lower to one form, with only a
   contradiction refused, and `lane/dsl-defects`' other fixes land on that
   rule.

A finding that serves none of these is fixed at its cause if it is a flaw
(general health), or goes to [open items](open-items.md).

## Each machine's first moves

Every lead starts these from the rows below without waiting to be briefed,
and reports at the first landing window. Only the lead merges into
`lead/winter`; a partner pushes its branch and says so.

- **Lead machine:** read the Azure release run on the final tip, fix what is
  red, and deploy. Then the menu-rules fix, the moon package and the
  language rule, with at least one Codex and one Antigravity lane whenever
  there is coding work.
- **Steam Machine:** the withdrawal reset, then a remote seat joined to the
  lead's gallery authority, then the admission-facts follow-ups.
- **RTX 2060:** check `p2060/release-shipment-ci` against the release item
  and push it for landing, then the official world's clean player install
  against the hosted authority.

## Landing

Whatever has reached `origin` at a landing time lands together in one batch
on `lead/winter`. Windows open every three hours on US Central time, starting at
03:00 (03:00, 06:00, 09:00 and so on).

## Items

| Goal | Item | Owner | Depends on | State |
|---|---|---|---|---|
| 1 | Azure validation run on `lead/winter`, then a deploy and `main`. Run 47255448394's red jobs (the app bundle's `npm audit`, the contracts and branding job, the AGB render floors) are on `lane/release-red`, a Codex lane; the lead produces the player channel's mesh cache sets before pushing `main` | lead, with a Codex lane | nothing | the fix lane is running |
| 1 | `p2060/release-shipment-ci` ("the release ships the packages its entry reads, not the whole worlds tree") looks like the fix for [the host release shipping only the official package](open-items.md#the-release). It fixes only the CI half; the 2060 adds the `WorldHostCommand` half (plan the host release from `WorldShipment.Of`, lay it out as `worlds/<package>/`) on the same branch and pushes once; the lead lands it | RTX 2060 | nothing | checked, both halves at go |
| 1 | The official world's clean player install, run alone and against the hosted authority | RTX 2060 | a green deploy | not started |
| 2 | The withdrawal reset (`lane/withdrawal-door`'s unbuilt second commit; the hosted world admits no one until it is done) | Steam Machine | nothing | started on the branch; its finished first commit has landed |
| 2 | A seat on the Steam Machine joins the lead's gallery authority and plays as a local seat does | Steam Machine | the withdrawal reset | not started |
| 2 | Admission facts' follow-ups: record and verify a tape with a remote peer joining, parking and resuming; restore a checkpoint holding a parked transferred peer; explain the `replay.drive` divergence `CrossingIdentityPrivacyLawTests.ADriveThatEndsRebindsAnOwnedSeatToTheLiveIdentity` logs at tick 0, or assert there is none; drop `WorldPeerEventEntry.Identity`, which `BodyIndex` and `Admission.Generation` derive | Steam Machine | nothing | not started |
| 2 | Review of the scene-proof generation change (a trust boundary) by a family other than its author's | Codex or Antigravity on the lead machine | nothing | landed, review owed |
| 3 | The moon world as its own package, linked by a world other than the gallery ([hand-off](open-items.md#start-here), step 4) | lead | nothing | not started |
| 4 | The row-kind rule and `lane/dsl-defects`' fixes landed on it ([hand-off](open-items.md#start-here), step 3) | lead | nothing | not started |
| health | Menu rules refused every tick in the gallery: growing one row touches only that row ([hand-off](open-items.md#start-here), step 4); the fix is an incremental relayout, not a cheaper price on the full one | RTX 2060 (state and arena owner) | nothing | briefed, starts at go |
| health | The gallery's missed refreshes: frames of 33 ms at about 3.5 ms of work, read without the quiet lease, so no verdict. Read again in the first quiet window | lead | a quiet window | owed |
| health | End-of-wave backstop sweep: deduplication and cleanup over the areas the wave touched. For each duplicate found, the lead fixes why its lane missed it (brief, skill or `puck scan`), so the sweeps can stop | a Codex or Claude lane on the lead machine | the wave's last landing | queued |
| health | `puck docs links` catches the causes of document bloat from current state, with nothing recorded: a plan item or status line marked done that still exists, a paragraph duplicated across files, and other rot `documentation.md`'s "Keep documents from rotting" names | Antigravity lane on the lead machine (`lane/docs-rot`) | nothing | running |
| health | `puck` verb review: keep what the team uses, delete the rest with its docs and tests; it decides `lane/quiet-readings` too | an agent the lead briefs | nothing | not started |
| health | The idle-work lane's branch (a bench round handed back before this wave): land it or delete it with the owner's word | lead | nothing | deleted in the branch cleanup; the owner reviews that ([for the owner](owner.md)) |
| later | Expand the Sudoku lab (`worlds/debug/labs/sudoku.puck`, rules only so far, its 7 verdicts passing) into a played table | lead | the owner says how | committed as a probe |
| later | Portals from the gallery to the labs | the owner, pairing with agents | world linking | waits (the owner's ruling) |
