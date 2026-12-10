# For the owner

What needs the owner's decision or review, kept by the lead. The lead adds an item when it arises, rewrites it as it changes, and deletes it once the owner has ruled, writing the ruling into its owning home (AGENTS.md rule 9). Open work belongs in [open items](open-items.md) and the current wave in [the wave](wave.md); this page holds only what waits on the owner.

## Decide

- **Whose view the local screen draws.** The shared screen draws the operator's view (the disclosure plan's decision 2,
  [a recipient is anyone the authority is not](disclosure.md#2-a-recipient-is-anyone-the-authority-is-not)), so a
  player alone at a local game station sees every Crazy Eights hand face up, the computers' included; a player joined
  from another machine is dealt backs for every hand but their own.
  - **The question:** should a local screen draw as its local seats see the world (for one seat, that seat's
    disclosed view), so hidden information stays hidden from a couch player as from a remote one? Or should the
    shared screen stay the operator's, as decided?
  - **The lead recommends** drawing a local screen as the recipient its seats are, one seat being the common case:
    a hidden-hand game is otherwise only playable remotely. It routes the boot client's placements through
    `WorldStateDisclosure.PlacementProjection` for that recipient, with the operator's view kept for the operator.
- **Exports under `use … as`.** A document import binds only what a module exports, and a module that writes no `exports` keeps every name private. A `use kit as a()` instance enforces nothing: the host can read `a.secret`, which the kit never exported ([module ownership and contracts](open-items.md#module-ownership-and-contracts)).
  - **The question:** should `use` enforce exports as imports do, with a module that writes none becoming private? Or should a module that writes no `exports` stay transparent under `use`, with only one that declares a surface getting it checked?
  - **The lead recommends** enforcing exports alike for `use` and imports, so one rule answers what a caller may depend on. Today's instances that read unexported names then name what they read in the kit's `exports`, and the refusal says which. The transparent option keeps quick inline modules frictionless, at the cost of two meanings for one module.
- **The construction tool's engine code, and the sculpt registry.** The in-game build tool is Puck
  (`worlds/standard/editor.puck`, rules over aims, `aimPlace`/`aimMove`/`aimRemove` and marks). A second tool,
  construction (sockets, modules, digging), still runs as C# `build.*` verbs: `WorldEditorCommandModule` and its two
  partials, `WorldEditorEditQueue`, `WorldBuildTargets`, the construction state in `WorldEditorSeats` and part of
  `WorldFramePresenter.Editor`, about 2,000 lines. It answers the build tool's question (where what a seat holds would
  land, then place it as the seat's edit) by its own path: its choices live in presentation state no rule reads, and it
  edits from the client through its own queue. Separately, `CreationSculptRegistry` (`ICreationSculpt`,
  `CreationBuilder`, `SculptPatch`, `StateHoisting`, `WorldSculptCommandModule`) is a seam for writing creation
  generators in C#; it ships empty and only a test registers a sculpt. The owner asked to leave both for now.
  - **The questions:** rebuild construction on aims (a socket rest, mount and dig effects, its choices in Puck cells)
    and delete the C# tool? Delete the sculpt registry, since generators belong in Puck modules, or wire it to a use?
  - **The lead recommends** both: one build mechanism, its behaviour in Puck, and no C# content seam.

## Review

- **The rewritten `AGENTS.md`** (34 KB to under 20 KB, so Antigravity, which reads at most 24,000 bytes of it, sees all of it). You said almost nothing in it was sacred, so the lead kept what serves the engine's long-term goals and cut the rest.
  - Your rulings are now marked "(owner)" rule by rule or section by section, rather than by which heading they sat under. Agents may reword, condense or move them; only you change their substance.
  - Kept, condensed: the MMO purpose and the cross-world flagship, the worlds that prove the engine, the engine's principles (structural change, one system per question, performance first, authors rule, Puck code over engine code, ergonomic is optimal, determinism, zero legacy), the bars, the focus, the working method, the owner-only actions and the lead's standing exceptions, the lane caps, and the lane rules. Core rules keep their numbers 1–9 so the documents and code citing them stay right.
  - Moved to the orchestration skill: the probe's two look-critic rounds, engine gaps going to the front of their area, the wave's deduplication sweep, and Fable's milestone look reviews.
  - Dropped, restore any you want back: the small labs being made visually clean (the Moth lab's close views included) before the gallery is judged; a feature lane changing no gallery document (now implied by gallery integration waiting for your word); the debug world being booted only for composition, seams and the benchmark route; the Steam Deck and HDR frame verdicts waiting until the RTX 4070 meets both bars; Vulkan's full parity qualification waiting for your call; no standing review passes; "fundamentals, driven by features" as a separate rule; and the long lists of `Puck.Maths` techniques (the `maths-usage` skill holds them).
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
  - **The branch cleanup.** Every branch merged into the integration branch is deleted, and so is the idle-work lane's branch, a bench round handed back before this wave.