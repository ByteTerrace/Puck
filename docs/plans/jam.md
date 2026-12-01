# The foundation jam

The owner rested frame-rate work as a campaign and pointed the machines at areas that have had little focus. Each
machine owns its areas outright, works them through to a definition of done, and reports what landed, what was measured
and what's blocked here. Frame-rate defects that other work exposes (a hitch, a GC pause, a pattern in the frame graph)
are fixed at their cause as they're found. Labs improve by extraction: what a lab writes by hand moves into a
standard module the lab, the gallery and any author compose.

## Areas and owners

| Area | Owner | Done when |
|---|---|---|
| Client/server play | Steam Machine partner | A Steam Machine seat joined to a `gallery-root` authority on the 4070 plays as it does locally, with sane prediction and correction counters on the benchmark route with `--remote` |
| Memory and streaming | RTX 2060 partner | A world is resident once however many views show it, far or unseen work streams, each device holds its host and device bars in play, and a player's bake degrades rather than fails |
| Rules engine | Lead machine, Claude lane | The rules engine is measurably faster on the worlds that use it, its features are solid under a lab that stresses them, and the lab composes standard modules |
| Physics and contact | Lead machine, Claude lane | Contact answers come from the field and agree with what's drawn, rigid bodies behave in their lab, and that lab composes standard modules |
| The .puck language | Lead machine, Codex lane | The research reports' top items and the partners' traced findings land, each with its spelling-equivalence or diagnostic law |
| Shade edit loop | Lead machine, Codex lane | Reverting a shade edit compiles nothing, glass needs are derived per material, and both shading tiers agree |
| Avatar modules and state solvers | Lead machine, after a lane frees | The module system the plan describes is built as engine machinery; the Moth's suit art waits for the owner's eye |

## Owner calls queued overnight

None yet.

## Landed

- **Shade edit loop** (`jam-shade`): retired specialized shade units park in a bounded `ContentAddressedLruCache`
  (`ParkedShadeCapacity = 32`) keyed by `SdfShadeKernels.Identity` (cleared on interpreter change and device loss),
  so reverting a shade edit publishes the parked unit at once with no recompile; `SdfWorldTables.HostGlassRevision`
  and `UpdateGlassMaterials` derive glass shade programs and identities per host glass draw's own materials in one
  cached walk (never null) and feed `PrepareShade`'s change key; `SdfShadeHlsl` generates both tiers' `Constant`,
  `Parameter`, `Input` and `Component` arms from one `SpecialOps` table and routes all stage hooks through
  `sdfShadeHeader`, with `ShadeTierEquivalenceTests` extended to execute the real generated HLSL over every shade
  admitted by `gallery-root.puck` and `tree.puck`. Builds, shader regeneration, and the tree-lab edit-and-revert and
  pinned-exposure tier stills wait for the lead.
