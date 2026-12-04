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

Every row is open work, and the change that closes one deletes it. The table
has no status column ([documentation](../development/documentation.md#keep-documents-from-rotting)):
the owner column names the branch where work has begun.

| Goal | Item | Owner | Depends on |
|---|---|---|---|
| 1 | A green Azure validation run on `lead/winter`, then a deploy and `main`. The lead produces the player channel's mesh cache sets before pushing `main` | lead | nothing |
| 1 | The host release ships the packages its entry reads, not the whole worlds tree ([the release](open-items.md#the-release)): the CI half, and the `WorldHostCommand` half (plan the host release from `WorldShipment.Of`, lay it out as `worlds/<package>/`), on one branch | RTX 2060, `p2060/release-shipment-ci` | nothing |
| 1 | The official world's clean player install, run alone and against the hosted authority | RTX 2060 | a green deploy |
| 2 | The withdrawal reset, `lane/withdrawal-door`'s second commit; the hosted world admits no one until it is done | Steam Machine, `steam/withdrawal-reset` | nothing |
| 2 | A seat on the Steam Machine joins the lead's gallery authority and plays as a local seat does | Steam Machine | the withdrawal reset |
| 2 | Admission facts' follow-ups: record and verify a tape with a remote peer joining, parking and resuming; restore a checkpoint holding a parked transferred peer; explain the `replay.drive` divergence `CrossingIdentityPrivacyLawTests.ADriveThatEndsRebindsAnOwnedSeatToTheLiveIdentity` logs at tick 0, or assert there is none; drop `WorldPeerEventEntry.Identity`, which `BodyIndex` and `Admission.Generation` derive | Steam Machine | nothing |
| 2 | Cross-family review, after they land, of the withdrawal reset with its scene-proof fixes, and of the 2060's state chain (arena growth to ordered Bool zones) | a Codex lane on the lead machine | the batch landing |
| 3 | The moon world as its own package, linked by a world other than the gallery ([hand-off](open-items.md#start-here), step 4); the fresh debug world is the likely linker, and the gallery stays isolated | RTX 2060, `p2060/moon-package` | nothing |
| health | Menu rules refused every tick in the gallery: growing one row touches only that row ([hand-off](open-items.md#start-here), step 4). Lands with an invariant review by Codex or Antigravity, then the 2060's two verification requests (a two-seat boot reading `world.rule.failures`, and `puck bench rules` in a quiet window) | RTX 2060, `p2060/arena-row-growth` and `p2060/undo-stale-entry` | nothing |
| health | The gallery's missed refreshes: frames of 33 ms at about 3.5 ms of work, read without the quiet lease, so no verdict. Read again in the first quiet window | lead | a quiet window |
| health | End-of-wave backstop sweep: deduplication and cleanup over the areas the wave touched. For each duplicate found, the lead fixes why its lane missed it (brief, skill or `puck scan`), so the sweeps can stop | a Codex or Claude lane on the lead machine | the wave's last landing |
| health | `puck docs links`' done-work check misses a plain "Built:" status line (`disclosure.md:5`, `iteration.md:7`, `terrain-pass.md:3`, `replication.md:3`, `hub-and-saves.md:5`) and a numbered item that ends "Built." (authoring-loop step 4). Catch them in `DocsRot.DocumentLines` and delete the done work they mark. Also: `terrain-pass.md` names a `TerrainRelief` op that does not exist | an Antigravity lane | nothing |
| health | `puck format --check` over the whole tree reports thousands of drifted C# files (`member-spacing`, whitespace and `named-args`, mostly in files other lanes wrote) and 22 `.puck` fixtures under `tests/Puck.World.Transpiler.Tests/SpellingEquivalence/`, so it cannot exit 0 without the tree-wide sweep that [the CLI reference](../reference/cli.md#puck-formatthe-one-formatter) keeps as its own change. Decide: run that sweep in a window with no lane editing, or settle that the gate's changed-files check is the only check | lead | no other lane editing |
| later | Expand the Sudoku lab (`worlds/debug/labs/sudoku.puck`, a rules-only probe whose 7 verdicts pass) into a played table | lead | the owner says how |
| later | Portals from the gallery to the labs (the owner's ruling) | the owner, pairing with agents | world linking |
