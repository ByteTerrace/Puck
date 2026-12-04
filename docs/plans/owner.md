# For the owner

What needs the owner's decision or review, kept by the lead. The lead adds an item when it arises, rewrites it as it changes, and deletes it once the owner has ruled, writing the ruling into its owning home (AGENTS.md rule 9). Open work belongs in [open items](open-items.md) and the current wave in [the wave](wave.md); this page holds only what waits on the owner.

## Decide

Nothing waits on the owner's decision.

## Review

- **How your rulings are now kept** (AGENTS.md, the paragraph under the title).
  - Everything under "Puck's purpose" and "Puck is pre-release" is your ruling, and so is any other rule marked "(owner)". Everything else is a process rule the agents wrote.
  - An agent may reword, condense or move one of your rulings to wherever it works best, but never drops, weakens or contradicts it; only you change it.
  - Process rules are the agents' to change whenever a process fails.
  - The commit that records a new ruling says "Owner ruling:" with your words, so git keeps the original.

  This is meant to stop rulings being lost in condensing, as happened in this session's first rewrite, and to stop agents' own inventions being labelled as yours.
- **The documentation clean-up.**
  - Totals:
    - `AGENTS.md`: 11,200 words to 4,700.
    - Process skills: 19,800 to about 10,500.
    - `docs/development/`: 46,800 to about 18,200.
    - Area skills: about 390,000 to about 7,300.
  - Plans: 867,000 words to about 330,000, research folders of open plans included, after the restore below.
  - Fable reviewed every lane, and every finding was fixed before landing.
  - `puck docs links` now fails on done work left in plans, status columns, duplicated sentences and branches that landed and were deleted, reading only the current tree. Its first findings are fixed, and it gates rot at its source from here.
  - The area skills' 246 eval files went the same way as the process skills'.
  - Not yet started: `docs/reference/` (`cli.md` alone is 66,000 words), `docs/decisions/`, `docs/architecture/`, and the 117,000-word name registry.
- **The Antigravity plans prune failed review.** It deleted open work (86 of 103 high items), invented text it claimed to fold in, and rewrote owner decisions. Its deletions of built plans were sound and are kept. A Claude Opus lane restored the rest with code evidence; Fable's review of that found your rulings and some open designs still missing, and a fix pass homed them before it landed. Antigravity now gets work whose output the code can check, and did that well (the `docs links` rot checks).
- **The `puck` verb review** deleted five verbs nothing ran or that could not work (`font-atlas`, `bench state-evidence`, `parity`, `determinism`, `nuget version`), about 7,700 lines net. `puck test --reproduce` remains the determinism check. Every timing reading now stamps `quiet` or `no verdict`.
- **Decisions the lead made that you may want to overturn:**
  - **The integration check.** The lead's full integration check runs on every batch. The test suites run in the bulk window as information, never a gate.
  - **The menu-rules arena growth fix** went to the RTX 2060, which owns state and the arena.
  - **The release-shipment branch** lands only with both halves, CI and the host layout. It is now pushed.
  - **Landing windows** are every three hours from 03:00 Central.
  - **What the plans restore brings back.** Fable found that the first prune also deleted some of your rulings and answers (the valley and moons rulings, the portal render tiers, the toybox's "no cheating" and climbing bar, among others), and the designs behind steps that are still open. The lead ruled:
    - The design behind every open step comes back, whether or not another page cites it.
    - A design for behaviour already built moves to its decision register.
    - Each of your rulings goes into its area's decision register, marked as yours.
  - **Skill evals.** The process skills' eval suites, about 500 files, are deleted, and evals are now optional, like tests.
  - **The branch cleanup.** Every branch merged into `lead/winter` is deleted, and so is the idle-work lane's branch, a bench round handed back before this wave. The Steam Machine's withdrawal reset has landed, so `lane/withdrawal-door`'s unbuilt second commit is superseded; deleting a branch that holds unmerged work is yours.
