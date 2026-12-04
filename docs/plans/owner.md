# For the owner

What needs the owner's decision or review, kept by the lead. The lead adds an item when it arises, rewrites it as it changes, and deletes it once the owner has ruled, writing the ruling into its owning home (AGENTS.md rule 9). Open work belongs in [open items](open-items.md) and the current wave in [the wave](wave.md); this page holds only what waits on the owner.

## Decide

- **Confirm or correct the "no recorded ledgers or fingerprints" ruling.** AGENTS.md records it as yours, but you don't recall it. A lead session wrote it in commit `233eeda61d` with the summary "delete every recorded ledger and fingerprint (format shapes, bake derivation fingerprint, file-length and comment-smell ratchets, canary and counters ceilings, test durations, VerifiedCode brands) with their verbs and analyzers". If it isn't what you meant, the rule changes or goes.
- **`lane/idle-work`**: a bench round handed back before this wave and never landed. Land it or delete it.
- **Which rules in AGENTS.md are yours.** The rewrite no longer labels each rule as the owner's, because the old file marked rules as yours that you hadn't made. Nothing is lost by this, but if you want your own rulings marked, say which.

## Review

- **The documentation clean-up.**
  - Totals:
    - `AGENTS.md`: 11,200 words to 4,700.
    - Process skills: 19,800 to about 10,500.
    - `docs/development/`: 46,800 to about 18,200.
    - Area skills: about 390,000 to about 7,300.
  - The plans are being restored and re-pruned (below).
  - Fable reviewed every lane and each finding was fixed before landing.
  - The second round is not started: `docs/reference/` (`cli.md` alone is 66,000 words), `docs/decisions/`, `docs/architecture/`, and the 117,000-word name registry.
- **The Antigravity plans prune failed review.** It deleted open work (86 of 103 high items), invented text it claimed to fold in, and rewrote owner decisions. Its deletions of built plans were sound and are kept. A Claude Opus lane is restoring the rest from before the prune and re-pruning each item with code evidence; Fable reviews the result before it lands. Until Antigravity shows it can be trusted with prose, it gets only work whose output the code can check.
- **Decisions the lead made that you may want to overturn:**
  - **The integration check.** The lead's full integration check runs on every batch. The test suites run in the bulk window as information, never a gate.
  - **The menu-rules arena growth fix** went to the RTX 2060, which owns state and the arena.
  - **The release-shipment branch** lands only with both halves, CI and the host layout.
  - **Landing windows** are every three hours from 03:00 Central.
  - **Skill evals.** The process skills' eval suites, about 500 files, are deleted, and evals are now optional, like tests.
- **The NVIDIA Vulkan defects page** (`docs/upstream/nvidia-vulkan-spirv-defects.md`) has no driver version, hardware or reproduction. If you have the original sightings, they belong there before a report is filed.
