# For the owner

What needs the owner's decision or review, kept by the lead. The lead adds an item when it arises, rewrites it as it changes, and deletes it once the owner has ruled, writing the ruling into its owning home (AGENTS.md rule 9). Open work belongs in [open items](open-items.md) and the current wave in [the wave](wave.md); this page holds only what waits on the owner.

## Decide

- **The Antigravity worktree `puck_gallery_demo_labs`** (under `C:/Users/kittoes0124/.gemini/antigravity/worktrees/Puck/`). Its branch is fully merged into `lead/winter`. It may back your own open Antigravity conversation, so the lead left it in place during the branch cleanup. Delete it, or keep it.

- **The gallery's moon-frame and the new moon package.** The RTX 2060 is building the moon as its own package (`worlds/moon`), linked by the fresh debug world. The gallery keeps its own moon-frame, because a feature lane changes no gallery document. Moving the gallery onto the moon package is a gallery pass, and it waits for you to say how.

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
  - The plans are being restored and re-pruned (below).
  - Fable reviewed every lane, and every finding was fixed before landing.
  - Not yet started: `docs/reference/` (`cli.md` alone is 66,000 words), `docs/decisions/`, `docs/architecture/`, and the 117,000-word name registry.
- **The Antigravity plans prune failed review.** It deleted open work (86 of 103 high items), invented text it claimed to fold in, and rewrote owner decisions. Its deletions of built plans were sound and are kept. A Claude Opus lane is restoring the rest from before the prune and re-pruning each item with code evidence; Fable reviews the result before it lands. Until Antigravity shows it can be trusted with prose, it gets only work whose output the code can check.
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
  - **The branch cleanup.** Every branch merged into `lead/winter` is deleted, and so is the idle-work lane's branch, a bench round handed back before this wave. Kept for now:
    - `lane/dsl-defects`, for the row-kind work;
    - `lane/quiet-readings`, until the verb review that ports its work lands;
    - `lane/withdrawal-door` on the remote, until the Steam Machine lands the reset.
- **The NVIDIA Vulkan defects page** (`docs/upstream/nvidia-vulkan-spirv-defects.md`) has no driver version, hardware or reproduction. If you have the original sightings, they belong there before a report is filed.
